import { execFileSync } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { expect, test, vi } from 'vite-plus/test';
import { peFixture } from '../test-support/pe-fixture.ts';

import {
  RUNTIME_ARCHIVE,
  RUNTIME_FACTS,
  UPDATER_ASSET,
  buildInteropPackage,
  buildRuntimeZip,
  compressZip,
  loaderInteropRoots,
  payloadInteropRoots,
  devSignInterop,
  stageAndroidAppRuntime,
  stageCarriedRelease
} from './android-app.ts';
import { adaptationPaths, type AndroidBuildRecord } from './android-release.ts';
import { WORKSPACE_ROOT } from '../product.ts';
import { interopStatement } from './android-interop.ts';
import { platformInventory } from '../payload/payload-inventory.ts';
import { buildZipBuffer, readZipEntries } from '../payload/payload-zip.ts';
import type { AndroidCarriedRelease } from '../manifest.ts';

const sha256 = (bytes: string | NodeJS.ArrayBufferView): string =>
  crypto.createHash('sha256').update(bytes).digest('hex');
const tempDir = (prefix: string): string =>
  fs.mkdtempSync(path.join(os.tmpdir(), `bpp-android-app-${prefix}-`));
const write = (root: string, relative: string, content: string): string => {
  const file = path.join(root, relative);
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, content);
  return file;
};
const unxz = (archive: Buffer): Buffer =>
  execFileSync('xz', ['--decompress', '--stdout'], { input: archive });
const names = (zip: Buffer): string[] =>
  readZipEntries(zip).map(({ name }) => name);

function interopFixture() {
  const root = tempDir('interop');
  write(root, 'Assembly-CSharp.dll', 'game proxies');
  write(root, 'Il2Cppmscorlib.dll', 'corlib proxies');
  write(root, 'nested/ignored.dll', 'not a top-level file');
  return root;
}

function loaderFixture() {
  const root = tempDir('loader');
  write(root, 'assets/LemonLoader/payload.json', '{}');
  write(root, 'assets/LemonLoader/runtime/loader/MelonLoader.dll', 'loader');
  write(root, 'assets/LemonLoader/runtime/dotnet/System.Runtime.dll', 'bcl');
  write(root, 'lib/arm64-v8a/libmain.so', 'bootstrap');
  return root;
}

test('the Interop Package holds only top-level interop files under LemonLoader’s asset root', () => {
  const interop = interopFixture();
  write(interop, 'MethodAddressToToken.db', 'dead');
  write(interop, 'MethodXrefScanCache.db', 'dead');
  const zip = buildInteropPackage(interop);
  expect(names(zip)).toEqual([
    'assets/LemonLoader/runtime/interop/Assembly-CSharp.dll',
    'assets/LemonLoader/runtime/interop/Il2Cppmscorlib.dll'
  ]);
  expect(sha256(buildInteropPackage(interop))).toBe(sha256(zip));
});

test('the Interop Package refuses a directory without the game proxies', () => {
  const root = tempDir('empty-interop');
  write(root, 'Il2Cppmscorlib.dll', 'corlib proxies');
  expect(() => buildInteropPackage(root)).toThrow(/Assembly-CSharp\.dll/);
});

test('the runtime zip carries the Loader Release assets and the Updater as the packaged deployment', () => {
  const loader = loaderFixture();
  const updater = write(tempDir('updater'), 'BazaarPlusPlus.Updater.dll', 'u');
  const zip = buildRuntimeZip({ loaderPath: loader, updaterDll: updater });
  expect(names(zip).sort()).toEqual(
    [
      'assets/LemonLoader/payload.json',
      'assets/LemonLoader/runtime/dotnet/System.Runtime.dll',
      'assets/LemonLoader/runtime/loader/MelonLoader.dll',
      UPDATER_ASSET
    ].sort()
  );
  expect(
    sha256(buildRuntimeZip({ loaderPath: loader, updaterDll: updater }))
  ).toBe(sha256(zip));
  expect(() =>
    buildRuntimeZip({ loaderPath: tempDir('bare'), updaterDll: updater })
  ).toThrow(/not an unpacked Loader Release/);
});

test('staging writes the runtime zip, its facts and the native libraries the App packages', () => {
  const loader = loaderFixture();
  const updater = write(tempDir('updater'), 'BazaarPlusPlus.Updater.dll', 'u');
  const sqlite = write(tempDir('native'), 'libe_sqlite3.so', 'sqlite');
  const outDir = path.join(tempDir('out'), 'runtime');
  write(outDir, 'stale.txt', 'left from an earlier stage');

  const facts = stageAndroidAppRuntime({
    loaderPath: loader,
    loader: { tag: 'v0.0.0-test', sha256: 'a'.repeat(64) },
    updaterDll: updater,
    nativeLibs: { 'libe_sqlite3.so': sqlite },
    outDir
  });

  expect(fs.existsSync(path.join(outDir, 'stale.txt'))).toBe(false);
  expect(fs.readdirSync(path.join(outDir, 'jniLibs/arm64-v8a')).sort()).toEqual(
    ['libe_sqlite3.so', 'libmain.so']
  );
  const zip = unxz(
    fs.readFileSync(path.join(outDir, 'assets', RUNTIME_ARCHIVE))
  );
  expect(
    readZipEntries(zip).map(({ name, data }) => [name, String(data)])
  ).toEqual(
    expect.arrayContaining([
      ['assets/LemonLoader/payload.json', '{}'],
      ['assets/LemonLoader/runtime/loader/MelonLoader.dll', 'loader'],
      ['assets/LemonLoader/runtime/dotnet/System.Runtime.dll', 'bcl'],
      [UPDATER_ASSET, 'u']
    ])
  );
  expect(facts).toEqual({
    schemaVersion: 1,
    loader: { tag: 'v0.0.0-test', sha256: 'a'.repeat(64) },
    updaterSha256: sha256('u'),
    runtimeZipSha256: sha256(zip),
    nonManagedPayloadDigest: null
  });
  expect(
    JSON.parse(
      fs.readFileSync(path.join(outDir, 'assets', RUNTIME_FACTS), 'utf8')
    )
  ).toEqual(facts);
});

test('the runtime archive compresses across files', () => {
  const loader = loaderFixture();
  // 100 kB of entropy as hex. Deflating each file first would shift the second
  // copy off byte boundaries and hide it from xz.
  const noise = crypto.randomBytes(100_000).toString('hex');
  write(loader, 'assets/LemonLoader/first.dll', noise);
  write(loader, 'assets/LemonLoader/second.dll', `other start ${noise}`);
  const updaterDll = write(
    tempDir('updater'),
    'BazaarPlusPlus.Updater.dll',
    'u'
  );
  const archive = compressZip(
    buildRuntimeZip({ loaderPath: loader, updaterDll })
  );
  expect(archive.length).toBeGreaterThan(100_000);
  expect(archive.length).toBeLessThan(130_000);
});

test('compressing the runtime ignores the xz settings of the shell and names a missing xz', () => {
  const zip = Buffer.from('runtime bytes '.repeat(500));
  const expected = compressZip(zip);
  vi.stubEnv('XZ_DEFAULTS', '--check=none');
  vi.stubEnv('XZ_OPT', '--format=lzma');
  try {
    expect(compressZip(zip).equals(expected)).toBe(true);
  } finally {
    vi.unstubAllEnvs();
  }
  expect(unxz(expected).equals(zip)).toBe(true);
  expect(() =>
    compressZip(zip, { xz: path.join(tempDir('no-xz'), 'xz') })
  ).toThrow(/needs the xz command/);
});

const CARRIED_FIXTURE = path.join(
  WORKSPACE_ROOT,
  'release/fixtures/android-carried-packages'
);

function carriedZips(packages: Record<string, string>[]) {
  const dir = tempDir('packages');
  return packages.map((files, index) => {
    const file = path.join(dir, `${index}.zip`);
    fs.writeFileSync(
      file,
      buildZipBuffer(
        Object.entries(files).map(([name, text]) => ({
          name,
          data: Buffer.from(text)
        }))
      )
    );
    return { file, sha256: sha256(fs.readFileSync(file)) };
  });
}

test('the carried archives hold every package and store a shared file once', () => {
  const interop = 'assets/LemonLoader/runtime/interop';
  const outDir = tempDir('carried');
  const release = { version: '1.2.3' } as unknown as AndroidCarriedRelease;
  stageCarriedRelease({
    outDir,
    release,
    interop: carriedZips([
      {
        [`${interop}/Assembly-CSharp.dll`]: 'publisher proxies',
        [`${interop}/Il2Cppmscorlib.dll`]: 'shared corlib'
      },
      {
        [`${interop}/Assembly-CSharp.dll`]: 'play proxies',
        [`${interop}/Il2Cppmscorlib.dll`]: 'shared corlib'
      }
    ]),
    managed: carriedZips([
      {
        'manifest.txt': 'version 1',
        'files/MelonLoader/Mods/Core.dll': 'core'
      },
      { 'manifest.txt': 'version 2', 'files/MelonLoader/Mods/Core.dll': 'core' }
    ])
  });
  const dir = path.join(outDir, 'assets/bpp-release');
  expect(fs.readdirSync(dir).sort()).toEqual([
    'interop.zip.xz',
    'managed.zip.xz',
    'packages.json',
    'release.json'
  ]);
  const interopEntries = readZipEntries(
    unxz(fs.readFileSync(path.join(dir, 'interop.zip.xz')))
  );
  expect(
    interopEntries.map(({ name, data }) => [name, String(data)]).sort()
  ).toEqual(
    [
      ['Assembly-CSharp.dll', 'publisher proxies'],
      ['Assembly-CSharp.dll', 'play proxies'],
      ['Il2Cppmscorlib.dll', 'shared corlib']
    ]
      .map(([name, text]) => [`${interop}/${name}/${sha256(text!)}`, text])
      .sort()
  );
  // CarriedPackageTest reads the same fixture. Another xz version may write other archive bytes.
  if (process.env.BPP_UPDATE_GOLDENS === '1')
    for (const name of ['interop.zip.xz', 'managed.zip.xz', 'packages.json']) {
      fs.mkdirSync(CARRIED_FIXTURE, { recursive: true });
      fs.copyFileSync(path.join(dir, name), path.join(CARRIED_FIXTURE, name));
    }
  const read = (root: string, name: string) =>
    fs.readFileSync(path.join(root, name));
  expect(String(read(dir, 'packages.json'))).toBe(
    String(read(CARRIED_FIXTURE, 'packages.json'))
  );
  for (const name of ['interop.zip.xz', 'managed.zip.xz'])
    expect(
      unxz(read(dir, name)).equals(unxz(read(CARRIED_FIXTURE, name)))
    ).toBe(true);
});

test('the carried archives match versions of a file 10 MB apart and refuse a mislabelled package', () => {
  // Entropy with a different start, as two builds of one interop assembly have.
  const noise = crypto.randomBytes(5_000_000).toString('hex');
  const packages = carriedZips([
    { 'large.dll': `publisher ${noise}` },
    { 'large.dll': `play ${noise}` }
  ]);
  const outDir = tempDir('carried-large');
  const release = {} as AndroidCarriedRelease;
  stageCarriedRelease({ outDir, release, interop: packages, managed: [] });
  const size = fs.statSync(
    path.join(outDir, 'assets/bpp-release/interop.zip.xz')
  ).size;
  expect(size).toBeGreaterThan(5_000_000);
  expect(size).toBeLessThan(6_500_000);
  expect(() =>
    stageCarriedRelease({
      outDir,
      release,
      interop: [],
      managed: [{ file: packages[0]!.file, sha256: packages[1]!.sha256 }]
    })
  ).toThrow(/is not the package/);
}, 60_000);

test('the Payload Inventory names the APK paths of what staging writes', () => {
  const outDir = path.join(tempDir('inventory'), 'runtime');
  stageAndroidAppRuntime({
    loaderPath: loaderFixture(),
    loader: { tag: 'v0.0.0-test', sha256: 'a'.repeat(64) },
    updaterDll: write(tempDir('updater'), 'BazaarPlusPlus.Updater.dll', 'u'),
    nativeLibs: {
      'libBppAttest.so': write(tempDir('native'), 'libBppAttest.so', 'a'),
      'libe_sqlite3.so': write(tempDir('native'), 'libe_sqlite3.so', 's')
    },
    outDir
  });
  // Gradle packages assets/ as is and jniLibs/<abi>/ as lib/<abi>/.
  const staged = [
    ...fs.readdirSync(path.join(outDir, 'assets')).map((n) => `assets/${n}`),
    ...fs
      .readdirSync(path.join(outDir, 'jniLibs/arm64-v8a'))
      .map((n) => `lib/arm64-v8a/${n}`)
  ];
  const inApk = platformInventory('android')
    .filter(
      (entry) =>
        entry.producer === 'android-app' && /^(lib|assets)\//.test(entry.path)
    )
    .map((entry) => entry.path);
  expect(inApk.length).toBeGreaterThan(0);
  expect(staged).toEqual(expect.arrayContaining(inApk));
});

test('devSignInterop signs the interop statement offline with a development RSA key', () => {
  const dir = tempDir('dev-sign');
  const zipPath = write(dir, 'interop.zip', 'zip-bytes');
  const { privateKey, publicKey } = crypto.generateKeyPairSync('rsa', {
    modulusLength: 2048
  });
  const keyFile = write(
    dir,
    'key.pem',
    privateKey.export({ type: 'pkcs8', format: 'pem' }).toString()
  );
  const il2cpp = 'a'.repeat(64);
  const metadata = 'b'.repeat(64);
  const purpose = 'release 6.4.5';
  const signature = devSignInterop({
    zip: zipPath,
    il2cpp,
    metadata,
    purpose,
    keyFile
  });
  const statement = interopStatement({
    zipSha256: sha256('zip-bytes'),
    il2cppSha256: il2cpp,
    metadataSha256: metadata,
    purpose
  });
  expect(
    crypto.verify(
      'sha256',
      statement,
      publicKey,
      Buffer.from(signature, 'base64')
    )
  ).toBe(true);
});

test('prunes to transitive DLLs and the manifest and requires the loader corlib', () => {
  const dir = interopFixture();
  const root = path.join(dir, 'Mod.dll');
  fs.writeFileSync(root, peFixture(['Assembly-CSharp']));
  fs.writeFileSync(path.join(dir, 'Assembly-CSharp.dll'), peFixture(['Proxy']));
  fs.writeFileSync(path.join(dir, 'Proxy.dll'), peFixture([]));
  fs.writeFileSync(path.join(dir, 'Il2Cppmscorlib.dll'), peFixture([]));
  write(dir, 'Unused.dll', 'unused');
  write(dir, 'cache.db', 'unused');
  write(dir, 'extra.txt', 'unused');
  write(dir, 'interop-manifest.json', '{}');
  const pack = () => buildInteropPackage(dir, { rootAssemblies: [root] });
  expect(names(pack()).map((name) => path.posix.basename(name))).toEqual([
    'Assembly-CSharp.dll',
    'Il2Cppmscorlib.dll',
    'interop-manifest.json',
    'Proxy.dll'
  ]);
  fs.unlinkSync(path.join(dir, 'Il2Cppmscorlib.dll'));
  expect(pack).toThrow(/Il2Cppmscorlib/);
});

// Exercise the real PE tables when the corresponding private snapshots and
// production payloads are available after release::prepare android.
for (const [source, versionCode, count] of [
  ['publisher', 13659, 90],
  ['play', 13670, 92]
] as const) {
  const { payload, buildRecord } = adaptationPaths(WORKSPACE_ROOT, source);
  const record = fs.existsSync(buildRecord)
    ? (JSON.parse(fs.readFileSync(buildRecord, 'utf8')) as AndroidBuildRecord)
    : undefined;
  if (!record || record.lockEntry.versionCode !== versionCode) continue;
  const { interopPath: interop, loaderPath: loader } = record;
  test(`packs the staged ${source} adaptation for ${versionCode}`, () => {
    const rootAssemblies = [
      ...payloadInteropRoots(payload),
      ...loaderInteropRoots(loader)
    ];
    const zip = buildInteropPackage(interop, { rootAssemblies });
    const entries = names(zip);
    expect(
      fs.readdirSync(interop).filter((name) => name.endsWith('.dll'))
    ).toHaveLength(181);
    expect(entries.filter((name) => name.endsWith('.dll'))).toHaveLength(count);
    expect(entries.filter((name) => !name.endsWith('.dll'))).toEqual([
      'assets/LemonLoader/runtime/interop/interop-manifest.json'
    ]);
    expect(zip.length).toBeLessThan(15_000_000);
  });
}
