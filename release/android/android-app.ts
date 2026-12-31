import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import process from 'node:process';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';
import { reachableInteropAssemblies } from '../snapshots/pe-assembly-refs.ts';
import { buildZipBuffer, readZipEntries } from '../payload/payload-zip.ts';
import { interopStatement, signInteropStatement } from './android-interop.ts';
import { gameLibsStoreFromEnvironment } from '../snapshots/game-assembly-snapshot.ts';
import {
  LOADER_MANAGED_DIRECTORY,
  fetchInteropSnapshot,
  interopDirectoryRecords
} from '../snapshots/interop-snapshot.ts';
import {
  ANDROID_SOURCES,
  lockedInteropEntry
} from '../snapshots/snapshot-lock.ts';
import type { LoaderPin } from '../snapshots/snapshot-lock.ts';
import type { AndroidCarriedRelease } from '../manifest.ts';

// The App strips the runtime and interop asset prefixes when installing the two LemonLoader directories.

const WORKSPACE_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  '../..'
);
const sha256 = (bytes: string | NodeJS.ArrayBufferView): string =>
  crypto.createHash('sha256').update(bytes).digest('hex');

type RuntimeLoader = Pick<LoaderPin, 'tag' | 'sha256'>;

export interface RuntimeFacts {
  schemaVersion: number;
  loader: RuntimeLoader;
  updaterSha256: string;
  runtimeZipSha256: string;
  nonManagedPayloadDigest: string | null;
}

export interface BuildRuntimeZipOptions {
  loaderPath: string;
  updaterDll: string;
}

export interface StageAndroidAppRuntimeOptions {
  loaderPath: string;
  loader: RuntimeLoader;
  updaterDll: string;
  nativeLibs: Record<string, string>;
  nonManagedPayloadDigest?: string | null;
  outDir: string;
}

export interface CarriedZip {
  sha256: string;
  file: string;
}

export interface StageCarriedReleaseOptions {
  outDir: string;
  release: AndroidCarriedRelease;
  interop: CarriedZip[];
  managed: CarriedZip[];
}

// Archive name to package zip digest to the archive entries of that package.
export interface CarriedPackages {
  schemaVersion: number;
  archives: Record<string, Record<string, string[]>>;
}

interface BuildUpdaterOptions {
  modRoot: string;
  loaderPath: string;
}

export const RUNTIME_ARCHIVE = 'lemon-runtime.zip.xz';
export const RUNTIME_FACTS = 'bpp-runtime.json';
export const RUNTIME_SCHEMA_VERSION = 1;
export const CARRIED_RELEASE_DIR = 'bpp-release';
export const CARRIED_RELEASE_FILE = 'release.json';
export const CARRIED_PACKAGES_FILE = 'packages.json';
export const CARRIED_PACKAGES_SCHEMA_VERSION = 1;
export const CARRIED_INTEROP_ARCHIVE = 'interop.zip.xz';
export const CARRIED_MANAGED_ARCHIVE = 'managed.zip.xz';
const ASSET_ROOT = 'assets/LemonLoader';
export const INTEROP_ASSET_ROOT = `${ASSET_ROOT}/runtime/interop`;
export const UPDATER_ASSET = `${ASSET_ROOT}/deployment/Plugins/BazaarPlusPlus.Updater.dll`;
const ABI = 'arm64-v8a';
const LOADER_BOOTSTRAP = `lib/${ABI}/libmain.so`;

function filesUnder(root: string): string[] {
  const files: string[] = [];
  const walk = (directory: string): void => {
    for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
      const absolute = path.join(directory, entry.name);
      if (entry.isDirectory()) walk(absolute);
      else if (entry.isFile()) files.push(absolute);
      else throw new Error(`${absolute} is neither a file nor a directory`);
    }
  };
  walk(root);
  return files;
}

const zipEntry = (name: string, data: Buffer) => ({ name, data, mode: 0o644 });

export function loaderInteropRoots(loaderPath: string): string[] {
  const net = path.join(loaderPath, LOADER_MANAGED_DIRECTORY);
  return [
    path.join(net, '../Dependencies/SupportModules/Il2Cpp.dll'),
    ...fs
      .readdirSync(net)
      .filter((name) => /^Il2CppInterop\..+\.dll$/.test(name))
      .map((name) => path.join(net, name))
  ];
}

export function payloadInteropRoots(payload: string): string[] {
  return ['Mods', 'UserLibs']
    .flatMap((dir) => filesUnder(path.join(payload, 'MelonLoader', dir)))
    .filter((file) => file.endsWith('.dll'));
}

function interopPackage(interopPath: string, roots?: readonly string[]) {
  const names = interopDirectoryRecords(interopPath).map((record) =>
    path.posix.basename(record.path)
  );
  const reachable = roots?.length
    ? reachableInteropAssemblies(interopPath, roots)
    : undefined;
  if (reachable && !reachable.has('Il2Cppmscorlib'))
    throw new Error('Pruned Interop Package lacks Il2Cppmscorlib.dll');
  const dll = (name: string) => name.endsWith('.dll');
  const included = names.filter((name) =>
    reachable
      ? name === 'interop-manifest.json' ||
        (dll(name) && reachable.has(name.slice(0, -4)))
      : !name.endsWith('.db')
  );
  const zip = buildZipBuffer(
    included.map((name) =>
      zipEntry(
        `${INTEROP_ASSET_ROOT}/${name}`,
        fs.readFileSync(path.join(interopPath, name))
      )
    )
  );
  return {
    zip,
    packed: included.filter(dll).length,
    total: names.filter(dll).length
  };
}

export function buildInteropPackage(
  interopPath: string,
  options?: { rootAssemblies?: readonly string[] }
): Buffer {
  return interopPackage(interopPath, options?.rootAssemblies).zip;
}

export function buildRuntimeZip({
  loaderPath,
  updaterDll
}: BuildRuntimeZipOptions): Buffer {
  const root = path.join(loaderPath, ASSET_ROOT);
  if (!fs.existsSync(path.join(root, 'payload.json')))
    throw new Error(`${loaderPath} is not an unpacked Loader Release`);
  const entries = filesUnder(root).map((absolute) =>
    zipEntry(
      `${ASSET_ROOT}/${path.relative(root, absolute).split(path.sep).join('/')}`,
      fs.readFileSync(absolute)
    )
  );
  entries.push(zipEntry(UPDATER_ASSET, fs.readFileSync(updaterDll)));
  // xz compresses across entries, so the entries themselves must stay uncompressed.
  return buildZipBuffer(entries, { store: true });
}

// The App needs about as much memory as the dictionary to unpack.
export function compressZip(
  zip: Buffer,
  { dictionaryMiB = 8, xz = 'xz' }: { dictionaryMiB?: number; xz?: string } = {}
): Buffer {
  const env = { ...process.env };
  delete env.XZ_DEFAULTS;
  delete env.XZ_OPT;
  try {
    return execFileSync(
      xz,
      [
        '--compress',
        '--stdout',
        '--threads=1',
        `--lzma2=preset=6,dict=${dictionaryMiB}MiB`
      ],
      { input: zip, env, maxBuffer: zip.length + 1024 * 1024 }
    );
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
    throw new Error(
      `Packing the Android App needs the xz command (macOS: brew install xz; Debian and Ubuntu: apt install xz-utils)`,
      { cause: error }
    );
  }
}

// A development build has no nonManagedPayloadDigest.
export function stageAndroidAppRuntime({
  loaderPath,
  loader,
  updaterDll,
  nativeLibs,
  nonManagedPayloadDigest = null,
  outDir
}: StageAndroidAppRuntimeOptions): RuntimeFacts {
  fs.rmSync(outDir, { recursive: true, force: true });
  const assets = path.join(outDir, 'assets');
  const jniLibs = path.join(outDir, 'jniLibs', ABI);
  fs.mkdirSync(assets, { recursive: true });
  fs.mkdirSync(jniLibs, { recursive: true });
  const runtimeZip = buildRuntimeZip({ loaderPath, updaterDll });
  fs.writeFileSync(path.join(assets, RUNTIME_ARCHIVE), compressZip(runtimeZip));
  fs.copyFileSync(
    path.join(loaderPath, LOADER_BOOTSTRAP),
    path.join(jniLibs, 'libmain.so')
  );
  for (const name of Object.keys(nativeLibs).sort())
    fs.copyFileSync(nativeLibs[name], path.join(jniLibs, name));
  const facts: RuntimeFacts = {
    schemaVersion: RUNTIME_SCHEMA_VERSION,
    loader: { tag: loader.tag, sha256: loader.sha256 },
    updaterSha256: sha256(fs.readFileSync(updaterDll)),
    // The digest of the zip itself, so another xz version keeps the App's unpacked tree.
    runtimeZipSha256: sha256(runtimeZip),
    nonManagedPayloadDigest
  };
  fs.writeFileSync(
    path.join(assets, RUNTIME_FACTS),
    `${JSON.stringify(facts, null, 2)}\n`
  );
  return facts;
}

// Every package's files in one archive. Naming an entry <path>/<sha256> stores a file the packages
// share once and puts the versions of a file next to each other, where xz can match them.
function packCarriedArchive(zips: readonly CarriedZip[]) {
  const files = new Map<string, Buffer>();
  const packages: Record<string, string[]> = {};
  for (const zip of zips) {
    const bytes = fs.readFileSync(zip.file);
    if (sha256(bytes) !== zip.sha256)
      throw new Error(`${zip.file} is not the package ${zip.sha256}`);
    packages[zip.sha256] = readZipEntries(bytes).map(({ name, data }) => {
      const entry = `${name}/${sha256(data)}`;
      files.set(entry, data);
      return entry;
    });
  }
  const zip = buildZipBuffer(
    [...files].map(([name, data]) => zipEntry(name, data)),
    { store: true }
  );
  // 16 MiB reaches across the largest interop assembly (about 10 MB) to its other version.
  return { packages, archive: compressZip(zip, { dictionaryMiB: 16 }) };
}

export function stageCarriedRelease({
  outDir,
  release,
  interop,
  managed
}: StageCarriedReleaseOptions): void {
  const dir = path.join(outDir, 'assets', CARRIED_RELEASE_DIR);
  fs.mkdirSync(dir, { recursive: true });
  const index: CarriedPackages = {
    schemaVersion: CARRIED_PACKAGES_SCHEMA_VERSION,
    archives: {}
  };
  for (const [name, zips] of [
    [CARRIED_INTEROP_ARCHIVE, interop],
    [CARRIED_MANAGED_ARCHIVE, managed]
  ] as const) {
    const { packages, archive } = packCarriedArchive(zips);
    fs.writeFileSync(path.join(dir, name), archive);
    index.archives[name] = packages;
  }
  fs.writeFileSync(
    path.join(dir, CARRIED_PACKAGES_FILE),
    `${JSON.stringify(index, null, 2)}\n`
  );
  fs.writeFileSync(
    path.join(dir, CARRIED_RELEASE_FILE),
    `${JSON.stringify(release, null, 2)}\n`
  );
}

function buildUpdater({ modRoot, loaderPath }: BuildUpdaterOptions): string {
  const project = 'src/BazaarPlusPlus.Updater/BazaarPlusPlus.Updater.csproj';
  execFileSync(
    'dotnet',
    [
      'build',
      project,
      '-c',
      'Release',
      '-f',
      'net10.0',
      '--nologo',
      `-p:LemonLoaderPath=${loaderPath}${path.sep}`
    ],
    { cwd: modRoot, stdio: ['ignore', process.stderr, 'inherit'] }
  );
  return path.join(
    modRoot,
    'src/BazaarPlusPlus.Updater/bin/Release/net10.0/BazaarPlusPlus.Updater.dll'
  );
}

export interface DevSignInteropOptions {
  zip: string;
  il2cpp: string;
  metadata: string;
  purpose: string;
  keyFile: string;
}

export function devSignInterop({
  zip,
  il2cpp,
  metadata,
  purpose,
  keyFile
}: DevSignInteropOptions): string {
  const statement = interopStatement({
    zipSha256: sha256(fs.readFileSync(zip)),
    il2cppSha256: il2cpp,
    metadataSha256: metadata,
    purpose
  });
  return signInteropStatement({ statement, keyFile });
}

async function main(argv: string[]): Promise<void> {
  const [command, ...rest] = argv;
  if (command === 'dev-sign-interop') {
    const { values } = parseArgs({
      args: rest,
      strict: true,
      options: {
        zip: { type: 'string' },
        il2cpp: { type: 'string' },
        metadata: { type: 'string' },
        purpose: { type: 'string' },
        key: { type: 'string' }
      }
    });
    if (!values.zip || !values.il2cpp || !values.metadata || !values.purpose) {
      throw new Error(
        'Usage: bun release/android/android-app.ts dev-sign-interop --zip <zip> --il2cpp <sha256> --metadata <sha256> --purpose <purpose> [--key <pem>]'
      );
    }
    const signature = devSignInterop({
      zip: path.resolve(values.zip),
      il2cpp: values.il2cpp,
      metadata: values.metadata,
      purpose: values.purpose,
      keyFile: path.resolve(values.key ?? 'build/dev-signing/key.pem')
    });
    console.log(signature);
    return;
  }
  const { values } = parseArgs({
    args: rest,
    options: {
      out: { type: 'string' },
      source: { type: 'string' },
      'root-dll': { type: 'string', multiple: true },
      'payload-dir': { type: 'string' },
      'no-prune': { type: 'boolean' }
    }
  });
  // The App carries one runtime for both sources (ADR 0012), so stage-runtime
  // reads the publisher entry.
  const source = ANDROID_SOURCES.find(
    (name) => name === (values.source ?? 'publisher')
  );
  if (
    (command !== 'stage-runtime' && command !== 'interop-package') ||
    source === undefined
  )
    throw new Error(
      'Usage: bun release/android/android-app.ts stage-runtime|interop-package|dev-sign-interop [--source publisher|play] [--out <path>] [--root-dll <file> ...] [--payload-dir <dir>] [--no-prune]'
    );
  const workspaceRoot = WORKSPACE_ROOT;
  const entry = lockedInteropEntry(workspaceRoot, source);
  const { interopPath, loaderPath } = await fetchInteropSnapshot({
    workspaceRoot,
    source,
    storeFactory: gameLibsStoreFromEnvironment,
    log: (line: string) => console.error(line)
  });
  const modRoot = path.join(workspaceRoot, 'bazaarplusplus-mod');
  const appRoot = path.join(workspaceRoot, 'bazaarplusplus-android');
  if (command === 'stage-runtime') {
    const { resolveNativeLib } = await import('./android-release.ts');
    const outDir = path.resolve(
      values.out ?? path.join(appRoot, 'build/runtime')
    );
    const nativeDir = path.join(path.dirname(outDir), 'native-libs');
    const nativeLibs: Record<string, string> = {};
    for (const [name, pin] of Object.entries(entry.nativeLibs ?? {}))
      nativeLibs[name] = await resolveNativeLib({ name, pin, into: nativeDir });
    const facts = stageAndroidAppRuntime({
      loaderPath,
      loader: entry.loader,
      updaterDll: buildUpdater({ modRoot, loaderPath }),
      nativeLibs,
      outDir
    });
    fs.rmSync(nativeDir, { recursive: true, force: true });
    console.log(`Staged the Android App Runtime in ${outDir}`);
    console.log(JSON.stringify(facts, null, 2));
  } else {
    const out = path.resolve(
      values.out ?? path.join(appRoot, `build/interop-${source}.zip`)
    );
    const roots = [...(values['root-dll'] ?? [])];
    if (values['payload-dir'])
      roots.push(...payloadInteropRoots(values['payload-dir']));
    const mod = path.join(
      modRoot,
      'src/BazaarPlusPlus.Android/bin/Release/net10.0/BazaarPlusPlus.Android.dll'
    );
    if (!roots.length && fs.existsSync(mod)) roots.push(mod);
    const prune = !values['no-prune'] && roots.length > 0;
    const { zip, packed, total } = interopPackage(
      interopPath,
      prune ? [...roots, ...loaderInteropRoots(loaderPath)] : undefined
    );
    fs.mkdirSync(path.dirname(out), { recursive: true });
    fs.writeFileSync(out, zip);
    console.log(
      `${out} ${packed}/${total} DLLs ${zip.length} bytes sha256 ${sha256(zip)}`
    );
  }
}

if (
  process.argv[1] &&
  path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)
)
  main(process.argv.slice(2)).catch((error: Error) => {
    console.error(error.message);
    process.exit(1);
  });
