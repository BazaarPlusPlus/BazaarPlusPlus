import fs from 'node:fs';
import path from 'node:path';
import { parseArgs } from 'node:util';
import { GAME_LIBS_BUCKET } from './game-assembly-snapshot.ts';
import { androidInputKey, interopBlobKey } from './interop-snapshot.ts';
import { managedChunkKey } from './managed-payload-chunks.ts';
import {
  GAME_LIBS_LOCK_PATH,
  interopManifestKey,
  snapshotBlobKey,
  snapshotManifestKey,
  readGameLibsLock,
  validateGameLibsLock
} from './snapshot-lock.ts';
import type {
  GameLibsLock,
  InteropLockEntry,
  ManagedLockEntry
} from './snapshot-lock.ts';
import {
  credentialsFromApiToken,
  RELEASE_BUCKET,
  RELEASE_PREFIX,
  createR2BucketAdmin
} from './r2-store.ts';
import type { R2BucketAdmin, R2ObjectSummary } from './r2-store.ts';
import { WORKSPACE_ROOT } from './product.ts';

export type GcBucket = 'game-libs' | 'public';

export interface GcCandidate {
  key: string;
  bytes: number;
  reason: string;
  lastModified: string | null;
}

export interface GcManifest {
  bucket: GcBucket;
  dryRun: boolean;
  candidates: GcCandidate[];
  kept: { key: string; bytes: number; reason: string }[];
  candidateBytes: number;
  keptBytes: number;
}

interface GcOptions {
  store: R2BucketAdmin;
  now?: Date;
  minAgeDays?: number;
  keepPrevious?: number;
  keepReleases?: number;
  lock?: GameLibsLock;
}

const SHA256 = /^[a-f0-9]{64}$/;
const CARD_ART_HASHED =
  /^(?:text|encounters|fx)-[A-Za-z0-9_-]+\.[A-Za-z0-9]+$|^(?:tex-)?[a-f0-9]{20}\.webp$/;

async function listAll(
  store: R2BucketAdmin,
  prefix: string
): Promise<R2ObjectSummary[]> {
  const objects: R2ObjectSummary[] = [];
  let continuationToken: string | undefined;
  do {
    const page = await store.list({ prefix, continuationToken });
    objects.push(...page.objects);
    continuationToken = page.isTruncated
      ? (page.nextContinuationToken ?? undefined)
      : undefined;
    if (page.isTruncated && continuationToken === undefined)
      throw new Error(
        'R2 ListObjectsV2 page is truncated without a continuation token'
      );
  } while (continuationToken !== undefined);
  return objects;
}

function manifestReferences(
  value: unknown,
  keys: readonly string[]
): Set<string> {
  const hashes = new Set<string>();
  const visit = (item: unknown): void => {
    if (typeof item === 'string') {
      const match = item.match(SHA256);
      if (match) hashes.add(match[0]);
    } else if (Array.isArray(item)) {
      for (const child of item) visit(child);
    } else if (item && typeof item === 'object') {
      for (const child of Object.values(item)) visit(child);
    }
  };
  visit(value);
  return new Set(
    keys.filter((key) => [...hashes].some((hash) => key.includes(hash)))
  );
}

function currentGameLibManifestKeys(lock: GameLibsLock): Set<string> {
  const keys = new Set<string>();
  for (const [name, entry] of Object.entries(lock.entries)) {
    if (entry === null) continue;
    if (name.startsWith('android-')) {
      keys.add(
        interopManifestKey(
          name.slice('android-'.length) as 'publisher' | 'play',
          (entry as InteropLockEntry).versionCode
        )
      );
    } else {
      const [platform, channel] = name.split('-');
      keys.add(
        snapshotManifestKey(
          platform,
          channel,
          (entry as ManagedLockEntry).gameVersion
        )
      );
    }
  }
  return keys;
}

function sortNewest(left: R2ObjectSummary, right: R2ObjectSummary): number {
  const leftTime = left.lastModified?.getTime() ?? 0;
  const rightTime = right.lastModified?.getTime() ?? 0;
  return (
    rightTime - leftTime ||
    (right.key < left.key ? -1 : right.key > left.key ? 1 : 0)
  );
}

async function planGameLibs(options: GcOptions): Promise<GcManifest> {
  const objects = await listAll(options.store, 'game-libs/');
  const lock = options.lock ?? readGameLibsLock(WORKSPACE_ROOT);
  const current = currentGameLibManifestKeys(lock);
  const manifests = objects.filter(
    ({ key }) =>
      current.has(key) ||
      /^game-libs\/(?:macos|windows|android)-(?:online|staging|ptr|publisher|play)-.+\.json$/.test(
        key
      )
  );
  const keepPrevious = options.keepPrevious ?? 1;
  const keptManifestKeys = new Set(current);
  const byFamily = new Map<string, R2ObjectSummary[]>();
  for (const object of manifests) {
    if (current.has(object.key)) continue;
    const family =
      /^game-libs\/((?:macos|windows)-(?:online|staging|ptr)|android-(?:publisher|play))-/.exec(
        object.key
      )?.[1];
    if (family) byFamily.set(family, [...(byFamily.get(family) ?? []), object]);
  }
  for (const group of byFamily.values())
    for (const object of group.sort(sortNewest).slice(0, keepPrevious))
      keptManifestKeys.add(object.key);

  const manifestBodies: { key: string; bytes: Buffer }[] = [];
  for (const key of keptManifestKeys) {
    const object = await options.store.get(key, { maxBytes: 1024 * 1024 });
    if (!object) throw new Error(`R2 GC cannot read game-libs manifest ${key}`);
    manifestBodies.push({ key, bytes: object.bytes });
  }
  const keep = new Set<string>(keptManifestKeys);
  const allKeys = objects.map(({ key }) => key);
  for (const manifest of manifestBodies) {
    for (const key of manifestReferences(
      JSON.parse(manifest.bytes.toString('utf8')),
      allKeys
    ))
      keep.add(key);
  }
  for (const [name, entry] of Object.entries(lock.entries)) {
    if (entry === null) continue;
    if (name.startsWith('android-')) {
      const android = entry as InteropLockEntry;
      keep.add(androidInputKey('apk', android.apkSha256));
      for (const sha of android.splitApkSha256s)
        keep.add(androidInputKey('apk', sha));
      keep.add(interopBlobKey(android.interopSha256));
      keep.add(androidInputKey('loader', android.loader.sha256));
      keep.add(androidInputKey('patcher', android.patcher.sha256));
      keep.add(androidInputKey('cpp2il', android.cpp2ilSha256));
    } else keep.add(snapshotBlobKey((entry as ManagedLockEntry).sha256));
  }
  return makeManifest(
    'game-libs',
    objects,
    keep,
    'historical or unreferenced game-libs object'
  );
}

function addCardReference(value: unknown, keep: Set<string>): void {
  if (typeof value === 'string') {
    const candidate = value.startsWith('card-art/')
      ? value
      : `card-art/${value}`;
    if (
      candidate.startsWith('card-art/') &&
      CARD_ART_HASHED.test(candidate.slice('card-art/'.length))
    )
      keep.add(candidate);
  } else if (Array.isArray(value))
    for (const item of value) addCardReference(item, keep);
  else if (value && typeof value === 'object')
    for (const item of Object.values(value)) addCardReference(item, keep);
}

function releaseVersionsIn(value: unknown, versions: Set<string>): void {
  if (value && typeof value === 'object') {
    for (const [key, child] of Object.entries(value)) {
      if (key === 'version' && typeof child === 'string') versions.add(child);
      releaseVersionsIn(child, versions);
    }
  } else if (Array.isArray(value)) {
    for (const child of value) releaseVersionsIn(child, versions);
  }
}

function semverParts(version: string): number[] {
  return version.split('-')[0].split('.').map(Number);
}

function compareVersions(left: string, right: string): number {
  const a = semverParts(left),
    b = semverParts(right);
  for (let i = 0; i < 3; i++)
    if (a[i] !== b[i]) return (b[i] ?? 0) - (a[i] ?? 0);
  const leftPrerelease = left.includes('-');
  const rightPrerelease = right.includes('-');
  if (leftPrerelease !== rightPrerelease) return leftPrerelease ? 1 : -1;
  return right.localeCompare(left);
}

function nonNegativeInteger(
  value: string | undefined,
  name: string,
  fallback: number
): number {
  const text = value ?? String(fallback);
  if (!/^(0|[1-9]\d*)$/.test(text))
    throw new Error(`--${name} must be a non-negative integer`);
  const number = Number(text);
  if (!Number.isSafeInteger(number)) throw new Error(`--${name} is too large`);
  return number;
}

async function planPublic(options: GcOptions): Promise<GcManifest> {
  const objects = await listAll(options.store, '');
  const keep = new Set<string>([
    'card-art/index.json',
    'installer/latest.json'
  ]);
  const index = await options.store.get('card-art/index.json', {
    maxBytes: 16 * 1024 * 1024
  });
  if (!index && objects.some(({ key }) => key.startsWith('card-art/')))
    throw new Error(
      'R2 GC cannot read card-art/index.json while card-art objects exist'
    );
  if (index) {
    const parsed = JSON.parse(index.bytes.toString('utf8'));
    addCardReference(parsed, keep);
    // Both fx and socketFx point to fx-*.json. Walk the entire descriptor
    // because socket textures are nested under individual layers.
    const pendingFx = [...keep].filter((key) => key.startsWith('card-art/fx-'));
    for (const key of pendingFx) {
      const fx = await options.store.get(key, { maxBytes: 1024 * 1024 });
      if (!fx)
        throw new Error(
          `R2 GC cannot read referenced card-art material ${key}`
        );
      addCardReference(JSON.parse(fx.bytes.toString('utf8')), keep);
    }
  }
  const latest = await options.store.get('installer/latest.json', {
    maxBytes: 4 * 1024 * 1024
  });
  const releasePointers = objects.filter(
    ({ key }) =>
      key === 'installer/latest.json' || key.startsWith('installer/latest/')
  );
  const activeVersions = new Set<string>();
  for (const pointer of releasePointers) {
    const pointerObject =
      pointer.key === 'installer/latest.json'
        ? latest
        : await options.store.get(pointer.key, { maxBytes: 4 * 1024 * 1024 });
    if (!pointerObject)
      throw new Error(`R2 GC cannot read release pointer ${pointer.key}`);
    const parsed = JSON.parse(pointerObject.bytes.toString('utf8'));
    releaseVersionsIn(parsed, activeVersions);
  }

  const versions = new Set(
    [
      ...new Set(
        objects
          .map(
            ({ key }) =>
              /^installer\/(\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?)\//.exec(key)?.[1]
          )
          .filter((value): value is string => value !== undefined)
      )
    ]
      .sort(compareVersions)
      .slice(0, options.keepReleases ?? 3)
  );
  for (const version of activeVersions) versions.add(version);
  for (const object of objects) {
    const match = /^installer\/([^/]+)\/[^/]+\/.+\.chunks\.txt$/.exec(
      object.key
    );
    if (!match || !versions.has(match[1])) continue;
    keep.add(object.key);
    const chunkIndex = await options.store.get(object.key, {
      maxBytes: 4 * 1024 * 1024
    });
    if (!chunkIndex)
      throw new Error(`R2 GC cannot read chunk manifest ${object.key}`);
    for (const sha of chunkIndex.bytes
      .toString('utf8')
      .matchAll(/^chunk [a-f0-9]{64} \d+ ([a-f0-9]{64}) \d+$/gm))
      keep.add(`${RELEASE_PREFIX}/${managedChunkKey(sha[1])}`);
  }
  const now = (options.now ?? new Date()).getTime();
  const ageMs = (options.minAgeDays ?? 90) * 24 * 60 * 60 * 1000;
  const candidates = objects.filter((object) => {
    if (
      keep.has(object.key) ||
      !object.key.startsWith('installer/managed/chunks/')
    )
      return false;
    return (
      object.lastModified !== null &&
      now - object.lastModified.getTime() >= ageMs
    );
  });
  const cardCandidates = objects.filter((object) => {
    if (keep.has(object.key) || !object.key.startsWith('card-art/'))
      return false;
    return (
      CARD_ART_HASHED.test(object.key.slice('card-art/'.length)) &&
      object.lastModified !== null &&
      now - object.lastModified.getTime() >= ageMs
    );
  });
  return makeManifest(
    'public',
    [...objects],
    new Set([
      ...keep,
      ...objects
        .filter((o) => !candidates.includes(o) && !cardCandidates.includes(o))
        .map(({ key }) => key)
    ]),
    'unreferenced aged public object'
  );
}

function makeManifest(
  bucket: GcBucket,
  objects: readonly R2ObjectSummary[],
  keep: Set<string>,
  reason: string
): GcManifest {
  const candidates = objects
    .filter(({ key }) => !keep.has(key))
    .map((object) => ({
      key: object.key,
      bytes: object.size,
      reason,
      lastModified: object.lastModified?.toISOString() ?? null
    }));
  const kept = objects
    .filter(({ key }) => keep.has(key))
    .map((object) => ({
      key: object.key,
      bytes: object.size,
      reason: 'referenced, current, or protected'
    }));
  return {
    bucket,
    dryRun: true,
    candidates,
    kept,
    candidateBytes: candidates.reduce((sum, item) => sum + item.bytes, 0),
    keptBytes: kept.reduce((sum, item) => sum + item.bytes, 0)
  };
}

export async function planGc(
  bucket: GcBucket,
  options: GcOptions
): Promise<GcManifest> {
  if (bucket === 'game-libs') return planGameLibs(options);
  return planPublic(options);
}

export async function executeGc(
  manifest: GcManifest,
  store: R2BucketAdmin
): Promise<GcManifest> {
  for (const candidate of manifest.candidates)
    await store.delete(candidate.key);
  return { ...manifest, dryRun: false };
}

export interface CliDependencies {
  store?: R2BucketAdmin;
  workspaceRoot?: string;
  now?: Date;
  write?: (line: string) => void;
}

export async function cliMain(
  argv: readonly string[],
  dependencies: CliDependencies = {}
): Promise<number> {
  const { values } = parseArgs({
    args: argv,
    strict: true,
    options: {
      bucket: { type: 'string' },
      apply: { type: 'boolean' },
      'dry-run': { type: 'boolean' },
      'lock-file': { type: 'string' },
      'keep-previous': { type: 'string' },
      'min-age-days': { type: 'string' },
      'keep-releases': { type: 'string' }
    }
  });
  if (values.apply && values['dry-run'])
    throw new Error('--apply and --dry-run cannot be used together');
  const bucket = values.bucket;
  if (bucket !== 'game-libs' && bucket !== 'public')
    throw new Error('--bucket must be game-libs or public');
  const write =
    dependencies.write ?? ((line) => process.stdout.write(`${line}\n`));
  const workspaceRoot = dependencies.workspaceRoot ?? WORKSPACE_ROOT;
  const lockFile = values['lock-file']
    ? path.resolve(workspaceRoot, values['lock-file'])
    : path.join(workspaceRoot, GAME_LIBS_LOCK_PATH);
  const lock =
    bucket === 'game-libs'
      ? validateGameLibsLock(JSON.parse(fs.readFileSync(lockFile, 'utf8')))
      : undefined;
  const store =
    dependencies.store ??
    createR2BucketAdmin({
      ...(() => {
        const env = process.env;
        if (!env.CLOUDFLARE_API_TOKEN || !env.CLOUDFLARE_ACCOUNT_ID)
          throw new Error(
            'R2 GC requires CLOUDFLARE_API_TOKEN and CLOUDFLARE_ACCOUNT_ID'
          );
        return {
          accountId: env.CLOUDFLARE_ACCOUNT_ID,
          credentials: () =>
            credentialsFromApiToken({
              token: env.CLOUDFLARE_API_TOKEN,
              accountId: env.CLOUDFLARE_ACCOUNT_ID
            }),
          bucket: bucket === 'game-libs' ? GAME_LIBS_BUCKET : RELEASE_BUCKET
        };
      })()
    });
  const manifest = await planGc(bucket, {
    store,
    now: dependencies.now,
    lock,
    keepPrevious: nonNegativeInteger(
      values['keep-previous'],
      'keep-previous',
      1
    ),
    minAgeDays: nonNegativeInteger(values['min-age-days'], 'min-age-days', 90),
    keepReleases: nonNegativeInteger(
      values['keep-releases'],
      'keep-releases',
      3
    )
  });
  const result = values.apply ? await executeGc(manifest, store) : manifest;
  write(JSON.stringify(result, null, 2));
  return 0;
}

if (import.meta.main)
  cliMain(process.argv.slice(2)).catch((error) => {
    process.stderr.write(`${(error as Error).message}\n`);
    process.exitCode = 1;
  });
