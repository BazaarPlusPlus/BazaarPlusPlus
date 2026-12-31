import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { afterEach, expect, test } from 'vite-plus/test';
import {
  bumpAndroidToolchain,
  cleanGameLibsCache
} from './android-toolchain.ts';
import { cliMain } from '../snapshots/game-libs.ts';
import { buildZipBuffer } from '../payload/payload-zip.ts';
import {
  gameLibsLockPath,
  readGameLibsLock
} from '../snapshots/snapshot-lock.ts';
import { MemoryStore } from '../test-support/memory-store.ts';

const roots: string[] = [];
afterEach(() => {
  for (const root of roots.splice(0))
    fs.rmSync(root, { recursive: true, force: true });
});
function write(file: string, data: string) {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, data);
}
function workspace() {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-toolchain-'));
  roots.push(root);
  const file = gameLibsLockPath(root);
  const lock = readGameLibsLock();
  const publisher = lock.entries['android-publisher']!;
  const play = lock.entries['android-play']!;
  publisher.loader = {
    tag: 'old-A',
    sha256: 'a'.repeat(64),
    managedRuntimeVersion: '8.2'
  };
  play.loader = {
    tag: 'old-B',
    sha256: 'b'.repeat(64),
    managedRuntimeVersion: '9.3'
  };
  play.splitApkSha256s = ['c'.repeat(64), 'd'.repeat(64)];
  play.cpp2ilSha256 = 'e'.repeat(64);
  play.unityDeps.sha256 = 'f'.repeat(64);
  play.patcher.sha256 = '1'.repeat(64);
  write(file, JSON.stringify(lock));
  return {
    root,
    file,
    lock,
    cache: path.resolve(path.dirname(file), '..', 'game-libs')
  };
}
const dll = 'assets/LemonLoader/runtime/loader/net6/MelonLoader.dll';
const reference = 'reference/net6/MelonLoader.dll';
const cli = 'LemonLoader.Patcher.CLI';
const interop = 'Tools/Il2CppInterop/Il2CppInterop.CLI.dll';
const tag = 'v4.3.2-test';
function fixture(omit = '') {
  const ws = workspace();
  const loader = buildZipBuffer(
    [
      { name: dll, mode: 0o644, data: Buffer.from('assembly') },
      { name: reference, mode: 0o644, data: Buffer.from('IL assembly') },
      {
        name: 'lemonloader-release.json',
        mode: 0o644,
        data: Buffer.from('{"managedRuntimeVersion":"12.3.7"}')
      }
    ].filter((e) => e.name !== omit)
  );
  const files = [cli, interop].filter((name) => name !== omit);
  for (const name of files) write(path.join(ws.root, name), 'patcher');
  const patcher = execFileSync('tar', ['-czf', '-', ...files], {
    cwd: ws.root,
    env: { ...process.env, COPYFILE_DISABLE: '1' }
  });
  const describeAsset = (file: string, data: Buffer) => ({
    file,
    size: data.length,
    sha256: createHash('sha256').update(data).digest('hex')
  });
  const manifest = {
    schemaVersion: 1,
    tag,
    loader: {
      ...describeAsset('loader.zip', loader),
      managedRuntimeVersion: '12.3.7'
    },
    patcher: describeAsset('patcher.tar.gz', patcher)
  };
  const store = new MemoryStore();
  const urls: string[] = [];
  const options = {
    workspaceRoot: ws.root,
    tag,
    store: () => store,
    baseUrl: 'https://example.test/releases',
    fetchImpl: async (url: string) => {
      urls.push(url);
      if (url.endsWith('/toolchain-manifest.json'))
        return Response.json(manifest);
      if (url.endsWith('/loader.zip'))
        return new Response(new Uint8Array(loader));
      if (url.endsWith('/patcher.tar.gz'))
        return new Response(new Uint8Array(patcher));
      throw new Error(url);
    }
  };
  return { ...ws, options, manifest, store, urls, loader, patcher };
}
test('both sources retain their lock fields and MSBuild paths, verified assets are reused', async () => {
  const {
    options,
    manifest,
    file,
    root,
    cache,
    lock,
    store,
    urls,
    loader,
    patcher
  } = fixture();
  const a = manifest.loader.sha256,
    b = manifest.patcher.sha256;
  const cached = path.join(cache, `inputs/loader-${a}.zip`);
  write(cached, 'x'.repeat(loader.length));
  await bumpAndroidToolchain(options);
  const saved = fs.readFileSync(file, 'utf8');
  const keys = [`game-libs/loader/${a}.zip`, `game-libs/patcher/${b}.tar.gz`];
  expect(store.writes).toEqual(keys);
  expect(store.objects.get(keys[0])?.bytes).toEqual(loader);
  expect(store.objects.get(keys[1])?.bytes).toEqual(patcher);
  expect(fs.readFileSync(cached)).toEqual(loader);
  expect(
    fs.readFileSync(path.join(cache, `inputs/patcher-${b}.tar.gz`))
  ).toEqual(patcher);
  const directory = path.join(cache, `loader-${tag}`);
  expect(fs.readFileSync(path.join(directory, dll), 'utf8')).toBe('assembly');
  expect(
    fs.readFileSync(path.join(directory, '.bpp-loader-sha256'), 'utf8').trim()
  ).toBe(a);
  for (const key of ['android-publisher', 'android-play'] as const) {
    const entry = lock.entries[key]!;
    entry.loader = { tag, sha256: a, managedRuntimeVersion: '12.3.7' };
    entry.patcher = { tag, sha256: b };
    const section = saved.split('"' + key + '"')[1];
    expect(section.match(/^[^{}]*\{[^{}]*"versionCode": (\d+)/)?.[1]).toBe(
      String(entry.versionCode)
    );
    expect(
      section.match(/^[^{}]*\{[^{}]*"loader": \{\s*"tag": "([^"]+)"/)?.[1]
    ).toBe(tag);
  }
  expect(readGameLibsLock(root)).toEqual(lock);
  expect(saved).toBe(JSON.stringify(lock, null, 2) + '\n');
  await bumpAndroidToolchain(options);
  expect(urls).toEqual(
    [
      'toolchain-manifest.json',
      'loader.zip',
      'patcher.tar.gz',
      'toolchain-manifest.json'
    ].map((name) => `https://example.test/releases/${tag}/${name}`)
  );
  expect(store.writes).toEqual(keys);
  expect(fs.readFileSync(file, 'utf8')).toBe(saved);
});

test.each([
  ['tag', /tag mismatch/],
  ['schema', /schemaVersion/],
  ['filename', /filename/],
  ['hash format', /sha256/],
  ['size format', /size/],
  ['version format', /managedRuntimeVersion/],
  ['hash', /sha256 mismatch/],
  ['size', /size mismatch/],
  ['version', /managedRuntimeVersion mismatch/],
  [dll, /has no assets\/LemonLoader\/.*MelonLoader.dll/],
  [reference, /has no reference\/net6\/MelonLoader.dll/],
  ['lemonloader-release.json', /lemonloader-release.json/],
  [cli, /missing LemonLoader/],
  [interop, /missing Tools/],
  ['http', /HTTP 503/],
  ['upload', /upload failed/],
  ['invalid tag', /Invalid release tag/],
  ['empty', /No Android entries/]
] as const)('rejects %s without changing the lock', async (problem, error) => {
  const { manifest, store, options, file, lock } = fixture(problem);
  switch (problem) {
    case 'tag':
      manifest.tag = 'v5';
      break;
    case 'schema':
      manifest.schemaVersion = 2;
      break;
    case 'filename':
      manifest.patcher.file = '../evil.zip';
      break;
    case 'hash format':
      manifest.loader.sha256 = 'Z'.repeat(64);
      break;
    case 'size format':
      manifest.loader.size = 1.5;
      break;
    case 'version format':
      manifest.loader.managedRuntimeVersion = '../11';
      break;
    case 'hash':
      manifest.patcher.sha256 = '9'.repeat(64);
      break;
    case 'size':
      manifest.loader.size++;
      break;
    case 'version':
      manifest.loader.managedRuntimeVersion = '11.0';
      break;
    case 'http': {
      const fetchAsset = options.fetchImpl;
      options.fetchImpl = async (url) =>
        url.endsWith('.gz')
          ? new Response(null, { status: 503 })
          : fetchAsset(url);
      break;
    }
    case 'upload':
      store.beforePut = (key) => {
        if (key.includes('/patcher/')) throw new Error('upload failed');
      };
      break;
    case 'invalid tag':
      options.tag = '../v1';
      break;
    case 'empty':
      lock.entries['android-publisher'] = lock.entries['android-play'] = null;
      write(file, JSON.stringify(lock));
      break;
  }
  const before = fs.readFileSync(file);
  await expect(bumpAndroidToolchain(options)).rejects.toThrow(error);
  expect(fs.readFileSync(file)).toEqual(before);
  expect(store.writes).toHaveLength(problem === 'upload' ? 1 : 0);
});

test('preview and apply account for nested files, keeping both sources and all locked inputs', async () => {
  const { root, cache, lock } = workspace();
  const active: string[] = [];
  for (const [key, entry] of Object.entries(lock.entries)) {
    if (!entry) continue;
    if (!('versionCode' in entry)) {
      active.push(`${key}-${entry.gameVersion}/Managed.dll`);
      continue;
    }
    active.push(
      `${key}-${entry.versionCode}/interop/main.dll`,
      `loader-${entry.loader.tag}/loader.dll`,
      `inputs/apk-${entry.apkSha256}.apk`,
      ...entry.splitApkSha256s.map((sha) => `inputs/apk-${sha}.apk`),
      `inputs/loader-${entry.loader.sha256}.zip`,
      `inputs/patcher-${entry.patcher.sha256}.tar.gz`,
      `inputs/unityDeps-${entry.unityDeps.sha256}.zip`,
      `inputs/cpp2il-${entry.cpp2ilSha256}`
    );
  }
  const stale = [
    'macos-online-old/Managed/a',
    'android-play-42/interop/b',
    'loader-old/c',
    'inputs/apk-unused.apk',
    '.fetch-19/tmp',
    'inputs/.fetch-23'
  ];
  const lines: string[] = [];
  const options = {
    workspaceRoot: root,
    log: (line: string) => lines.push(line)
  };
  expect(cleanGameLibsCache(options)).toEqual({ count: 0, total: 0 });
  for (const name of active) write(path.join(cache, name), 'keep');
  stale.forEach((name, i) => write(path.join(cache, name), 'x'.repeat(i + 2)));
  expect(cleanGameLibsCache(options)).toEqual({ count: 6, total: 27 });
  expect(lines.at(-1)).toContain('27 bytes reclaimable. Rerun with --apply');
  for (const name of [...active, ...stale])
    expect(fs.existsSync(path.join(cache, name))).toBe(true);
  expect(
    await cliMain(['clean-game-libs', '--apply'], { workspaceRoot: root })
  ).toBe(0);
  for (const name of stale)
    expect(
      fs.existsSync(
        path.join(
          cache,
          name
            .split('/')
            .slice(0, name.startsWith('inputs/') ? 2 : 1)
            .join('/')
        )
      )
    ).toBe(false);
  for (const name of active)
    expect(fs.readFileSync(path.join(cache, name), 'utf8')).toBe('keep');
});
test('invalid lock prevents removal, even with --apply', () => {
  const { root, cache, file, lock } = workspace();
  const stray = path.join(cache, 'stray');
  write(stray, 'untouched');
  lock.entries['android-play']!.apkSha256 = 'broken';
  write(file, JSON.stringify(lock));
  expect(() =>
    cleanGameLibsCache({ workspaceRoot: root, apply: true })
  ).toThrow(/apkSha256/);
  expect(fs.readFileSync(stray, 'utf8')).toBe('untouched');
});
