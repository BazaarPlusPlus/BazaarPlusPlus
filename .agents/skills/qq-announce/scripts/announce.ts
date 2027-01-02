#!/usr/bin/env node
import {
  readAnnouncementsFile,
  renderQqReleaseMarkdown
} from '../../../../release/announcements.ts';
import fs from 'node:fs';
import crypto from 'node:crypto';
import { parseArgs } from 'node:util';
import type {
  AndroidPlatformManifest,
  ReleaseArtifact,
  ReleaseManifest
} from '../../../../release/manifest.ts';
import {
  createClient,
  loadGroups,
  remedy,
  type Group,
  type QQError
} from '../../../../scripts/qqbot/client.ts';
import { resumeFlags, versionMismatch } from './plan.ts';

const CDN = 'https://cdn.bazaarplusplus.com/installer';
const MAX_FILE_BYTES = 200 * 1024 * 1024; // QQ group file hard limit

type PublishedManifest = ReleaseManifest | AndroidPlatformManifest;

type PlatformName = 'win' | 'mac' | 'android';

interface PlatformSpec {
  manifest: string;
  pick: (m: PublishedManifest) => ReleaseArtifact | undefined;
  name: (v: string) => string;
}

interface PlannedFile {
  platform: PlatformName;
  version: string;
  name: string;
  url: string;
  size: number;
  sha256: string | undefined;
}

// QQ displays file_name, which can differ from the published object key.
const PLATFORMS: Record<PlatformName, PlatformSpec> = {
  win: {
    manifest: `${CDN}/latest.json`,
    pick: (m) => (m as ReleaseManifest).downloads?.['windows-x86_64'],
    name: (v) => `BPP_Win_${v}.exe`
  },
  mac: {
    manifest: `${CDN}/latest.json`,
    pick: (m) => (m as ReleaseManifest).downloads?.['darwin-aarch64'],
    name: (v) => `BPP_Mac_${v}.dmg`
  },
  android: {
    manifest: `${CDN}/latest/android-aarch64.json`,
    pick: (m) => m.downloads?.['android-aarch64']?.app,
    name: (v) => `BPP_Android_${v}.apk`
  }
};

const argv = process.argv.slice(2);
const from = argv.indexOf('--from-announcements');
if (from >= 0 && (!argv[from + 1] || argv[from + 1].startsWith('-')))
  argv.splice(from + 1, 0, 'latest');
const { values: args } = parseArgs({
  args: argv,
  options: {
    target: { type: 'string' },
    notes: { type: 'string' },
    'from-announcements': { type: 'string' },
    platforms: { type: 'string', default: Object.keys(PLATFORMS).join(',') },
    groups: { type: 'string' },
    send: { type: 'boolean', default: false }
  }
});

function fail(message: string): never {
  console.error(`error: ${message}`);
  process.exit(1);
}

if (!['test', 'release'].includes(args.target ?? ''))
  fail('--target must be test or release');
const wanted = args.platforms
  .split(',')
  .map((p) => p.trim())
  .filter(Boolean);
for (const p of wanted)
  if (!(p in PLATFORMS)) fail(`unknown platform ${p}; use win, mac, android`);
const selected = Object.keys(PLATFORMS).filter((p): p is PlatformName =>
  wanted.includes(p)
);

const requested = args['from-announcements'];
if (requested !== undefined && args.notes !== undefined)
  fail('Choose --notes or --from-announcements');
const releases =
  requested === undefined ? [] : readAnnouncementsFile().releases;
const release =
  requested === 'latest'
    ? releases[0]
    : releases.find((r) => r.version === requested);
if (requested !== undefined && !release)
  fail('Unknown announcement version ' + requested);
const notesFlag = release
  ? ' --from-announcements ' + release.version
  : ' --notes ' + args.notes;
const groupsConfig = loadGroups();
let groups: Group[] =
  args.target === 'test' ? [groupsConfig.test] : groupsConfig.release;
if (args.groups) {
  const names = args.groups.split(',').map((n) => n.trim());
  for (const n of names)
    if (!groups.some((g) => g.name === n))
      fail(`no ${args.target} group named ${n} in scripts/qqbot/groups.json`);
  groups = groups.filter((g) => names.includes(g.name));
}

async function getJson(url: string): Promise<PublishedManifest> {
  const res = await fetch(url, { cache: 'no-store' });
  if (!res.ok) fail(`${url} returned ${res.status}`);
  return res.json() as Promise<PublishedManifest>;
}

const manifests: Record<string, PublishedManifest> = {};
const files: PlannedFile[] = [];
for (const p of selected) {
  const spec = PLATFORMS[p];
  manifests[spec.manifest] ??= await getJson(spec.manifest);
  const manifest = manifests[spec.manifest];
  const entry = spec.pick(manifest);
  if (!entry?.url)
    fail(
      `${p}: the published ${manifest.version} manifest has no installer entry`
    );
  if (entry.size > MAX_FILE_BYTES)
    fail(`${p}: ${entry.url} is ${entry.size} bytes, over the QQ 200 MB limit`);
  files.push({
    platform: p,
    version: manifest.version,
    name: spec.name(manifest.version),
    url: entry.url,
    size: entry.size,
    sha256: entry.sha256
  });
}
const notes = release
  ? renderQqReleaseMarkdown(release, {
      androidVersion: files.find((f) => f.platform === 'android')?.version
    })
  : args.notes
    ? fs.readFileSync(args.notes, 'utf8').trim()
    : null;
if (args.notes && !notes) fail(`${args.notes} is empty`);

// The dry run stops here too, so the user never approves a plan --send refuses.
const mismatch = release && versionMismatch(release.version, files);
if (mismatch) fail(mismatch);
if (release && !args.send) console.log(notes);
console.log(`Plan → ${args.target}: ${groups.map((g) => g.name).join('、')}`);
console.log('Each group gets, in order:');
let n = 1;
if (notes)
  console.log(
    `  ${n++}. Markdown notes from ${release?.version ?? args.notes} (${notes.length} chars)`
  );
else console.log('  -  no notes message');
for (const f of files)
  console.log(
    `  ${n++}. ${f.name}  ${f.platform} ${f.version}  ${(f.size / 1048576).toFixed(1)} MB  from ${f.url}`
  );
if (!args.send) {
  console.log('\nDry run: nothing sent. Rerun with --send to post.');
  process.exit(0);
}

const hash = (alg: string, buf: Buffer) =>
  crypto.createHash(alg).update(buf).digest('hex');
const qq = createClient();

// Download and verify each installer once; every group gets its own upload,
// because a file uploaded through one group's interface is bound to group sends.
const buffers: Record<string, Buffer> = {};
const done: string[] = [];
let current: { group: Group; sent: string[] } | null = null;
try {
  for (const f of files) {
    const res = await fetch(f.url);
    if (!res.ok) throw new Error(`${f.url} returned ${res.status}`);
    const buf = Buffer.from(await res.arrayBuffer());
    if (f.size && buf.length !== f.size)
      throw new Error(
        `${f.name}: downloaded ${buf.length} bytes, manifest says ${f.size}`
      );
    if (f.sha256 && hash('sha256', buf) !== f.sha256)
      throw new Error(`${f.name}: sha256 does not match the manifest`);
    buffers[f.platform] = buf;
  }
  for (const g of groups) {
    current = { group: g, sent: [] };
    if (notes) {
      await qq.sendMarkdown(g.openid, notes);
      current.sent.push('notes');
      console.log(`${g.name}: sent notes`);
    }
    for (const f of files) {
      const { file_info } = await qq.uploadFile(
        g.openid,
        buffers[f.platform],
        f.name
      );
      await qq.sendMedia(g.openid, file_info);
      current.sent.push(f.platform);
      console.log(`${g.name}: sent ${f.name}`);
    }
    done.push(g.name);
  }
} catch (caught) {
  const e = caught as QQError;
  console.error(`error: ${e.message}`);
  const hint = remedy(e.code, current?.group.name);
  if (hint) console.error(hint);
  console.error(`Fully sent: ${done.join('、') || 'no group'}.`);
  if (current) {
    const { sent } = current;
    const left = files.map((f) => f.platform).filter((p) => !sent.includes(p));
    const remainingNotes = notes && !sent.includes('notes') ? notesFlag : '';
    console.error(
      `${current.group.name} got: ${current.sent.join(', ') || 'nothing'}. Resume it with ${resumeFlags(current.group.name, left, remainingNotes)}`
    );
    const rest = groups
      .slice(groups.indexOf(current.group) + 1)
      .map((g) => g.name);
    if (rest.length)
      console.error(
        `Then the untouched groups with --groups "${rest.join(',')}" and the full flags.`
      );
  }
  process.exit(1);
}
console.log(`Done: ${done.join('、')}.`);
