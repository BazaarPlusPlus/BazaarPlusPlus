import { compareProductVersions } from './product.ts';
import {
  copyImmutable,
  putImmutable,
  putReplaceable
} from './storage/r2-store.ts';
import {
  RELEASE_MANIFEST_PATH,
  buildCandidatePointer,
  buildMirrorRecord,
  buildPlatformManifest,
  candidateCurrentKey,
  candidateMirrorRecordKey,
  candidatePrefix,
  candidatePromotedKey,
  finalKeyFromCandidate,
  finalizeCandidateFragment,
  fragmentArtifacts,
  fragmentKey,
  managedPayloads,
  matchesBuildSpec,
  mergeReleaseManifest,
  mirrorArtifact,
  mirrorFileName,
  mirrorRecordKey,
  modManifestPath,
  parseBuildId,
  platformManifestPath,
  validateMirrorRecord
} from './manifest.ts';
import type {
  AndroidPlatformFragment,
  BuildIdSpec,
  CandidateBuildId,
  MirrorRecord,
  PlatformFragment,
  PlatformManifest,
  ReleaseManifest
} from './manifest.ts';
import {
  assertMainlandMirrors,
  checkMainlandMirror,
  mainlandMirrorUrl,
  pullMainlandMirror
} from './storage/mirror.ts';
import type { RunSsh } from './storage/mirror.ts';
import type { ProductVersion } from './product.ts';
import type { FetchImpl, ObjectStore } from './storage/r2-store.ts';
import {
  LOCKSTEP_PLATFORM_KEYS,
  releasePlatform,
  releasePlatformByKey
} from './release-platforms.ts';
import type { ReleasePlatformKey } from './release-platforms.ts';
import {
  jsonBytes,
  readOptionalJson,
  readFragment,
  readCandidateFragment,
  readCandidatePointer,
  readPlatformManifest,
  assertArtifactsStored,
  objectKey,
  preflightModManifest,
  writeModManifest,
  writePlatformManifest
} from './storage/candidate-store.ts';
import {
  readLatest,
  advanceLockstepIfReady,
  confirmLockstepRelease,
  writeLockstepManifest
} from './desktop/desktop-publish.ts';
import { assertAndroidSigner } from './android/android-publish.ts';
import { purgeCdnUrls } from './storage/cf-purge.ts';
import type { PurgeCallback } from './storage/cf-purge.ts';

async function purgeAfterPublish(
  urls: readonly string[],
  purge: PurgeCallback | undefined,
  log: (line: string) => void
): Promise<void> {
  // Callers that own an R2 store must opt into the network side effect. The CLI
  // supplies this callback for environment-backed releases, while unit tests
  // can omit it safely.
  if (purge) await purgeCdnUrls(urls, { purge, log });
}

export { uploadPlatform } from './desktop/desktop-publish.ts';
export type { UploadPlatformOptions } from './desktop/desktop-publish.ts';
export { uploadAndroidPlatform } from './android/android-publish.ts';
export type { UploadAndroidPlatformOptions } from './android/android-publish.ts';

export interface RecordMainlandMirrorOptions {
  version: ProductVersion;
  platform: string;
  build?: string;
  store: ObjectStore;
  sshKey: string;
  fetchImpl?: FetchImpl;
  runSsh?: RunSsh;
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
  purge?: PurgeCallback;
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
  purge?: PurgeCallback;
}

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
    promoted?.nonManagedPayloadDigest === facts.nonManagedPayloadDigest &&
    (platform === releasePlatform('android').key ||
      promoted.historyDatabaseUserVersion === facts.historyDatabaseUserVersion)
  );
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

export async function recordMainlandMirror({
  version,
  platform,
  build,
  store,
  sshKey,
  fetchImpl = fetch,
  runSsh,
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
  await pullMainlandMirror({
    version,
    buildId,
    fragment,
    sshKey,
    runSsh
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
  // The pull and check took minutes; a promotion may have started or published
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
  releaseSignerSha256?: string;
  log: (line: string) => void;
  now: Date;
}): Promise<PlatformPromotionPlan> {
  const definition = releasePlatformByKey(key);
  async function verifyArtifacts(fragment: PlatformFragment): Promise<void> {
    await assertArtifactsStored(store, fragment, baseUrl);
    if (definition.kind === 'android')
      await assertAndroidSigner(
        store,
        fragment as AndroidPlatformFragment,
        releaseSignerSha256
      );
  }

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
    await verifyArtifacts(finalFragment);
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
  await verifyArtifacts(candidateFragment);
  const mirror = await readCandidateMirror(
    store,
    version,
    buildId,
    candidateFragment,
    {
      withoutMainlandMirror,
      log
    }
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
// crash retries resume the committed buildId (ADR 0001).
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
    if (!sourceKey.startsWith(prefix)) continue;
    const destKey = finalKeyFromCandidate(version, buildId, sourceKey);
    if (copied.has(destKey)) continue;
    copied.add(destKey);
    await copyImmutable(store, sourceKey, destKey, {
      size: record.size,
      sha256: record.sha256
    });
  }
  for (const { payload, finalKey, finalChunkIndexKey } of managedPayloads(
    finalFragment
  )) {
    await putImmutable(
      store,
      `${finalKey}.sig`,
      Buffer.from(`${payload.signature}\n`),
      'text/plain'
    );
    if (payload.chunkIndex) {
      await putImmutable(
        store,
        `${finalChunkIndexKey}.sig`,
        Buffer.from(`${payload.chunkIndex.signature}\n`),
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
  releaseSignerSha256,
  now = new Date(),
  purge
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
  const platformUrl = `https://cdn.bazaarplusplus.com/installer/${platformManifestPath(key)}`;
  const modUrl = `https://cdn.bazaarplusplus.com/installer/${modManifestPath(key)}`;
  if (!lockstep) {
    await purgeAfterPublish([platformUrl, modUrl], purge, log);
    return { platform: manifest, latest: null, advanced: false };
  }
  const latest = await advanceLockstepIfReady(store, log);
  await purgeAfterPublish(
    [
      platformUrl,
      modUrl,
      ...(latest.advanced
        ? ['https://cdn.bazaarplusplus.com/installer/latest.json']
        : [])
    ],
    purge,
    log
  );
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
  now = new Date(),
  purge
}: PromoteReleaseOptions): Promise<ReleaseManifest> {
  const buildSpec = build === undefined ? undefined : parseBuildId(build);
  const existingLatest = await readLatest(store);
  if (existingLatest?.version === version) {
    return confirmLockstepRelease(
      store,
      existingLatest,
      buildSpec,
      baseUrl,
      now
    );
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
    await purgeAfterPublish(
      [
        `https://cdn.bazaarplusplus.com/installer/${platformManifestPath(plan.key)}`,
        `https://cdn.bazaarplusplus.com/installer/${modManifestPath(plan.key)}`
      ],
      purge,
      log
    );
  }
  const latest = (await writeLockstepManifest(store, stored)).latest;
  await purgeAfterPublish(
    ['https://cdn.bazaarplusplus.com/installer/latest.json'],
    purge,
    log
  );
  return latest;
}
