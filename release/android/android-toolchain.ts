import fs from 'node:fs';
import path from 'node:path';
import { sha256File } from './android-apk.ts';
import {
  androidInputFile,
  loaderDirectory,
  snapshotModRoot,
  tarballEntries,
  unpackLoader
} from '../snapshots/interop-snapshot.ts';
import type { ObjectStore } from '../storage/r2-store.ts';
import { isSha256, jsonBytes } from '../snapshots/snapshot-files.ts';
import {
  ANDROID_INPUTS,
  ANDROID_SOURCES,
  androidInputKey,
  gameLibsLockPath,
  interopKey,
  interopSnapshotName,
  managedEntries,
  readGameLibsLock,
  validateGameLibsLock
} from '../snapshots/snapshot-lock.ts';

const token = /^[A-Za-z0-9][A-Za-z0-9._-]*$/;
interface Asset {
  file: string;
  size: number;
  sha256: string;
}

function asset(value: unknown, kind: string): Asset {
  const item = value as Partial<Asset> | null;
  if (
    typeof item?.file !== 'string' ||
    !token.test(item.file) ||
    item.file.includes('..')
  )
    throw new Error(`Invalid ${kind} filename`);
  if (typeof item.sha256 !== 'string' || !isSha256(item.sha256))
    throw new Error(`Invalid ${kind} sha256`);
  if (
    typeof item.size !== 'number' ||
    !Number.isSafeInteger(item.size) ||
    item.size <= 0
  )
    throw new Error(`Invalid ${kind} size`);
  return { file: item.file, sha256: item.sha256, size: item.size };
}

function parseManifest(value: unknown, tag: string) {
  const manifest = value as {
    schemaVersion?: unknown;
    tag?: unknown;
    loader?: { managedRuntimeVersion?: unknown };
    patcher?: unknown;
  } | null;
  if (manifest?.schemaVersion !== 1)
    throw new Error('Unsupported toolchain schemaVersion');
  if (manifest.tag !== tag) throw new Error('Toolchain manifest tag mismatch');
  const loader = asset(manifest.loader, 'loader');
  const patcher = asset(manifest.patcher, 'patcher');
  const version = manifest.loader?.managedRuntimeVersion;
  if (typeof version !== 'string' || !token.test(version))
    throw new Error('Invalid managedRuntimeVersion');
  return { loader, patcher, version };
}

interface BumpOptions {
  workspaceRoot: string;
  tag: string;
  repo?: string;
  baseUrl?: string;
  fetchImpl?: (url: string) => Promise<Response>;
  store: () => Pick<ObjectStore, 'head' | 'putFile'>;
}

export async function bumpAndroidToolchain({
  workspaceRoot,
  tag,
  repo = 'BazaarPlusPlus/bpp-android-toolchain',
  baseUrl = `https://github.com/${repo}/releases/download`,
  fetchImpl = fetch,
  store
}: BumpOptions) {
  if (!token.test(tag)) throw new Error('Invalid release tag');
  if (
    repo.split('/').length !== 2 ||
    !repo.split('/').every((part) => token.test(part))
  )
    throw new Error('Expected --repo owner/name');
  const lock = readGameLibsLock(workspaceRoot);
  const entries = ANDROID_SOURCES.map(
    (source) => lock.entries[interopKey(source)]
  ).filter((entry) => entry !== null);
  if (!entries.length) throw new Error('No Android entries in snapshot lock');
  async function download(name: string) {
    const response = await fetchImpl(`${baseUrl}/${tag}/${name}`);
    if (!response.ok)
      throw new Error(`Download ${name} failed with HTTP ${response.status}`);
    return response;
  }
  const manifest = parseManifest(
    await (await download('toolchain-manifest.json')).json(),
    tag
  );
  const loader = {
    tag,
    sha256: manifest.loader.sha256,
    managedRuntimeVersion: manifest.version
  };
  for (const entry of entries) {
    entry.loader = loader;
    entry.patcher = { tag, sha256: manifest.patcher.sha256 };
  }
  validateGameLibsLock(lock);
  const modRoot = snapshotModRoot(workspaceRoot);
  const cache = path.join(modRoot, 'game-libs');
  fs.mkdirSync(cache, { recursive: true });
  const staging = fs.mkdtempSync(path.join(cache, '.fetch-toolchain-'));
  const lockFile = gameLibsLockPath(workspaceRoot);
  const pending = `${lockFile}.${process.pid}.tmp`;
  try {
    const inputs = [];
    for (const kind of ['loader', 'patcher'] as const) {
      const { file, size, sha256 } = manifest[kind];
      const target = androidInputFile(modRoot, kind, sha256);
      let local = target;
      if (
        fs.statSync(target, { throwIfNoEntry: false })?.size !== size ||
        (await sha256File(target)) !== sha256
      ) {
        local = path.join(staging, kind);
        fs.writeFileSync(
          local,
          new Uint8Array(await (await download(file)).arrayBuffer())
        );
        if (fs.statSync(local).size !== size)
          throw new Error(`${kind} size mismatch`);
        if ((await sha256File(local)) !== sha256)
          throw new Error(`${kind} sha256 mismatch`);
      }
      inputs.push({
        local,
        target,
        key: androidInputKey(kind, sha256),
        sha256
      });
    }
    const unpacked = path.join(staging, 'unpacked');
    unpackLoader(inputs[0].local, unpacked, loader);
    const release = JSON.parse(
      fs.readFileSync(path.join(unpacked, 'lemonloader-release.json'), 'utf8')
    );
    if (release.managedRuntimeVersion !== manifest.version)
      throw new Error('Loader managedRuntimeVersion mismatch');
    const names = tarballEntries(inputs[1].local).map((name) =>
      name.replace(/^\.\//, '')
    );
    for (const name of [
      'LemonLoader.Patcher.CLI',
      'Tools/Il2CppInterop/Il2CppInterop.CLI.dll'
    ])
      if (!names.includes(name)) throw new Error(`Patcher missing ${name}`);
    const r2 = store();
    for (const { key, local, sha256 } of inputs)
      if (!(await r2.head(key))) await r2.putFile(key, local, { sha256 });
    fs.mkdirSync(path.join(cache, 'inputs'), { recursive: true });
    for (const { local, target } of inputs)
      if (local !== target) fs.renameSync(local, target);
    const directory = loaderDirectory(modRoot, tag);
    fs.rmSync(directory, { recursive: true, force: true });
    fs.renameSync(unpacked, directory);
    fs.writeFileSync(pending, jsonBytes(lock));
    fs.renameSync(pending, lockFile);
  } finally {
    fs.rmSync(pending, { force: true });
    fs.rmSync(staging, { recursive: true, force: true });
  }
}

function bytes(file: string): number {
  const stat = fs.lstatSync(file);
  return stat.isDirectory()
    ? fs
        .readdirSync(file)
        .reduce((sum, name) => sum + bytes(path.join(file, name)), 0)
    : stat.size;
}

export function cleanGameLibsCache({
  workspaceRoot,
  apply = false,
  log = console.log
}: {
  workspaceRoot: string;
  apply?: boolean;
  log?: (message: string) => void;
}) {
  const lock = readGameLibsLock(workspaceRoot);
  const root = path.join(snapshotModRoot(workspaceRoot), 'game-libs');
  const keep = new Set(['inputs']);
  const inputs = new Set<string>();
  for (const { key, entry } of managedEntries(lock))
    keep.add(`${key}-${entry.gameVersion}`);
  for (const source of ANDROID_SOURCES) {
    const entry = lock.entries[interopKey(source)];
    if (!entry) continue;
    keep.add(interopSnapshotName(source, entry.versionCode));
    keep.add(`loader-${entry.loader.tag}`);
    for (const [kind, input] of Object.entries(ANDROID_INPUTS))
      for (const sha of input.sha256s(entry))
        inputs.add(`${kind}-${sha}${input.extension}`);
  }
  let count = 0,
    total = 0;
  for (const [dir, active] of [
    [root, keep],
    [path.join(root, 'inputs'), inputs]
  ] as const) {
    if (!fs.lstatSync(dir, { throwIfNoEntry: false })?.isDirectory()) continue;
    for (const name of fs.readdirSync(dir)) {
      if (active.has(name)) continue;
      const file = path.join(dir, name);
      const size = bytes(file);
      log(`${path.relative(workspaceRoot, file)} (${size} bytes)`);
      if (apply) fs.rmSync(file, { recursive: true, force: true });
      count++;
      total += size;
    }
  }
  log(
    `${count} paths, ${total} bytes ${apply ? 'freed' : 'reclaimable. Rerun with --apply to delete.'}`
  );
  return { count, total };
}
