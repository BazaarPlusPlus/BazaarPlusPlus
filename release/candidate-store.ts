import crypto from 'node:crypto';
import { isDeepStrictEqual } from 'node:util';
import { compareProductVersions } from './product.ts';
import { putImmutable, putReplaceable } from './r2-store.ts';
import {
  buildCandidatePointer,
  buildPlatformManifest,
  candidateBuildId,
  candidateCurrentKey,
  candidateFragmentKey,
  candidatePromotedKey,
  fragmentArtifacts,
  fragmentKey,
  modManifestPath,
  platformManifestPath,
  validateCandidateFragment,
  validateCandidatePointer,
  validatePlatformFragment,
  validatePlatformManifest
} from './manifest.ts';
import {
  MAX_CHUNK_INDEX_BYTES,
  parseChunkIndex,
  verifyManagedChunksStored
} from './managed-payload-chunks.ts';
import type { ManagedPayloadChunkIndex } from './managed-payload-chunks.ts';
import type {
  AndroidPlatformFragment,
  CandidateBuildId,
  CandidatePointer,
  MirrorRecord,
  PlatformFragment,
  PlatformManifest,
  ReleaseArtifact
} from './manifest.ts';
import type { ProductVersion } from './product.ts';
import type { ObjectStore, StoredObject } from './r2-store.ts';
import { releasePlatformByKey } from './release-platforms.ts';
import type { ReleasePlatformKey } from './release-platforms.ts';

interface WritePlatformManifestOptions {
  version: ProductVersion;
  fragment: PlatformFragment;
  mirror: MirrorRecord | null;
  now: Date;
}

export const jsonBytes = (value: unknown): Buffer =>
  Buffer.from(`${JSON.stringify(value, null, 2)}\n`);
function readJsonObject(
  object: StoredObject | null,
  description: string
): unknown {
  if (!object)
    throw new Error(`Missing ${description}; run upload for it first`);
  try {
    return JSON.parse(object.bytes.toString('utf8'));
  } catch {
    throw new Error(`Invalid JSON in ${description}`);
  }
}

export function readOptionalJson(
  object: StoredObject | null,
  description: string
): unknown {
  return object ? readJsonObject(object, description) : null;
}

export async function readFragment<
  F extends PlatformFragment = PlatformFragment
>(store: ObjectStore, version: ProductVersion, platform: string): Promise<F> {
  return validatePlatformFragment(
    readJsonObject(
      await store.get(fragmentKey(version, platform)),
      `${platform} platform fragment`
    ) as F,
    version,
    platform
  );
}

export async function readCandidateFragment<
  F extends PlatformFragment = PlatformFragment
>(
  store: ObjectStore,
  version: ProductVersion,
  buildId: CandidateBuildId,
  platform: string
): Promise<F> {
  return validateCandidateFragment(
    readJsonObject(
      await store.get(candidateFragmentKey(version, buildId, platform)),
      `${platform} candidate fragment (build ${buildId})`
    ) as F,
    version,
    buildId,
    platform
  );
}

export async function readCandidatePointer(
  store: ObjectStore,
  key: string,
  version: ProductVersion,
  platform: string
): Promise<CandidatePointer | null> {
  const object = await store.get(key);
  return object
    ? validateCandidatePointer(
        readJsonObject(object, key) as CandidatePointer,
        version,
        platform
      )
    : null;
}

export async function readPlatformManifest<
  M extends PlatformManifest = PlatformManifest
>(store: ObjectStore, platform: string): Promise<M | null> {
  const object = await store.get(platformManifestPath(platform));
  return object
    ? validatePlatformManifest(
        readJsonObject(object, `${platform} platform manifest`) as M,
        platform
      )
    : null;
}

export async function assertVersionNotPromoted(
  store: ObjectStore,
  version: ProductVersion,
  platform: ReleasePlatformKey,
  incomingCommit: string
): Promise<void> {
  const existing = await readPlatformManifest(store, platform);
  if (existing) {
    const order = compareProductVersions(version, existing.version);
    if (order < 0)
      throw new Error(
        `${platform} has already published ${existing.version}; cannot upload older version ${version}`
      );
    if (order === 0 && existing.gitCommit !== incomingCommit)
      throw new Error(
        `${platform} has already published ${version} from commit ${existing.gitCommit}; publish a new product version`
      );
  }
  const committed = await readCandidatePointer(
    store,
    candidatePromotedKey(version, platform),
    version,
    platform
  );
  if (committed && committed.gitCommit !== incomingCommit)
    throw new Error(
      `${platform} ${version} promotion is already committed to build ${committed.buildId} (${committed.gitCommit}); publish a new product version`
    );
}

function fragmentChunkIndexes(fragment: PlatformFragment): ReleaseArtifact[] {
  const candidates: (ReleaseArtifact | undefined)[] =
    releasePlatformByKey(fragment.platform).kind === 'android'
      ? Object.values((fragment as AndroidPlatformFragment).adaptations).map(
          ({ managedPayload }) => managedPayload.chunkIndex
        )
      : [fragment.managedPayload.chunkIndex];
  const present = candidates.filter(
    (item): item is ReleaseArtifact => item !== undefined
  );
  return present.filter(
    (item, index) => present.findIndex(({ url }) => url === item.url) === index
  );
}

export async function assertArtifactsStored(
  store: ObjectStore,
  fragment: PlatformFragment,
  baseUrl: string
): Promise<void> {
  for (const record of fragmentArtifacts(fragment)) {
    const key = objectKey(record.url, baseUrl);
    const stored = await store.head(key);
    if (
      !stored ||
      stored.size !== record.size ||
      stored.sha256 !== record.sha256
    )
      throw new Error(`Release artifact is missing or differs: ${key}`);
  }
  const chunkIndexArtifacts = fragmentChunkIndexes(fragment);
  if (chunkIndexArtifacts.length === 0) return;
  const parsed: ManagedPayloadChunkIndex[] = [];
  for (const record of chunkIndexArtifacts) {
    if (record.size > MAX_CHUNK_INDEX_BYTES)
      throw new Error(
        `Managed Payload chunk index exceeds limit (${record.size} bytes)`
      );
    const key = objectKey(record.url, baseUrl);
    const stored = await store.get(key, { maxBytes: record.size });
    if (
      !stored ||
      stored.bytes.length !== record.size ||
      crypto.createHash('sha256').update(stored.bytes).digest('hex') !==
        record.sha256
    )
      throw new Error(
        `Managed Payload chunk index is missing or differs: ${key}`
      );
    parsed.push(parseChunkIndex(stored.bytes.toString('utf8')));
  }
  await verifyManagedChunksStored(store, parsed);
}

// Read back after a failed PUT to distinguish a lost response from a failed write.
export async function compareAndSwapJson<T>(
  store: ObjectStore,
  key: string,
  build: (existing: T | null) => T | null,
  maxAttempts = 4
): Promise<T> {
  for (let attempt = 0; attempt < maxAttempts; attempt++) {
    const current = await store.get(key);
    const existing = readOptionalJson(current, key) as T | null;
    const next = build(existing);
    if (next === null) {
      if (existing === null)
        throw new Error(`Writing ${key} kept an object that does not exist`);
      return existing;
    }
    const bytes = jsonBytes(next);
    try {
      if (
        await store.put(key, bytes, {
          ifMatch: current?.etag,
          ifNoneMatch: !current,
          contentType: 'application/json'
        })
      )
        return next;
    } catch (error) {
      const observed = await store.get(key);
      if (observed?.bytes.equals(bytes)) return next;
      throw error;
    }
  }
  throw new Error(
    `Writing ${key} conflicted repeatedly; retry after the other publisher finishes`
  );
}

export function objectKey(url: string, baseUrl: string): string {
  const base = `${baseUrl.replace(/\/$/, '')}/`;
  if (!url.startsWith(base))
    throw new Error('Release artifact has an unexpected origin');
  return decodeURIComponent(url.slice(base.length));
}

export async function writePlatformManifest(
  store: ObjectStore,
  { version, fragment, mirror, now }: WritePlatformManifestOptions
): Promise<PlatformManifest> {
  return compareAndSwapJson<PlatformManifest>(
    store,
    platformManifestPath(fragment.platform),
    (existing) => {
      const manifest = buildPlatformManifest({
        version,
        fragment,
        mirror,
        existing,
        now
      });
      return existing?.version === version ? null : manifest;
    }
  );
}

// Copy the stored manifest so a partial promotion retry preserves the original date and mirror.
function modManifestUpdate(
  platform: string,
  manifest: PlatformManifest,
  existing: PlatformManifest | null
): PlatformManifest | null {
  validatePlatformManifest(manifest, platform);
  if (existing) {
    validatePlatformManifest(existing, platform);
    if (compareProductVersions(manifest.version, existing.version) < 0)
      throw new Error(
        `Refusing ${platform} mod release rollback from ${existing.version} to ${manifest.version}`
      );
    if (existing.version === manifest.version) {
      if (!isDeepStrictEqual(existing, manifest))
        throw new Error(
          `Published ${manifest.version} ${platform} mod manifest differs; publish a new product version`
        );
      return null;
    }
  }
  return manifest;
}

export async function preflightModManifest(
  store: ObjectStore,
  platform: string,
  manifest: PlatformManifest
): Promise<void> {
  const key = modManifestPath(platform);
  modManifestUpdate(
    platform,
    manifest,
    readOptionalJson(await store.get(key), key) as PlatformManifest | null
  );
}

export async function writeModManifest(
  store: ObjectStore,
  platform: string,
  manifest: PlatformManifest
): Promise<PlatformManifest> {
  return compareAndSwapJson<PlatformManifest>(
    store,
    modManifestPath(platform),
    (existing) => modManifestUpdate(platform, manifest, existing)
  );
}

export async function writeCandidate(
  store: ObjectStore,
  fragment: PlatformFragment
): Promise<void> {
  const { version, gitCommit, platform } = fragment;
  const buildId = candidateBuildId(gitCommit);
  await putImmutable(
    store,
    candidateFragmentKey(version, buildId, platform),
    jsonBytes(fragment),
    'application/json'
  );
  await assertVersionNotPromoted(store, version, platform, gitCommit);
  await putReplaceable(
    store,
    candidateCurrentKey(version, platform),
    jsonBytes(
      buildCandidatePointer({
        version,
        platform,
        gitCommit
      })
    ),
    'application/json'
  );
}
