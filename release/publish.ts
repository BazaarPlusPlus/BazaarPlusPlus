import fs from 'node:fs';
import crypto from 'node:crypto';
import path from 'node:path';
import { isDeepStrictEqual } from 'node:util';
import { compareProductVersions, readProductVersion } from './product.ts';
import {
  copyImmutable,
  putImmutable,
  putImmutableFile,
  putReplaceable
} from './r2-store.ts';
import {
  ANDROID_RELEASE_SIGNER_SHA256,
  RELEASE_MANIFEST_PATH,
  androidManagedPayloadChunkIndexKey,
  androidManagedPayloadKey,
  buildAndroidFragment,
  buildCandidatePointer,
  buildMirrorRecord,
  buildPlatformFragment,
  buildPlatformManifest,
  candidateBuildId,
  candidateCurrentKey,
  candidateFragmentKey,
  candidateKey,
  candidateMirrorRecordKey,
  candidatePrefix,
  candidatePromotedKey,
  finalKeyFromCandidate,
  finalizeCandidateFragment,
  fragmentArtifacts,
  fragmentKey,
  managedPayloadChunkIndexKey,
  managedPayloadKey,
  matchesBuildSpec,
  mergeReleaseManifest,
  mirrorArtifact,
  mirrorFileName,
  mirrorRecordKey,
  modManifestPath,
  parseBuildId,
  platformManifestPath,
  releaseManifestPlatformCommit,
  validateCandidateFragment,
  validateCandidatePointer,
  validateMirrorRecord,
  validatePlatformFragment,
  validatePlatformManifest
} from './manifest.ts';
import {
  MAX_CHUNK_INDEX_BYTES,
  parseChunkIndex,
  uploadManagedChunks,
  verifyAndExtractChunksForUpload,
  verifyManagedChunksStored
} from './managed-payload-chunks.ts';
import type {
  ManagedPayloadChunkIndex,
  ManagedPayloadChunkRecord
} from './managed-payload-chunks.ts';
import type {
  AndroidPlatformFragment,
  AndroidPlatformManifest,
  BuildIdSpec,
  CandidateBuildId,
  CandidatePointer,
  DesktopPlatformFragment,
  DesktopPlatformManifest,
  MirrorRecord,
  PlatformFragment,
  PlatformManifest,
  ReleaseArtifact,
  ReleaseManifest
} from './manifest.ts';
import {
  assertMainlandMirrors,
  checkMainlandMirror,
  mainlandMirrorUrl,
  pushMainlandMirror
} from './mirror.ts';
import type { RunRsync } from './mirror.ts';
import type { ProductVersion } from './product.ts';
import type { FetchImpl, ObjectStore, StoredObject } from './r2-store.ts';
import {
  LOCKSTEP_PLATFORM_KEYS,
  releasePlatform,
  releasePlatformByKey
} from './release-platforms.ts';
import type {
  ReleasePlatformKey,
  TauriBuildPlatform
} from './release-platforms.ts';
import {
  artifactManifestPath,
  gitStateForRoot,
  validateArtifactManifest
} from './artifact-manifest.ts';
import type { GitState } from './artifact-manifest.ts';
import { readAndroidArtifacts } from './android-release.ts';
import { ANDROID_SOURCES } from './snapshot-lock.ts';

export interface UploadPlatformOptions {
  workspaceRoot: string;
  platform: TauriBuildPlatform;
  baseUrl: string;
  store: ObjectStore;
}

export interface UploadAndroidPlatformOptions {
  workspaceRoot: string;
  baseUrl: string;
  store: ObjectStore;
  gitState?: (rootDir: string) => GitState;
  releaseSignerSha256?: string;
  log?: (line: string) => void;
}

export interface RecordMainlandMirrorOptions {
  version: ProductVersion;
  platform: string;
  build?: string;
  store: ObjectStore;
  sshKey: string;
  fetchImpl?: FetchImpl;
  runRsync?: RunRsync;
  allowUnverified?: boolean;
  log?: (line: string) => void;
}

export interface PromotePlatformOptions {
  version: ProductVersion;
  platform: string;
  build?: string;
  baseUrl: string;
  store: ObjectStore;
  withoutMainlandMirror?: boolean;
  log?: (line: string) => void;
  releaseSignerSha256?: string;
  now?: Date;
}

export interface PromotePlatformResult {
  platform: PlatformManifest;
  latest: ReleaseManifest | null;
  advanced: boolean;
}

export interface PromoteReleaseOptions {
  version: ProductVersion;
  build?: string;
  baseUrl: string;
  store: ObjectStore;
  withoutMainlandMirror?: boolean;
  log?: (line: string) => void;
  now?: Date;
}

interface WritePlatformManifestOptions {
  version: ProductVersion;
  fragment: PlatformFragment;
  mirror: MirrorRecord | null;
  now: Date;
}

const jsonBytes = (value: unknown): Buffer =>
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

function readOptionalJson(
  object: StoredObject | null,
  description: string
): unknown {
  return object ? readJsonObject(object, description) : null;
}

async function readFragment<F extends PlatformFragment = PlatformFragment>(
  store: ObjectStore,
  version: ProductVersion,
  platform: string
): Promise<F> {
  return validatePlatformFragment(
    readJsonObject(
      await store.get(fragmentKey(version, platform)),
      `${platform} platform fragment`
    ) as F,
    version,
    platform
  );
}

async function readCandidateFragment<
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

async function readCandidatePointer(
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

async function readPlatformManifest<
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

async function readLatest(store: ObjectStore): Promise<ReleaseManifest | null> {
  return readOptionalJson(
    await store.get(RELEASE_MANIFEST_PATH),
    RELEASE_MANIFEST_PATH
  ) as ReleaseManifest | null;
}

// A promoted (or promotion-committed) version cannot receive a candidate from
// a different commit, and an older version cannot be uploaded after a newer one
// is promoted on the same platform. Re-uploading the exact same commit stays idempotent.
async function assertVersionNotPromoted(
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

async function assertArtifactsStored(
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
async function compareAndSwapJson<T>(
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

function objectKey(url: string, baseUrl: string): string {
  const base = `${baseUrl.replace(/\/$/, '')}/`;
  if (!url.startsWith(base))
    throw new Error('Release artifact has an unexpected origin');
  return decodeURIComponent(url.slice(base.length));
}

// Authoritative selfUpdatable is computed against the live Platform Release Manifest at promote time.
function selfUpdatableAgainstPromoted(
  existing: PlatformManifest | null,
  platform: string,
  version: ProductVersion,
  facts: { historyDatabaseUserVersion: number; nonManagedPayloadDigest: string }
): boolean {
  const promoted = existing?.downloads[platform];
  if (existing?.version === version)
    return existing.downloads[platform].selfUpdatable;
  return (
    promoted?.historyDatabaseUserVersion === facts.historyDatabaseUserVersion &&
    promoted?.nonManagedPayloadDigest === facts.nonManagedPayloadDigest
  );
}

export async function uploadPlatform({
  workspaceRoot,
  platform,
  baseUrl,
  store
}: UploadPlatformOptions): Promise<DesktopPlatformFragment> {
  const rootDir = path.join(workspaceRoot, 'bazaarplusplus-installer');
  const version = readProductVersion(workspaceRoot);
  const validated = validateArtifactManifest({
    rootDir,
    manifestPath: artifactManifestPath(rootDir, platform),
    platform,
    version
  });
  const buildId = candidateBuildId(validated.manifest.gitCommit);
  await assertVersionNotPromoted(
    store,
    version,
    validated.manifest.releasePlatformKey,
    validated.manifest.gitCommit
  );
  // Authoritative selfUpdatable is computed at promote time against the live Platform Release Manifest,
  // keeping candidate fragments deterministic across re-uploads even after intervening promotions.
  const fragment = buildPlatformFragment({
    manifest: validated.manifest,
    baseUrl,
    buildId,
    game: {
      gameVersion: validated.lockEntry.gameVersion,
      managedSha256: validated.lockEntry.sha256
    },
    selfUpdatable: false
  });
  // Freeze and verify every byte before the first remote write. A concurrent
  // local build must never poison an immutable key halfway through an upload.
  const snapshots = new Map<string, Buffer>();
  const uploadItems: [string, ReleaseArtifact, string | undefined][] = [
    [validated.installer, fragment.installer, undefined],
    [validated.updater, fragment.updater, undefined],
    [validated.signature, fragment.signatureFile, undefined],
    [validated.managedPayload, fragment.managedPayload, undefined]
  ];
  if (validated.chunkIndex && fragment.managedPayload.chunkIndex) {
    uploadItems.push([
      validated.chunkIndex,
      fragment.managedPayload.chunkIndex,
      'text/plain'
    ]);
  }
  const uploads = uploadItems.map(([file, record, contentType]) => {
    if (!snapshots.has(file)) snapshots.set(file, fs.readFileSync(file));
    const bytes = snapshots.get(file);
    if (bytes === undefined) throw new Error(`Artifact was not read: ${file}`);
    if (
      bytes.length !== record.size ||
      crypto.createHash('sha256').update(bytes).digest('hex') !== record.sha256
    )
      throw new Error(`Artifact changed before upload: ${file}`);
    return { key: objectKey(record.url, baseUrl), bytes, contentType };
  });
  let managedChunks: ReturnType<typeof verifyAndExtractChunksForUpload> | null =
    null;
  if (validated.chunkIndex && fragment.managedPayload.chunkIndex) {
    const zipBytes = snapshots.get(validated.managedPayload);
    const chunkIndexBytes = snapshots.get(validated.chunkIndex);
    if (!zipBytes || !chunkIndexBytes)
      throw new Error('Managed Payload or Chunk Index snapshot was not read');
    managedChunks = verifyAndExtractChunksForUpload(zipBytes, chunkIndexBytes);
  }
  if (managedChunks) await uploadManagedChunks(store, managedChunks);
  for (const { key, bytes, contentType } of uploads) {
    await putImmutable(store, key, bytes, contentType);
  }
  await putImmutable(
    store,
    `${objectKey(fragment.managedPayload.url, baseUrl)}.sig`,
    Buffer.from(`${fragment.managedPayload.signature}\n`),
    'text/plain'
  );
  if (fragment.managedPayload.chunkIndex) {
    await putImmutable(
      store,
      `${objectKey(fragment.managedPayload.chunkIndex.url, baseUrl)}.sig`,
      Buffer.from(`${fragment.managedPayload.chunkIndex.signature}\n`),
      'text/plain'
    );
  }
  await putImmutable(
    store,
    candidateFragmentKey(version, buildId, fragment.platform),
    jsonBytes(fragment),
    'application/json'
  );
  await assertVersionNotPromoted(
    store,
    version,
    fragment.platform,
    fragment.gitCommit
  );
  await putReplaceable(
    store,
    candidateCurrentKey(version, fragment.platform),
    jsonBytes(
      buildCandidatePointer({
        version,
        platform: fragment.platform,
        gitCommit: fragment.gitCommit
      })
    ),
    'application/json'
  );
  return fragment;
}

// Android upgrades require the signer to match the already-installed App (ADR 0009).
async function assertAndroidSigner(
  store: ObjectStore,
  platform: string,
  signerSha256: string,
  releaseSignerSha256: string
): Promise<void> {
  if (signerSha256 !== releaseSignerSha256)
    throw new Error(
      `The Android App APK is signed by ${signerSha256}, not the release key ${releaseSignerSha256} (docs/adr/0009-android-release-key.md)`
    );
  const manifest = await readPlatformManifest<AndroidPlatformManifest>(
    store,
    platform
  );
  if (!manifest) return;
  const promoted = manifest.downloads[platform].app.signerSha256;
  if (promoted !== signerSha256)
    throw new Error(
      `The Android App APK is signed by ${signerSha256}, not the release key ${promoted} the promoted Android App carries; installed users could not update over it (docs/adr/0009-android-release-key.md)`
    );
}

export async function uploadAndroidPlatform({
  workspaceRoot,
  baseUrl,
  store,
  gitState = gitStateForRoot,
  releaseSignerSha256 = ANDROID_RELEASE_SIGNER_SHA256,
  log = () => {}
}: UploadAndroidPlatformOptions): Promise<AndroidPlatformFragment> {
  const version = readProductVersion(workspaceRoot);
  const { manifest, files } = await readAndroidArtifacts(workspaceRoot);
  const checkout = gitState(
    path.join(workspaceRoot, 'bazaarplusplus-installer')
  );
  if (manifest.gitCommit !== checkout.commit)
    throw new Error(
      `Android build commit mismatch: built ${manifest.gitCommit}, current ${checkout.commit}`
    );
  if (checkout.dirty)
    throw new Error('Current checkout is dirty; refusing upload');
  const { nonManagedPayloadDigest, historyDatabaseUserVersion } = manifest;
  const androidKey = releasePlatform('android').key;
  const buildId = candidateBuildId(manifest.gitCommit);
  await assertVersionNotPromoted(
    store,
    version,
    androidKey,
    manifest.gitCommit
  );
  const fragment = buildAndroidFragment({
    version,
    gitCommit: manifest.gitCommit,
    baseUrl,
    buildId,
    app: manifest.app,
    adaptations: manifest.adaptations,
    loader: manifest.loader,
    selfUpdatable: false,
    historyDatabaseUserVersion,
    nonManagedPayloadDigest
  });
  const named: [string, string][] = [
    [fragment.app.url, candidateKey(version, buildId, manifest.app.key)],
    ...ANDROID_SOURCES.map((source): [string, string] => [
      fragment.adaptations[source].interop.url,
      manifest.adaptations[source].interop.key
    ])
  ];
  for (const [url, key] of named)
    if (objectKey(url, baseUrl) !== key)
      throw new Error(`Android build names ${key}, not ${url}`);
  if (fragment.app.versionCode !== manifest.app.versionCode)
    throw new Error(
      `The Android App was built as versionCode ${manifest.app.versionCode}, not ${fragment.app.versionCode}`
    );
  await assertAndroidSigner(
    store,
    fragment.platform,
    fragment.app.signerSha256,
    releaseSignerSha256
  );
  const allManagedChunks = new Map<
    string,
    { record: ManagedPayloadChunkRecord; bytes: Buffer }
  >();
  const chunkIndexUploads: { key: string; bytes: Buffer; signature: string }[] =
    [];
  for (const source of ANDROID_SOURCES) {
    const chunkIndexFile = files.adaptations[source].chunkIndex;
    const chunkIndexRecord =
      fragment.adaptations[source].managedPayload.chunkIndex;
    if (!chunkIndexFile || !chunkIndexRecord) continue;
    const zipBytes = fs.readFileSync(files.adaptations[source].managedPayload);
    const indexBytes = fs.readFileSync(chunkIndexFile);
    if (
      indexBytes.length !== chunkIndexRecord.size ||
      crypto.createHash('sha256').update(indexBytes).digest('hex') !==
        chunkIndexRecord.sha256
    )
      throw new Error(`Artifact changed before upload: ${chunkIndexFile}`);
    for (const [chunkKey, entry] of verifyAndExtractChunksForUpload(
      zipBytes,
      indexBytes
    )) {
      allManagedChunks.set(chunkKey, entry);
    }
    chunkIndexUploads.push({
      key: objectKey(chunkIndexRecord.url, baseUrl),
      bytes: indexBytes,
      signature: chunkIndexRecord.signature
    });
  }
  if (allManagedChunks.size > 0) {
    await uploadManagedChunks(store, allManagedChunks, { log });
  }
  const interops = ANDROID_SOURCES.map(
    (source) => fragment.adaptations[source].interop
  );
  const uploads: [ReleaseArtifact, string, string][] = [
    [fragment.app, files.app, 'application/vnd.android.package-archive'],
    ...ANDROID_SOURCES.flatMap(
      (source): [ReleaseArtifact, string, string][] => [
        [
          fragment.adaptations[source].interop,
          files.adaptations[source].interop,
          'application/zip'
        ],
        [
          fragment.adaptations[source].managedPayload,
          files.adaptations[source].managedPayload,
          'application/zip'
        ]
      ]
    )
  ];
  for (const [record, file, contentType] of uploads) {
    const key = objectKey(record.url, baseUrl);
    // HEAD lets another adaptation reuse a stored Interop Package without sending it again.
    const stored = interops.includes(record as (typeof interops)[number])
      ? await store.head(key)
      : null;
    const outcome =
      stored?.size === record.size && stored.sha256 === record.sha256
        ? 'present'
        : await putImmutableFile(store, key, file, {
            sha256: record.sha256,
            size: record.size,
            contentType
          });
    log(
      outcome === 'present'
        ? `Already stored: ${key}`
        : `Uploaded ${key} (${record.size} bytes)`
    );
  }
  for (const item of chunkIndexUploads) {
    await putImmutable(store, item.key, item.bytes, 'text/plain');
    await putImmutable(
      store,
      `${item.key}.sig`,
      Buffer.from(`${item.signature}\n`),
      'text/plain'
    );
  }
  for (const source of ANDROID_SOURCES)
    await putImmutable(
      store,
      `${objectKey(fragment.adaptations[source].managedPayload.url, baseUrl)}.sig`,
      Buffer.from(`${fragment.adaptations[source].managedPayload.signature}\n`),
      'text/plain'
    );
  await putImmutable(
    store,
    candidateFragmentKey(version, buildId, fragment.platform),
    jsonBytes(fragment),
    'application/json'
  );
  await assertVersionNotPromoted(
    store,
    version,
    fragment.platform,
    fragment.gitCommit
  );
  await putReplaceable(
    store,
    candidateCurrentKey(version, fragment.platform),
    jsonBytes(
      buildCandidatePointer({
        version,
        platform: fragment.platform,
        gitCommit: fragment.gitCommit
      })
    ),
    'application/json'
  );
  return fragment;
}

// Android's mirror remains recordable after latest.json advances because Android releases independently.
async function assertMirrorRecordable(
  store: ObjectStore,
  version: ProductVersion,
  platform: string
): Promise<void> {
  const key = releasePlatformByKey(platform).key;
  const sources: [string, { version: ProductVersion } | null][] = [
    [platformManifestPath(key), await readPlatformManifest(store, key)]
  ];
  if ((LOCKSTEP_PLATFORM_KEYS as readonly ReleasePlatformKey[]).includes(key))
    sources.push([RELEASE_MANIFEST_PATH, await readLatest(store)]);
  for (const [source, published] of sources) {
    if (published && compareProductVersions(version, published.version) <= 0)
      throw new Error(
        `${source} has already published ${published.version}; a mainland mirror for ${key} ${version} can no longer be recorded, publish a new product version`
      );
  }
  const committed = await readCandidatePointer(
    store,
    candidatePromotedKey(version, key),
    version,
    key
  );
  if (committed)
    throw new Error(
      `${key} ${version} promotion has already started (build ${committed.buildId}); a mainland mirror for ${key} ${version} can no longer be recorded, publish a new product version`
    );
}

// Push, prove the served bytes, then record: the address is derived from the
// mirror host, the version, the build id and the file name, never typed by an operator.
export async function recordMainlandMirror({
  version,
  platform,
  build,
  store,
  sshKey,
  fetchImpl = fetch,
  runRsync,
  allowUnverified = false,
  log = () => {}
}: RecordMainlandMirrorOptions): Promise<MirrorRecord> {
  const key = releasePlatform(platform).key;
  const buildSpec = build === undefined ? undefined : parseBuildId(build);
  let buildId: CandidateBuildId;
  if (buildSpec !== undefined) {
    buildId = buildSpec.buildId;
  } else {
    const current = await readCandidatePointer(
      store,
      candidateCurrentKey(version, key),
      version,
      key
    );
    if (!current)
      throw new Error(
        `Missing ${key} platform candidate for ${version}; run upload for it first`
      );
    buildId = current.buildId;
  }
  const fragment = await readCandidateFragment(store, version, buildId, key);
  if (buildSpec && !matchesBuildSpec(fragment.gitCommit, buildSpec))
    throw new Error(
      `${key} ${version} build ${buildId} is from commit ${fragment.gitCommit}, not ${buildSpec.fullCommit ?? buildSpec.buildId}`
    );
  await assertMirrorRecordable(store, version, key);
  await pushMainlandMirror({
    version,
    buildId,
    fragment,
    sshKey,
    fetchImpl,
    runRsync
  });
  const fileName = mirrorFileName(fragment);
  const url = mainlandMirrorUrl(version, fileName, buildId);
  const result = await checkMainlandMirror({
    platform: key,
    url,
    fileName,
    artifact: mirrorArtifact(fragment),
    fetchImpl
  });
  log(`Mainland mirror ${key}: ${result.outcome} (${result.detail})`);
  assertMainlandMirrors([result], { allowUnverified, log });
  const record = buildMirrorRecord({
    version,
    platform: key,
    url,
    fileName,
    verified: result.outcome === 'verified'
  });
  await writeMirrorRecord(store, record, buildId);
  return record;
}

async function writeMirrorRecord(
  store: ObjectStore,
  record: MirrorRecord,
  buildId: CandidateBuildId
): Promise<void> {
  const { version, platform: key, url } = record;
  // The push and check took minutes; a promotion may have started or published
  // meanwhile. The published/committed state wins, so re-check before and after.
  await assertMirrorRecordable(store, version, key);
  await putReplaceable(
    store,
    candidateMirrorRecordKey(version, buildId, key),
    jsonBytes(record),
    'application/json'
  );
  const published = await readPlatformManifest(store, key);
  if (
    published?.version === version &&
    published.downloads[key].mainlandUrl !== url
  )
    throw new Error(
      `${key} ${version} was promoted while recording; the published mainland mirror ${published.downloads[key].mainlandUrl} stays authoritative and this record is stale`
    );
  const committed = await readCandidatePointer(
    store,
    candidatePromotedKey(version, key),
    version,
    key
  );
  if (committed)
    throw new Error(
      `${key} ${version} promotion started while recording (build ${committed.buildId}); this mirror record is stale`
    );
}

async function writePlatformManifest(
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

async function preflightModManifest(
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

async function writeModManifest(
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

async function writeLockstepManifest(
  store: ObjectStore,
  log: (line: string) => void
): Promise<{ latest: ReleaseManifest | null; advanced: boolean }> {
  const platformManifests: PlatformManifest[] = [];
  for (const platform of LOCKSTEP_PLATFORM_KEYS) {
    const manifest = await readPlatformManifest(store, platform);
    if (!manifest) {
      log(
        `${RELEASE_MANIFEST_PATH} unchanged: ${platform} has no platform manifest yet`
      );
      return { latest: null, advanced: false };
    }
    platformManifests.push(manifest);
  }
  const versions = new Set(
    platformManifests.map((manifest) => manifest.version)
  );
  if (versions.size !== 1) {
    log(
      `${RELEASE_MANIFEST_PATH} unchanged: platforms are at ${[...versions].join(' and ')}`
    );
    return { latest: null, advanced: false };
  }
  let advanced = false;
  const latest = await compareAndSwapJson<ReleaseManifest>(
    store,
    RELEASE_MANIFEST_PATH,
    (existing) => {
      const merged = mergeReleaseManifest({
        platformManifests,
        existingLatest: existing
      });
      if (existing?.version === merged.version) return null;
      advanced = true;
      return merged;
    }
  );
  return { latest, advanced };
}

interface ConfirmPromotionPlan {
  mode: 'confirm';
  version: ProductVersion;
  key: ReleasePlatformKey;
  finalFragment: PlatformFragment;
  manifest: PlatformManifest;
  mirror: null;
}

interface MaterializePromotionPlan {
  mode: 'materialize';
  version: ProductVersion;
  key: ReleasePlatformKey;
  buildId: CandidateBuildId;
  candidateFragment: PlatformFragment;
  finalFragment: PlatformFragment;
  manifest: PlatformManifest;
  mirror: MirrorRecord | null;
}

type PlatformPromotionPlan = ConfirmPromotionPlan | MaterializePromotionPlan;

async function readCandidateMirror(
  store: ObjectStore,
  version: ProductVersion,
  buildId: CandidateBuildId,
  fragment: PlatformFragment,
  {
    withoutMainlandMirror,
    log
  }: { withoutMainlandMirror: boolean; log: (line: string) => void }
): Promise<MirrorRecord | null> {
  const record = readOptionalJson(
    await store.get(
      candidateMirrorRecordKey(version, buildId, fragment.platform)
    ),
    `${fragment.platform} mainland mirror record`
  ) as MirrorRecord | null;
  if (record)
    return validateMirrorRecord(
      record,
      version,
      fragment.platform,
      mirrorFileName(fragment)
    );
  if (withoutMainlandMirror) {
    log(
      `WARNING: publishing ${fragment.platform} without a mainland mirror; it cannot be added to ${version} later`
    );
    return null;
  }
  throw new Error(
    `Missing ${fragment.platform} mainland mirror for ${version} (build ${buildId}); run mirror for it or pass --without-mainland-mirror`
  );
}

async function preparePlatformPromotion({
  store,
  version,
  key,
  buildSpec,
  baseUrl,
  withoutMainlandMirror,
  releaseSignerSha256,
  log,
  now
}: {
  store: ObjectStore;
  version: ProductVersion;
  key: ReleasePlatformKey;
  buildSpec: BuildIdSpec | undefined;
  baseUrl: string;
  withoutMainlandMirror: boolean;
  releaseSignerSha256: string;
  log: (line: string) => void;
  now: Date;
}): Promise<PlatformPromotionPlan> {
  const definition = releasePlatformByKey(key);
  const existing = await readPlatformManifest(store, key);
  if (existing && compareProductVersions(version, existing.version) < 0)
    throw new Error(
      `Refusing ${key} release rollback from ${existing.version} to ${version}`
    );
  if (existing?.version === version) {
    if (buildSpec && !matchesBuildSpec(existing.gitCommit, buildSpec))
      throw new Error(
        `${key} ${version} was already published from commit ${existing.gitCommit}, not ${buildSpec.fullCommit ?? buildSpec.buildId}`
      );
    const finalFragment = await readFragment(store, version, key);
    await assertArtifactsStored(store, finalFragment, baseUrl);
    if (definition.kind === 'android')
      await assertAndroidSigner(
        store,
        key,
        (finalFragment as AndroidPlatformFragment).app.signerSha256,
        releaseSignerSha256
      );
    const manifest = buildPlatformManifest({
      version,
      fragment: finalFragment,
      mirror: null,
      existing,
      now
    });
    await preflightModManifest(store, key, manifest);
    return {
      mode: 'confirm',
      version,
      key,
      finalFragment,
      manifest,
      mirror: null
    };
  }
  const committed = await readCandidatePointer(
    store,
    candidatePromotedKey(version, key),
    version,
    key
  );
  let buildId: CandidateBuildId;
  if (committed) {
    if (buildSpec && !matchesBuildSpec(committed.gitCommit, buildSpec))
      throw new Error(
        `${key} ${version} promotion is already committed to build ${committed.buildId} (${committed.gitCommit}), not ${buildSpec.fullCommit ?? buildSpec.buildId}`
      );
    buildId = committed.buildId;
  } else if (buildSpec !== undefined) {
    buildId = buildSpec.buildId;
  } else {
    const current = await readCandidatePointer(
      store,
      candidateCurrentKey(version, key),
      version,
      key
    );
    if (!current)
      throw new Error(
        `Missing ${key} platform candidate for ${version}; run upload for it first`
      );
    buildId = current.buildId;
  }
  const candidateFragment = await readCandidateFragment(
    store,
    version,
    buildId,
    key
  );
  if (buildSpec && !matchesBuildSpec(candidateFragment.gitCommit, buildSpec))
    throw new Error(
      `${key} ${version} build ${buildId} is from commit ${candidateFragment.gitCommit}, not ${buildSpec.fullCommit ?? buildSpec.buildId}`
    );
  await assertArtifactsStored(store, candidateFragment, baseUrl);
  if (definition.kind === 'android')
    await assertAndroidSigner(
      store,
      key,
      (candidateFragment as AndroidPlatformFragment).app.signerSha256,
      releaseSignerSha256
    );
  const mirror = await readCandidateMirror(
    store,
    version,
    buildId,
    candidateFragment,
    { withoutMainlandMirror, log }
  );
  const selfUpdatable =
    committed?.selfUpdatable ??
    selfUpdatableAgainstPromoted(existing, key, version, candidateFragment);
  const finalFragment = finalizeCandidateFragment(candidateFragment, {
    baseUrl,
    selfUpdatable
  });
  const manifest = buildPlatformManifest({
    version,
    fragment: finalFragment,
    mirror,
    existing,
    now
  });
  await preflightModManifest(store, key, manifest);
  return {
    mode: 'materialize',
    version,
    key,
    buildId,
    candidateFragment,
    finalFragment,
    manifest,
    mirror
  };
}

// First-write-wins commitment point written before the first CopyObject into
// <version>/<platform>/ so concurrent promotes cannot interleave artifacts and
// crash retries resume the committed buildId (ADR 0027).
async function commitPlatformPromotion(
  store: ObjectStore,
  plan: PlatformPromotionPlan
): Promise<void> {
  if (plan.mode !== 'materialize') return;
  await putImmutable(
    store,
    candidatePromotedKey(plan.version, plan.key),
    jsonBytes({
      ...buildCandidatePointer({
        version: plan.version,
        platform: plan.key,
        gitCommit: plan.candidateFragment.gitCommit
      }),
      selfUpdatable: plan.finalFragment.selfUpdatable
    }),
    'application/json'
  );
}

async function materializePlatformPromotion(
  store: ObjectStore,
  plan: PlatformPromotionPlan,
  baseUrl: string
): Promise<void> {
  if (plan.mode !== 'materialize') return;
  const { version, key, buildId, candidateFragment, finalFragment, mirror } =
    plan;
  const prefix = `${candidatePrefix(version, buildId)}/`;
  const copied = new Set<string>();
  for (const record of fragmentArtifacts(candidateFragment)) {
    const sourceKey = objectKey(record.url, baseUrl);
    // Content-addressed objects (e.g. android/interop/<sha256>.zip) already live
    // at their final key and are never copied onto themselves.
    if (!sourceKey.startsWith(prefix)) continue;
    const destKey = finalKeyFromCandidate(version, buildId, sourceKey);
    if (copied.has(destKey)) continue;
    copied.add(destKey);
    await copyImmutable(store, sourceKey, destKey, {
      size: record.size,
      sha256: record.sha256
    });
  }
  if (finalFragment.kind === 'android-app') {
    const android = finalFragment as AndroidPlatformFragment;
    for (const source of ANDROID_SOURCES) {
      const payload = android.adaptations[source].managedPayload;
      await putImmutable(
        store,
        `${androidManagedPayloadKey(version, source)}.sig`,
        Buffer.from(`${payload.signature}\n`),
        'text/plain'
      );
      if (payload.chunkIndex) {
        await putImmutable(
          store,
          `${androidManagedPayloadChunkIndexKey(version, source)}.sig`,
          Buffer.from(`${payload.chunkIndex.signature}\n`),
          'text/plain'
        );
      }
    }
  } else {
    const desktop = finalFragment as DesktopPlatformFragment;
    await putImmutable(
      store,
      `${managedPayloadKey(version, key)}.sig`,
      Buffer.from(`${desktop.managedPayload.signature}\n`),
      'text/plain'
    );
    if (desktop.managedPayload.chunkIndex) {
      await putImmutable(
        store,
        `${managedPayloadChunkIndexKey(version, key)}.sig`,
        Buffer.from(`${desktop.managedPayload.chunkIndex.signature}\n`),
        'text/plain'
      );
    }
  }
  if (mirror) {
    await putImmutable(
      store,
      mirrorRecordKey(version, key),
      jsonBytes(mirror),
      'application/json'
    );
  }
  await putImmutable(
    store,
    fragmentKey(version, key),
    jsonBytes(finalFragment),
    'application/json'
  );
}

export async function promotePlatform({
  version,
  platform,
  build,
  baseUrl,
  store,
  withoutMainlandMirror = false,
  log = () => {},
  releaseSignerSha256 = ANDROID_RELEASE_SIGNER_SHA256,
  now = new Date()
}: PromotePlatformOptions): Promise<PromotePlatformResult> {
  const definition = releasePlatform(platform);
  const key = definition.key;
  const lockstep = (
    LOCKSTEP_PLATFORM_KEYS as readonly ReleasePlatformKey[]
  ).includes(key);
  const buildSpec = build === undefined ? undefined : parseBuildId(build);
  const plan = await preparePlatformPromotion({
    store,
    version,
    key,
    buildSpec,
    baseUrl,
    withoutMainlandMirror,
    releaseSignerSha256,
    log,
    now
  });
  await commitPlatformPromotion(store, plan);
  await materializePlatformPromotion(store, plan, baseUrl);
  const manifest = await writePlatformManifest(store, {
    version,
    fragment: plan.finalFragment,
    mirror: plan.mirror,
    now
  });
  await writeModManifest(store, key, manifest);
  if (!lockstep) return { platform: manifest, latest: null, advanced: false };
  const latest = await writeLockstepManifest(store, log);
  return {
    platform: manifest,
    latest: latest.latest,
    advanced: latest.advanced
  };
}

export async function promoteRelease({
  version,
  build,
  baseUrl,
  store,
  withoutMainlandMirror = false,
  log = () => {},
  now = new Date()
}: PromoteReleaseOptions): Promise<ReleaseManifest> {
  const buildSpec = build === undefined ? undefined : parseBuildId(build);
  const existingLatest = await readLatest(store);
  if (existingLatest?.version === version) {
    const confirmed: [string, PlatformManifest][] = [];
    for (const platform of LOCKSTEP_PLATFORM_KEYS) {
      const committedHash = releaseManifestPlatformCommit(
        existingLatest,
        platform
      );
      if (!committedHash)
        throw new Error(
          `Published ${RELEASE_MANIFEST_PATH} for ${version} lacks ${platform} gitCommit`
        );
      if (buildSpec && !matchesBuildSpec(committedHash, buildSpec))
        throw new Error(
          `${platform} ${version} was already published from commit ${committedHash}, not ${buildSpec.fullCommit ?? buildSpec.buildId}`
        );
      const fragment = await readFragment<DesktopPlatformFragment>(
        store,
        version,
        platform
      );
      await assertArtifactsStored(store, fragment, baseUrl);
      const { gitCommits: _ignored, ...rest } = existingLatest;
      const split: DesktopPlatformManifest = {
        ...rest,
        gitCommit: committedHash,
        platforms: { [platform]: existingLatest.platforms[platform] },
        downloads: { [platform]: existingLatest.downloads[platform] }
      };
      validatePlatformManifest(split, platform);
      buildPlatformManifest({ version, fragment, existing: split, now });
      const current = await readPlatformManifest<DesktopPlatformManifest>(
        store,
        platform
      );
      // Confirming an older lockstep release must not move a platform that
      // has since advanced. Its newer promotion owns the mod endpoint too.
      if (current && compareProductVersions(current.version, version) > 0)
        continue;
      const manifest = current?.version === version ? current : split;
      buildPlatformManifest({ version, fragment, existing: manifest, now });
      await preflightModManifest(store, platform, manifest);
      confirmed.push([platform, manifest]);
    }
    for (const [platform, manifest] of confirmed)
      await writeModManifest(store, platform, manifest);
    return existingLatest;
  }
  const plans: PlatformPromotionPlan[] = [];
  for (const key of LOCKSTEP_PLATFORM_KEYS) {
    plans.push(
      await preparePlatformPromotion({
        store,
        version,
        key,
        buildSpec,
        baseUrl,
        withoutMainlandMirror,
        releaseSignerSha256: ANDROID_RELEASE_SIGNER_SHA256,
        log,
        now
      })
    );
  }
  mergeReleaseManifest({
    platformManifests: plans.map((plan) => plan.manifest),
    existingLatest
  });
  for (const plan of plans) await commitPlatformPromotion(store, plan);
  for (const plan of plans)
    await materializePlatformPromotion(store, plan, baseUrl);
  // Write platform manifests first so clients can find them as soon as latest.json advances.
  const stored: PlatformManifest[] = [];
  for (const plan of plans) {
    const manifest = await writePlatformManifest(store, {
      version,
      fragment: plan.finalFragment,
      mirror: plan.mirror,
      now
    });
    await writeModManifest(store, plan.key, manifest);
    stored.push(manifest);
  }
  return compareAndSwapJson<ReleaseManifest>(
    store,
    RELEASE_MANIFEST_PATH,
    (existing) => {
      const latest = mergeReleaseManifest({
        platformManifests: stored,
        existingLatest: existing
      });
      return existing?.version === version ? null : latest;
    }
  );
}
