import fs from 'node:fs';
import crypto from 'node:crypto';
import { compareProductVersions, readProductVersion } from '../product.ts';
import { putImmutable } from '../storage/r2-store.ts';
import {
  RELEASE_MANIFEST_PATH,
  buildPlatformFragment,
  buildPlatformManifest,
  candidateBuildId,
  matchesBuildSpec,
  mergeReleaseManifest,
  releaseManifestPlatformCommit,
  validatePlatformManifest
} from '../manifest.ts';
import {
  uploadManagedChunks,
  verifyAndExtractChunksForUpload
} from '../payload/managed-payload-chunks.ts';
import type {
  BuildIdSpec,
  DesktopPlatformFragment,
  DesktopPlatformManifest,
  PlatformManifest,
  ReleaseArtifact,
  ReleaseManifest
} from '../manifest.ts';
import type { ObjectStore } from '../storage/r2-store.ts';
import { LOCKSTEP_PLATFORM_KEYS } from '../release-platforms.ts';
import type { TauriBuildPlatform } from '../release-platforms.ts';
import {
  artifactManifestPath,
  validateArtifactManifest,
  installerRoot
} from './artifact-manifest.ts';
import {
  readOptionalJson,
  readFragment,
  readPlatformManifest,
  assertVersionNotPromoted,
  assertArtifactsStored,
  compareAndSwapJson,
  objectKey,
  preflightModManifest,
  writeModManifest,
  writeCandidate
} from '../storage/candidate-store.ts';

export interface UploadPlatformOptions {
  workspaceRoot: string;
  platform: TauriBuildPlatform;
  baseUrl: string;
  store: ObjectStore;
}

export async function uploadPlatform({
  workspaceRoot,
  platform,
  baseUrl,
  store
}: UploadPlatformOptions): Promise<DesktopPlatformFragment> {
  const rootDir = installerRoot(workspaceRoot);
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
  await writeCandidate(store, fragment);
  return fragment;
}

export async function readLatest(
  store: ObjectStore
): Promise<ReleaseManifest | null> {
  return readOptionalJson(
    await store.get(RELEASE_MANIFEST_PATH),
    RELEASE_MANIFEST_PATH
  ) as ReleaseManifest | null;
}

export async function advanceLockstepIfReady(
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
  return writeLockstepManifest(store, platformManifests);
}

export async function writeLockstepManifest(
  store: ObjectStore,
  platformManifests: PlatformManifest[]
): Promise<{ latest: ReleaseManifest; advanced: boolean }> {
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

export async function confirmLockstepRelease(
  store: ObjectStore,
  existingLatest: ReleaseManifest,
  buildSpec: BuildIdSpec | undefined,
  baseUrl: string,
  now: Date
): Promise<ReleaseManifest> {
  const { version } = existingLatest;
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
