import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { afterEach, expect, test, vi } from 'vite-plus/test';
import { main, parseReleaseArgs } from './cli.ts';
import type { ReleaseMainOptions } from './cli.ts';
import {
  RELEASE_BASE_URL,
  WORKSPACE_ROOT,
  readProductVersion
} from './product.ts';
import { LOCKSTEP_PLATFORM_KEYS } from './release-platforms.ts';
import type { TauriBuildPlatform } from './release-platforms.ts';
import { GAME_LIBS_LOCK_PATH } from './snapshots/snapshot-lock.ts';
import { createArtifactManifest } from './desktop/artifact-manifest.ts';
import {
  buildMirrorRecord,
  candidateBuildId,
  candidateCurrentKey,
  candidateFragmentKey,
  candidateMirrorRecordKey,
  mirrorFileName
} from './manifest.ts';
import { MemoryStore } from './test-support/memory-store.ts';
import { mirrorNetwork } from './test-support/mirror-network.ts';
import { writeArtifacts } from './test-support/artifact-fixture.ts';
import { uploadAndroid } from './test-support/android-fixture.ts';
import { runFixtureGit } from '../scripts/test-support/git-fixture.ts';

const roots: string[] = [];
afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  for (const root of roots.splice(0))
    fs.rmSync(root, { recursive: true, force: true });
});

function fixture() {
  const workspaceRoot = fs.mkdtempSync(
    path.join(os.tmpdir(), 'bpp-release-cli-')
  );
  roots.push(workspaceRoot);
  for (const file of [
    'VERSION',
    'README.md',
    'README_en.md',
    'release/payload.json',
    'release/announcements.json',
    'release/generated/Payload.targets',
    'release/generated/IntegrityAllowlists.g.cs',
    GAME_LIBS_LOCK_PATH,
    'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/BazaarPlusPlus.history-database.json',
    'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/Paths/PathConstants.cs',
    'bazaarplusplus-mod/src/BazaarPlusPlus.Updater/UpdaterRun.cs',
    'bazaarplusplus-installer/package.json',
    'bazaarplusplus-installer/src-tauri/Cargo.toml',
    'bazaarplusplus-installer/src-tauri/Cargo.lock',
    'bazaarplusplus-installer/src-tauri/history-database-compatibility.json',
    'bazaarplusplus-installer/src-tauri/src/config.rs',
    'bazaarplusplus-installer/src-tauri/tauri.conf.json',
    'bazaarplusplus-installer/src-tauri/tauri.macos.conf.json',
    'bazaarplusplus-installer/src-tauri/tauri.windows.conf.json',
    'bazaarplusplus-android/app/src/main/java/com/bazaarplusplus/android/launch/AppFiles.java'
  ]) {
    const target = path.join(workspaceRoot, file);
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.copyFileSync(path.join(WORKSPACE_ROOT, file), target);
  }
  return {
    workspaceRoot,
    log: vi.fn(),
    createStore: vi.fn(() => {
      throw new Error('this test must not reach R2');
    })
  };
}

const managed = '-p:ManagedPath=C:/Games/The Bazaar/Managed';
test.each(['prepare', 'build'])(
  '%s preserves MSBuild argument boundaries after --',
  (command) => {
    expect(
      parseReleaseArgs([command, '--platform', 'windows', '--', managed])
    ).toEqual({
      command,
      platform: 'windows',
      build: undefined,
      msbuildArgs: [managed],
      latest: false,
      allowUnverifiedMirror: false,
      withoutMainlandMirror: false
    });
  }
);

test.each([
  ['unknown'],
  ['check', '--unknown'],
  ['check', '--platform', 'macos'],
  ['sync', '--platform=windows'],
  ['promote', 'macos'],
  ['verify-mirror', 'windows'],
  ['prepare'],
  ['build', '--platform'],
  ['upload', '--platform', 'linux'],
  ['build', '--platform', 'macos', '--platform', 'windows'],
  ['build', '--platform', 'macos', 'extra'],
  ['build', '--platform', 'macos', managed],
  ['build', '--platform', 'macos', '--', '-p:Version=1.2.3'],
  ['prepare', '--platform', 'macos', '--', '-p:ManagedPath=game;Version=1.2.3'],
  ['prepare', '--platform', 'macos', '--', '-p:ManagedPath='],
  ['upload', '--platform', 'macos', '--', managed],
  ['check', '--', managed],
  ['verify-mirror', '--', managed],
  ['verify-mirror', '--latest', '--latest'],
  ['verify-mirror', '--allow-unverified-mirror'],
  ['mirror'],
  ['mirror-all'],
  [
    'mirror-all',
    '--windows-url',
    'https://mirror.example/win',
    '--macos-url',
    'https://mirror.example/mac'
  ],
  ['promote', '--windows-url', 'https://mirror.example/win'],
  ['mirror', '--platform', 'linux'],
  ['mirror', '--platform', 'macos', '--url', 'https://mirror.example/mac'],
  ['mirror', '--platform', 'macos', '--latest'],
  ['mirror', '--platform', 'macos', '--without-mainland-mirror'],
  ['mirror', '--platform', 'macos', '--', managed],
  ['upload', '--platform', 'macos', '--allow-unverified-mirror'],
  ['promote', '--latest'],
  ['promote', '--platform', 'linux'],
  ['prepare', '--platform', 'android', '--', managed],
  ['build', '--platform', 'android', '--', '-p:InteropPath=a;Version=1'],
  ['prepare', '--platform', 'macos', '--', '-p:InteropPath=/interop/'],
  ['upload', '--platform', 'android', '--', '-p:InteropPath=/interop/'],
  ['promote', '--platform'],
  ['promote', '--allow-unverified-mirror'],
  ['promote', '--without-mainland-mirror', '--without-mainland-mirror'],
  ['check', '--without-mainland-mirror'],
  ['check', '--build', 'aaaaaaaaaaaa'],
  ['upload', '--platform', 'macos', '--build', 'aaaaaaaaaaaa'],
  ['mirror', '--platform', 'macos', '--build', 'not-a-sha'],
  ['verify-mirror', '--latest', '--build', 'aaaaaaaaaaaa'],
  ['promote', '--build', 'abc'],
  ['assert-build-owner', '--'],
  ['--help', 'build']
])(
  'invalid invocation %j rejects before filesystem or release effects',
  async (...args) => {
    const effect = vi.fn();
    await expect(
      main(args, {
        workspaceRoot: '/missing-product-workspace',
        createStore: effect,
        log: effect
      })
    ).rejects.toThrow();
    expect(effect).not.toHaveBeenCalled();
  }
);

test('android prepare and build take the Interop Snapshot overrides', () => {
  const loader = '-p:LemonLoaderPath=/game-libs/loader-v0.7.4-android.4/';
  expect(parseReleaseArgs(['prepare', '--platform', 'android'])).toMatchObject({
    command: 'prepare',
    platform: 'android',
    msbuildArgs: []
  });
  expect(
    parseReleaseArgs(['build', '--platform', 'android', '--', loader])
  ).toMatchObject({
    command: 'build',
    platform: 'android',
    msbuildArgs: [loader]
  });
  expect(parseReleaseArgs(['upload', '--platform', 'android'])).toMatchObject({
    command: 'upload',
    platform: 'android',
    msbuildArgs: []
  });
});

test('android records, re-checks and may waive its mainland mirror like a desktop platform', () => {
  expect(
    parseReleaseArgs([
      'mirror',
      '--platform',
      'android',
      '--allow-unverified-mirror'
    ])
  ).toMatchObject({
    command: 'mirror',
    platform: 'android',
    allowUnverifiedMirror: true
  });
  expect(
    parseReleaseArgs(['verify-mirror', '--platform', 'android'])
  ).toMatchObject({ command: 'verify-mirror', platform: 'android' });
  expect(
    parseReleaseArgs([
      'promote',
      '--platform',
      'android',
      '--without-mainland-mirror'
    ])
  ).toMatchObject({
    command: 'promote',
    platform: 'android',
    withoutMainlandMirror: true
  });
});

test.each([[], ['--help'], ['-h']])(
  'help %j needs no product files or credentials',
  async (...args) => {
    const log = vi.fn();
    await main(args, { workspaceRoot: '/missing-product-workspace', log });
    expect(log).toHaveBeenCalledWith(
      expect.stringContaining('Product release commands')
    );
  }
);

test.each([
  ['macos', 'win32'],
  ['windows', 'darwin'],
  ['macos', 'linux']
])(
  'build %s rejects host %s before doing work',
  async (platform, hostPlatform) => {
    const effect = vi.fn();
    await expect(
      main(['build', '--platform', platform], {
        workspaceRoot: '/missing-product-workspace',
        hostPlatform,
        createStore: effect,
        log: effect
      })
    ).rejects.toThrow(`Build ${platform} on its native host`);
    expect(effect).not.toHaveBeenCalled();
  }
);

async function migrationFixture(
  version: string,
  entry: 'directory' | 'file' | 'absent'
) {
  const options = fixture();
  const migration = path.join(
    options.workspaceRoot,
    'bazaarplusplus-v6-migration'
  );
  if (entry === 'directory') fs.mkdirSync(migration);
  if (entry === 'file') fs.writeFileSync(migration, 'legacy');
  fs.writeFileSync(path.join(options.workspaceRoot, 'VERSION'), `${version}\n`);
  await main(['sync'], options);
  return options;
}

test.each(['6.9.7', '7.0.0', '7.0.9'])(
  'check allows the V6 migration at %s',
  async (version) => {
    await main(['check'], await migrationFixture(version, 'directory'));
  }
);

test('check allows 7.1.0 after the V6 migration is removed', async () => {
  await main(['check'], await migrationFixture('7.1.0', 'absent'));
});

const migrationError = /v6-migration.*#1742/;

test.each(['7.1.0', '7.2.0', '7.10.0', '8.0.0'])(
  'check rejects the V6 migration at %s',
  async (version) => {
    const options = await migrationFixture(version, 'directory');
    await expect(main(['check'], options)).rejects.toThrow(migrationError);
  }
);

test('check also rejects a file at the V6 migration path', async () => {
  const options = await migrationFixture('7.1.0', 'file');
  await expect(main(['check'], options)).rejects.toThrow(migrationError);
});

test.each(['macos', 'windows', 'android'])(
  'prepare rejects the V6 migration before building for %s',
  async (platform) => {
    const options = await migrationFixture('7.1.0', 'directory');
    await expect(
      main(['prepare', '--platform', platform, '--'], options)
    ).rejects.toThrow(migrationError);
  }
);

test('sync projects VERSION into both badges and toolchains, and check is read-only', async () => {
  const options = fixture();
  fs.writeFileSync(path.join(options.workspaceRoot, 'VERSION'), '99.0.1\n');
  await expect(main(['check'], options)).rejects.toThrow(/Version mismatch/);
  await main(['sync'], options);
  const files = fs
    .readdirSync(options.workspaceRoot, { recursive: true, encoding: 'utf8' })
    .filter((file) =>
      fs.statSync(path.join(options.workspaceRoot, file)).isFile()
    );
  const snapshot = () =>
    files.map((file) =>
      fs.readFileSync(path.join(options.workspaceRoot, file), 'utf8')
    );
  const before = snapshot();
  await main(['check'], options);
  expect(snapshot()).toEqual(before);
  for (const file of ['README.md', 'README_en.md'])
    expect(
      fs.readFileSync(path.join(options.workspaceRoot, file), 'utf8')
    ).toContain('badge/version-99.0.1-');
  expect(options.createStore).not.toHaveBeenCalled();
});

test.each(['README.md', 'README_en.md'])(
  'check rejects a stale or missing %s badge',
  async (name) => {
    const options = fixture();
    const file = path.join(options.workspaceRoot, name);
    const before = fs.readFileSync(file, 'utf8');
    fs.writeFileSync(
      file,
      before.replace(/badge\/version-[^-]+-/, 'badge/version-0.0.1-')
    );
    await expect(main(['check'], options)).rejects.toThrow(/version badge/);
    fs.writeFileSync(
      file,
      before.replace(/badge\/version-[^-]+-/, 'badge/product-0.0.1-')
    );
    await expect(main(['check'], options)).rejects.toThrow(
      /Expected one product version badge/
    );
    await expect(main(['sync'], options)).rejects.toThrow(
      /Expected one product version badge/
    );
  }
);

test('check and dispatch reject an updater endpoint outside the release origin before store creation', async () => {
  const options = fixture();
  const file = path.join(
    options.workspaceRoot,
    'bazaarplusplus-installer/src-tauri/tauri.conf.json'
  );
  const config = JSON.parse(fs.readFileSync(file, 'utf8'));
  config.plugins.updater.endpoints = ['https://wrong.example/latest.json'];
  fs.writeFileSync(file, JSON.stringify(config));
  await expect(main(['check'], options)).rejects.toThrow(
    /Tauri updater endpoints/
  );
  await expect(
    main(['upload', '--platform', 'macos'], options)
  ).rejects.toThrow(/Tauri updater endpoints/);
  expect(options.createStore).not.toHaveBeenCalled();
});

test('check catches stale Payload projection and platform overlays', async () => {
  const options = fixture();
  const projection = path.join(
    options.workspaceRoot,
    'release/generated/Payload.targets'
  );
  fs.appendFileSync(projection, '<!-- stale -->');
  await expect(main(['check'], options)).rejects.toThrow();
  await main(['sync'], options);
  const overlay = path.join(
    options.workspaceRoot,
    'bazaarplusplus-installer/src-tauri/tauri.windows.conf.json'
  );
  const config = JSON.parse(fs.readFileSync(overlay, 'utf8'));
  config.bundle.targets = ['msi'];
  fs.writeFileSync(overlay, JSON.stringify(config));
  await expect(main(['check'], options)).rejects.toThrow(
    /bundle targets drifted/
  );
});

const sha256 = (bytes: Buffer) =>
  crypto.createHash('sha256').update(bytes).digest('hex');

// The golden fixtures' downloads hash these bytes, which the pipeline test wrote.
const fixtureDownloads: Record<string, Buffer> = {
  'windows-x86_64': Buffer.from('windows installer 3.1.2\n'),
  'darwin-aarch64': Buffer.from('macos installer 3.1.1\n'),
  'android-aarch64': Buffer.from('android apk 1.0.12825 with 3.1.2\n')
};

function publicOrigin(version: string) {
  const files = new Map();
  const mirrors = new Map<string, Buffer>();
  for (const key of LOCKSTEP_PLATFORM_KEYS) {
    const base = `${RELEASE_BASE_URL}/${version}/${key}`;
    const fileName = `BazaarPlusPlus_${version}_${key}.bin`;
    const installer = Buffer.from(`${key} installer ${version}\n`);
    const record = (category: string, name: string) => ({
      url: `${base}/${category}/${name}`,
      size: 1,
      sha256: 'b'.repeat(64)
    });
    files.set(`${base}/updater/platform-manifest.json`, {
      schemaVersion: 1,
      version,
      platform: key,
      gitCommit: 'a'.repeat(40),
      installer: {
        url: `${base}/installer/${fileName}`,
        size: installer.length,
        sha256: sha256(installer)
      },
      updater: { ...record('updater', fileName), signature: 'signature' },
      signatureFile: record('updater', `${fileName}.sig`),
      game: { gameVersion: `1.0.13081-${key}`, managedSha256: 'd'.repeat(64) },
      managedPayload: {
        ...record('managed', `BazaarPlusPlus_${version}_${key}-managed.zip`),
        signature: 'managed-signature'
      },
      selfUpdatable: false,
      historyDatabaseUserVersion: 1,
      nonManagedPayloadDigest: 'e'.repeat(64)
    });
    const mirror = `https://mirror.example/${key}-${version}`;
    files.set(`${base}/mirror/mainland.json`, {
      schemaVersion: 1,
      version,
      platform: key,
      url: mirror,
      fileName,
      verified: true
    });
    mirrors.set(mirror, installer);
  }
  for (const [key, bytes] of Object.entries(fixtureDownloads)) {
    const published = JSON.parse(
      fs.readFileSync(
        path.join(import.meta.dirname, 'fixtures', `latest/${key}.json`),
        'utf8'
      )
    );
    files.set(`${RELEASE_BASE_URL}/latest/${key}.json`, published);
    mirrors.set(published.downloads[key].mainlandUrl, bytes);
  }
  return vi.fn(async (url: string) => {
    if (files.has(url))
      return new Response(JSON.stringify(files.get(url)), { status: 200 });
    const bytes = mirrors.get(url);
    return bytes
      ? new Response(new Uint8Array(bytes), { status: 200 })
      : new Response('', { status: 404 });
  });
}

test('verify-mirror is read-only: no store, no source alignment, VERSION only without --latest', async () => {
  const options = fixture();
  const file = path.join(
    options.workspaceRoot,
    'bazaarplusplus-installer/src-tauri/tauri.conf.json'
  );
  const config = JSON.parse(fs.readFileSync(file, 'utf8'));
  config.plugins.updater.endpoints = ['https://wrong.example/latest.json'];
  fs.writeFileSync(file, JSON.stringify(config));
  const version = readProductVersion(options.workspaceRoot);
  const fetch = publicOrigin(version);
  vi.stubGlobal('fetch', fetch);
  await main(['verify-mirror'], options);
  expect(options.log).toHaveBeenLastCalledWith(
    `Mainland mirror verified for ${version}`
  );
  fetch.mockClear();
  await main(['verify-mirror', '--platform', 'windows'], options);
  expect(fetch).not.toHaveBeenCalledWith(
    expect.stringContaining('/darwin-aarch64/'),
    expect.anything()
  );
  await main(['verify-mirror', '--latest'], options);
  expect(options.log).toHaveBeenLastCalledWith(
    'Mainland mirror verified for 3.1.2 / 3.1.1'
  );
  expect(options.log).toHaveBeenCalledWith(
    expect.stringMatching(/^android-aarch64: verified https:/)
  );
  await main(['verify-mirror', '--latest', '--platform', 'macos'], options);
  expect(options.log).toHaveBeenLastCalledWith(
    'Mainland mirror verified for 3.1.1'
  );
  expect(options.createStore).not.toHaveBeenCalled();
});

test.each([
  [
    'Cargo.lock root package',
    'bazaarplusplus-installer/src-tauri/Cargo.lock',
    (text: string) =>
      text.replace(
        /(\[\[package\]\]\r?\nname = "bppinstaller"\r?\nversion = ")[^"]+/,
        '$10.0.1'
      ),
    /cargoLockVersion=0\.0\.1/
  ]
])('check rejects a stale %s', async (_name, file, stale, error) => {
  const options = fixture();
  const target = path.join(options.workspaceRoot, file);
  const before = fs.readFileSync(target, 'utf8');
  fs.writeFileSync(target, stale(before));
  expect(fs.readFileSync(target, 'utf8')).not.toBe(before);
  await expect(main(['check'], options)).rejects.toThrow(/Version mismatch/);
  await expect(main(['check'], options)).rejects.toThrow(error);
  await main(['sync'], options);
  await main(['check'], options);
});

test('sync changes only the version line of tauri.conf.json', async () => {
  const options = fixture();
  const file = path.join(
    options.workspaceRoot,
    'bazaarplusplus-installer/src-tauri/tauri.conf.json'
  );
  const before = fs.readFileSync(file, 'utf8');
  const version = readProductVersion(options.workspaceRoot);
  fs.writeFileSync(path.join(options.workspaceRoot, 'VERSION'), '6.2.1\n');
  await main(['sync'], options);
  expect(fs.readFileSync(file, 'utf8')).toBe(
    before.replace(`"version": "${version}"`, '"version": "6.2.1"')
  );
});

const goldenFiles = [
  'latest.json',
  'latest/darwin-aarch64.json',
  'latest/windows-x86_64.json',
  'latest/android-aarch64.json'
];

function commitFixture(cwd: string, message: string) {
  runFixtureGit(['add', '-A'], { cwd });
  runFixtureGit(
    [
      '-c',
      'user.name=Release Anchor',
      '-c',
      'user.email=release-anchor@example.test',
      'commit',
      '-qm',
      message
    ],
    { cwd }
  );
  return runFixtureGit(['rev-parse', 'HEAD'], { cwd }).trim();
}

test('publish pipeline reproduces the shared fixtures', async () => {
  const { workspaceRoot } = fixture();
  const rootDir = path.join(workspaceRoot, 'bazaarplusplus-installer');
  const store = new MemoryStore();
  const run = (args: string[], extra: ReleaseMainOptions = {}) =>
    main(args, {
      workspaceRoot,
      log: () => {},
      createStore: () => store,
      ...extra
    });
  // The fixtures keep the share-page addresses their consumers pin, which
  // mirror no longer produces: it derives the address from the mirror host.
  const recordMirror = async (version: string, key: string, url: string) => {
    const current = JSON.parse(
      (await store.get(candidateCurrentKey(version, key)))!.bytes.toString()
    );
    const fragment = JSON.parse(
      (await store.get(
        candidateFragmentKey(version, current.buildId, key)
      ))!.bytes.toString()
    );
    const record = buildMirrorRecord({
      version,
      platform: key,
      url,
      fileName: mirrorFileName(fragment),
      verified: true
    });
    await store.put(
      candidateMirrorRecordKey(version, current.buildId, key),
      Buffer.from(JSON.stringify(record)),
      { ifNoneMatch: true }
    );
  };
  const release = async (version: string) => {
    fs.writeFileSync(path.join(workspaceRoot, 'VERSION'), `${version}\n`);
    await run(['sync']);
    return commitFixture(workspaceRoot, `Release ${version}`);
  };
  const build = (
    platform: TauriBuildPlatform,
    version: string,
    artifact: Record<string, string>
  ) => {
    const { managed } = writeArtifacts(rootDir, platform, {
      version,
      managedPayload: `${platform} managed payload ${version}\n`,
      managedSignature: `${platform}-managed-signature-${version}`,
      ...artifact
    });
    createArtifactManifest({
      rootDir,
      platform,
      version,
      managedPayload: managed
    });
  };

  runFixtureGit(['init', '-q'], { cwd: workspaceRoot });
  const exclude = path.join(workspaceRoot, '.git/info/exclude');
  fs.mkdirSync(path.dirname(exclude), { recursive: true });
  fs.appendFileSync(
    exclude,
    'bazaarplusplus-installer/src-tauri/target/\nbazaarplusplus-installer/src-tauri/resources/\n'
  );

  const lockstepCommit = await release('3.1.1');
  build('windows', '3.1.1', {
    installer: 'windows installer 3.1.1\n',
    signature: 'windows-signature\n'
  });
  build('macos', '3.1.1', {
    installer: 'macos installer 3.1.1\n',
    updater: 'macos updater 3.1.1\n',
    signature: 'macos-signature\n'
  });
  await run(['upload', '--platform', 'windows']);
  await run(['upload', '--platform', 'macos']);
  await recordMirror(
    '3.1.1',
    'windows-x86_64',
    'https://cauyxy.lanzout.com/bppwin311'
  );
  await recordMirror(
    '3.1.1',
    'darwin-aarch64',
    'https://cauyxy.lanzout.com/bppmac311'
  );
  await run(['promote'], { now: new Date('2026-09-19T00:00:00.000Z') });
  // Promote Android 3.1.1 first so 3.1.2 genuinely evaluates selfUpdatable: true against it.
  await uploadAndroid(store, {
    version: '3.1.1',
    gitCommit: lockstepCommit,
    baseUrl: RELEASE_BASE_URL
  });
  await run(['promote', '--platform', 'android', '--without-mainland-mirror'], {
    now: new Date('2026-09-19T00:00:00.000Z')
  });

  const aheadCommit = await release('3.1.2');
  build('windows', '3.1.2', {
    installer: 'windows installer 3.1.2\n',
    signature: 'windows-signature-3.1.2\n'
  });
  await run(['upload', '--platform', 'windows']);
  await recordMirror(
    '3.1.2',
    'windows-x86_64',
    'https://cauyxy.lanzout.com/bppwin312'
  );
  await run(['promote', '--platform', 'windows'], {
    now: new Date('2026-09-20T00:00:00.000Z')
  });

  await uploadAndroid(store, {
    version: '3.1.2',
    gitCommit: aheadCommit,
    baseUrl: RELEASE_BASE_URL
  });
  await recordMirror(
    '3.1.2',
    'android-aarch64',
    'https://cauyxy.lanzout.com/bppapk312'
  );
  const latestBefore = (await store.get('latest.json'))!.bytes;
  await run(['promote', '--platform', 'android'], {
    now: new Date('2026-09-21T00:00:00.000Z')
  });
  expect((await store.get('latest.json'))!.bytes.equals(latestBefore)).toBe(
    true
  );

  // The temporary checkout's commits depend on every copied file; the
  // fixtures keep synthetic commits instead.
  for (const file of goldenFiles) {
    if (file.startsWith('latest/')) {
      const modFile = file.replace('latest/', 'latest/mod/');
      expect((await store.get(modFile))!.bytes).toEqual(
        (await store.get(file))!.bytes
      );
    }
    const published = (await store.get(file))!.bytes
      .toString('utf8')
      .replaceAll(lockstepCommit, 'a'.repeat(40))
      .replaceAll(aheadCommit, 'c'.repeat(40));
    const produced = `${JSON.stringify(JSON.parse(published), null, 2)}\n`;
    const golden = path.join(import.meta.dirname, 'fixtures', file);
    if (process.env.BPP_UPDATE_GOLDENS === '1')
      fs.writeFileSync(golden, produced);
    expect(produced, file).toBe(fs.readFileSync(golden, 'utf8'));
  }
});

test('mirror pulls the uploaded App APK, records the derived address once, and promote publishes it', async () => {
  const options = fixture();
  const version = readProductVersion(options.workspaceRoot);
  const store = new MemoryStore();
  const network = mirrorNetwork(store, RELEASE_BASE_URL);
  const runSsh = vi.fn(network.runSsh);
  const run = (args: string[]) =>
    main(args, {
      ...options,
      createStore: () => store,
      fetchImpl: network.fetchImpl,
      runSsh
    });
  const commit = 'a'.repeat(40);
  const buildId = candidateBuildId(commit);
  const { fragment } = await uploadAndroid(store, {
    version,
    gitCommit: commit,
    baseUrl: RELEASE_BASE_URL
  });
  vi.stubEnv('MAINLAND_MIRROR_SSH_KEY', '');
  await expect(run(['mirror', '--platform', 'android'])).rejects.toThrow(
    /mirror requires MAINLAND_MIRROR_SSH_KEY/
  );
  expect(runSsh).not.toHaveBeenCalled();
  vi.stubEnv('MAINLAND_MIRROR_SSH_KEY', 'mirror-key\n');
  await run(['mirror', '--platform', 'android', '--build', commit]);
  const apk = `BazaarPlusPlus_${version}_android-aarch64.apk`;
  const url = `https://1.14.150.142/bazaarplusplus/${version}/${buildId}/${apk}`;
  expect(options.log).toHaveBeenLastCalledWith(
    `Recorded android mainland mirror for ${version}: ${url}`
  );
  expect(network.requests).toEqual([url]);
  expect(network.served.get(`${version}/${buildId}/${apk}`)).toEqual(
    store.objects.get(fragment.app.url.slice(RELEASE_BASE_URL.length + 1))!
      .bytes
  );
  await run(['promote', '--platform', 'android', '--build', buildId]);
  const published = JSON.parse(
    (await store.get('latest/android-aarch64.json'))!.bytes.toString()
  );
  expect(published.downloads['android-aarch64'].mainlandUrl).toBe(url);
  runSsh.mockClear();
  await expect(run(['mirror', '--platform', 'android'])).rejects.toThrow(
    /has already published/
  );
  expect(runSsh).not.toHaveBeenCalled();
});

test('internal ownership dispatch requires a live build lock and does not run product alignment', async () => {
  const workspaceRoot = fs.mkdtempSync(
    path.join(os.tmpdir(), 'bpp-build-owner-')
  );
  roots.push(workspaceRoot);
  const file = path.join(
    workspaceRoot,
    'bazaarplusplus-installer/src-tauri/target/payload.lock'
  );
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(
    file,
    JSON.stringify({
      token: 'owned',
      kind: 'build',
      host: os.hostname(),
      pid: process.pid
    })
  );
  vi.stubEnv('BPP_RELEASE_LOCK_TOKEN', 'wrong');
  await expect(main(['assert-build-owner'], { workspaceRoot })).rejects.toThrow(
    /product build lock/
  );
  vi.stubEnv('BPP_RELEASE_LOCK_TOKEN', 'owned');
  await main(['assert-build-owner'], { workspaceRoot });
});

interface EditableLock {
  entries: Record<string, object | null>;
}
function editLock(
  options: { workspaceRoot: string },
  mutate: (lock: EditableLock) => void
) {
  const file = path.join(options.workspaceRoot, GAME_LIBS_LOCK_PATH);
  const lock = JSON.parse(fs.readFileSync(file, 'utf8')) as EditableLock;
  mutate(lock);
  fs.writeFileSync(file, `${JSON.stringify(lock, null, 2)}\n`);
}
const windowsOnlineEntry = {
  gameVersion: '1.0.12600-windows-x64-0a1b2c3d',
  sha256: 'b'.repeat(64),
  buildid: '25661999',
  steamBranch: 'public',
  capturedAt: '2026-09-01T00:00:00.000Z'
};

test('check fails on a Snapshot Lock missing a key or holding a malformed sha256', async () => {
  const missing = fixture();
  editLock(missing, (lock) => {
    delete lock.entries['windows-ptr'];
  });
  await expect(main(['check'], missing)).rejects.toThrow(
    /exactly the keys macos-online, .*, android-publisher, android-play/
  );
  const malformed = fixture();
  editLock(malformed, (lock) => {
    lock.entries['windows-online'] = {
      ...windowsOnlineEntry,
      sha256: 'not-a-digest'
    };
  });
  await expect(main(['check'], malformed)).rejects.toThrow(
    /Lock entry windows-online has an invalid sha256/
  );
  await expect(
    main(['upload', '--platform', 'windows'], malformed)
  ).rejects.toThrow(/invalid sha256/);
  expect(malformed.createStore).not.toHaveBeenCalled();
});

test('check warns on empty and stale Snapshot Lock entries and still passes', async () => {
  const options = fixture();
  editLock(options, (lock) => {
    for (const key of Object.keys(lock.entries)) lock.entries[key] = null;
    lock.entries['windows-online'] = windowsOnlineEntry;
    lock.entries['windows-staging'] = {
      gameVersion: '1.0.12575-staging-windows-x64-fecb8f8e',
      sha256: 'c'.repeat(64),
      buildid: '25661913',
      steamBranch: 'staging',
      capturedAt: '2026-10-01T00:00:00.000Z'
    };
  });
  await main(['check'], {
    ...options,
    now: new Date('2026-10-03T00:00:00.000Z')
  });
  const lines = options.log.mock.calls.map(([line]) => line);
  const warnings = lines.filter((line) => line.startsWith('WARNING: '));
  expect(warnings).toHaveLength(7);
  expect(
    warnings.filter((line) => line.includes('no snapshot captured'))
  ).toHaveLength(4);
  expect(warnings).toContainEqual(
    expect.stringMatching(/^WARNING: macos-online: no snapshot captured/)
  );
  expect(warnings).toContainEqual(
    expect.stringMatching(
      /^WARNING: android-play: no Interop Snapshot captured; run 'just mod::snapshot-android <APK>\.\.\.', then 'just mod::publish android play'/
    )
  );
  expect(warnings).toContainEqual(
    expect.stringMatching(
      /^WARNING: windows-online: 1\.0\.12600-windows-x64-0a1b2c3d was captured 32 days ago \(staleAfterDays 30\)/
    )
  );
  expect(warnings.some((line) => line.includes('windows-staging'))).toBe(false);
  expect(lines.at(-1)).toMatch(
    /Snapshot Lock and release configuration aligned/
  );
});

test.each([
  [
    'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/BazaarPlusPlus.history-database.json'
  ],
  ['bazaarplusplus-installer/src-tauri/history-database-compatibility.json']
])('check fails when only %s renames the Data Root', async (file) => {
  const options = fixture();
  await main(['check'], options);
  const target = path.join(options.workspaceRoot, file);
  const contract = JSON.parse(fs.readFileSync(target, 'utf8'));
  fs.writeFileSync(
    target,
    JSON.stringify({ ...contract, dataRootDirectoryName: 'BazaarPlusPlusV0' })
  );
  await expect(main(['check'], options)).rejects.toThrow(
    /Data Root BazaarPlusPlusV\d[\s\S]*installer reads BazaarPlusPlusV\d/
  );
  expect(options.createStore).not.toHaveBeenCalled();
});

test.each([
  'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/Paths/PathConstants.cs',
  'bazaarplusplus-mod/src/BazaarPlusPlus.Updater/UpdaterRun.cs',
  'bazaarplusplus-installer/src-tauri/src/config.rs',
  'bazaarplusplus-android/app/src/main/java/com/bazaarplusplus/android/launch/AppFiles.java'
])(
  'check fails when source constant in %s drifts from the Data Root',
  async (file) => {
    const options = fixture();
    await main(['check'], options);
    const target = path.join(options.workspaceRoot, file);
    const original = fs.readFileSync(target, 'utf8');
    const mutated = original.replace(
      '"BazaarPlusPlusV7"',
      '"BazaarPlusPlusV6"'
    );
    expect(mutated).not.toBe(original);
    fs.writeFileSync(target, mutated);
    await expect(main(['check'], options)).rejects.toThrow(
      /Data Root directory name must agree across mod, Updater, installer, and Android[\s\S]*BazaarPlusPlusV6/
    );
    expect(options.createStore).not.toHaveBeenCalled();
  }
);

test('check and announcements commands reject invalid tracked data before any upload', async () => {
  const options = fixture();
  await main(['announcements', 'check'], options);
  await main(['announcements', 'publish'], options);
  await expect(
    main(['announcements', 'check', '--upload'], options)
  ).rejects.toThrow();
  fs.writeFileSync(
    path.join(options.workspaceRoot, 'release/announcements.json'),
    '{}'
  );
  for (const args of [
    ['check'],
    ['announcements', 'check'],
    ['announcements', 'publish', '--upload']
  ]) {
    await expect(main(args, options)).rejects.toThrow(/schemaVersion/);
  }
  expect(options.createStore).not.toHaveBeenCalled();
});
