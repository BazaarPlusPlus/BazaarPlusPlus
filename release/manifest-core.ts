import path from 'node:path';
import { assertProductVersion } from './product.ts';
import type { ProductVersion } from './product.ts';
import type { ReleasePlatformKey } from './release-platforms.ts';
import { RELEASE_BASE_URL } from './downloads.ts';
import type {
  ManagedPayloadChunkIndexDownload,
  ManagedPayloadDownload
} from './downloads.ts';
import { MANAGED_CHUNKS_PREFIX } from './payload/managed-payload-chunks.ts';

export interface FragmentIdentity {
  schemaVersion: 1;
  version: ProductVersion;
  platform: ReleasePlatformKey;
  gitCommit: string;
}

export interface ManagedPayloadTarget {
  payload: ManagedPayloadDownload;
  finalKey: string;
  finalChunkIndexKey: string;
}

export interface FragmentRewrite {
  selfUpdatable: boolean;
  rewriteUrl: (url: string) => string;
  rewriteManaged: (payload: ManagedPayloadDownload) => ManagedPayloadDownload;
}

export interface ReleaseArtifact {
  url: string;
  size: number;
  sha256: string;
}

export interface MirrorRecord {
  schemaVersion: 1;
  version: ProductVersion;
  platform: string;
  url: string;
  fileName: string;
  verified: boolean;
}

export type CandidateBuildId = string;

export interface BuildIdSpec {
  buildId: CandidateBuildId;
  fullCommit?: string;
}

export interface CandidatePointer {
  schemaVersion: 1;
  version: ProductVersion;
  platform: ReleasePlatformKey;
  buildId: CandidateBuildId;
  gitCommit: string;
  fragmentKey: string;
  /** Captured when promotion commits the build. */
  selfUpdatable?: boolean;
}

export interface BuildMirrorRecordOptions {
  version: ProductVersion;
  platform: string;
  url: string;
  fileName: string;
  verified: boolean;
}

export const RELEASE_BASE_PATH = new URL(RELEASE_BASE_URL).pathname.replace(
  /\/$/,
  ''
);

export const SHA256 = /^[a-f0-9]{64}$/;
export const GIT_COMMIT = /^[a-f0-9]{40,64}$/;
const CANDIDATE_BUILD_ID = /^[a-f0-9]{12}$/;

export function assertBuildId(value: unknown): CandidateBuildId {
  if (typeof value !== 'string' || !CANDIDATE_BUILD_ID.test(value))
    throw new Error(
      `Invalid candidate build id: ${JSON.stringify(value)}; expected 12 lowercase hex characters`
    );
  return value;
}

export function candidateBuildId(gitCommit: string): CandidateBuildId {
  if (!GIT_COMMIT.test(gitCommit ?? ''))
    throw new Error(`Invalid Git commit: ${JSON.stringify(gitCommit)}`);
  return gitCommit.slice(0, 12);
}

export function assertFragmentIdentity(
  fragment: FragmentIdentity,
  version: ProductVersion,
  platform: string,
  buildId?: CandidateBuildId
): void {
  if (
    fragment?.schemaVersion !== 1 ||
    fragment.version !== version ||
    fragment.platform !== platform ||
    !GIT_COMMIT.test(fragment.gitCommit ?? '')
  )
    throw new Error(`Invalid ${platform} platform fragment for ${version}`);
  if (
    buildId !== undefined &&
    candidateBuildId(fragment.gitCommit) !== assertBuildId(buildId)
  )
    throw new Error(
      `${platform} candidate fragment commit ${fragment.gitCommit} does not match build ${buildId}`
    );
}

export function parseBuildId(value: unknown): BuildIdSpec {
  if (typeof value !== 'string')
    throw new Error(
      `Invalid build id: ${JSON.stringify(value)}; expected a 12-character short commit SHA or full Git commit SHA`
    );
  const normalized = value.trim().toLowerCase();
  if (CANDIDATE_BUILD_ID.test(normalized)) return { buildId: normalized };
  if (GIT_COMMIT.test(normalized))
    return { buildId: normalized.slice(0, 12), fullCommit: normalized };
  throw new Error(
    `Invalid build id: ${JSON.stringify(value)}; expected a 12-character short commit SHA or full Git commit SHA`
  );
}

export function matchesBuildSpec(
  gitCommit: string,
  spec: BuildIdSpec
): boolean {
  if (!GIT_COMMIT.test(gitCommit ?? '')) return false;
  if (candidateBuildId(gitCommit) !== spec.buildId) return false;
  return spec.fullCommit === undefined || gitCommit === spec.fullCommit;
}

export function candidatePrefix(
  version: ProductVersion,
  buildId: CandidateBuildId
): string {
  return `candidates/${assertProductVersion(version)}/${assertBuildId(buildId)}`;
}

export function releasePrefix(
  version: ProductVersion,
  buildId?: CandidateBuildId
): string {
  return buildId === undefined
    ? assertProductVersion(version)
    : candidatePrefix(version, buildId);
}

export function candidateKey(
  version: ProductVersion,
  buildId: CandidateBuildId,
  finalKey: string
): string {
  const expectedPrefix = `${assertProductVersion(version)}/`;
  if (!finalKey.startsWith(expectedPrefix))
    throw new Error(
      `Expected a release key under ${expectedPrefix}, got ${finalKey}`
    );
  return `${candidatePrefix(version, buildId)}/${finalKey.slice(expectedPrefix.length)}`;
}

export function finalKeyFromCandidate(
  version: ProductVersion,
  buildId: CandidateBuildId,
  key: string
): string {
  const prefix = `${candidatePrefix(version, buildId)}/`;
  if (!key.startsWith(prefix))
    throw new Error(`Expected a candidate key under ${prefix}, got ${key}`);
  return `${assertProductVersion(version)}/${key.slice(prefix.length)}`;
}

export function candidateFragmentKey(
  version: ProductVersion,
  buildId: CandidateBuildId,
  platform: string
): string {
  return candidateKey(version, buildId, fragmentKey(version, platform));
}

export function candidateMirrorRecordKey(
  version: ProductVersion,
  buildId: CandidateBuildId,
  platform: string
): string {
  return candidateKey(version, buildId, mirrorRecordKey(version, platform));
}

export function candidateCurrentKey(
  version: ProductVersion,
  platform: string
): string {
  return `candidates/${assertProductVersion(version)}/${platform}/current.json`;
}

export function candidatePromotedKey(
  version: ProductVersion,
  platform: string
): string {
  return `candidates/${assertProductVersion(version)}/${platform}/promoted.json`;
}

export function buildCandidatePointer({
  version,
  platform,
  gitCommit
}: {
  version: ProductVersion;
  platform: ReleasePlatformKey;
  gitCommit: string;
}): CandidatePointer {
  const buildId = candidateBuildId(gitCommit);
  return validateCandidatePointer(
    {
      schemaVersion: 1,
      version: assertProductVersion(version),
      platform,
      buildId,
      gitCommit,
      fragmentKey: candidateFragmentKey(version, buildId, platform)
    },
    version,
    platform
  );
}

export function validateCandidatePointer(
  pointer: CandidatePointer,
  version: ProductVersion,
  platform: string
): CandidatePointer {
  if (
    pointer?.schemaVersion !== 1 ||
    (pointer.selfUpdatable !== undefined &&
      typeof pointer.selfUpdatable !== 'boolean') ||
    pointer.version !== version ||
    pointer.platform !== platform ||
    !GIT_COMMIT.test(pointer.gitCommit ?? '') ||
    pointer.buildId !== candidateBuildId(pointer.gitCommit) ||
    pointer.fragmentKey !==
      candidateFragmentKey(version, pointer.buildId, platform)
  )
    throw new Error(`Invalid ${platform} candidate pointer for ${version}`);
  return pointer;
}

export function assertRecord(
  record: ReleaseArtifact | undefined,
  description: string
): asserts record is ReleaseArtifact {
  if (
    !record ||
    !Number.isSafeInteger(record.size) ||
    record.size <= 0 ||
    !/^[a-f0-9]{64}$/.test(record.sha256 ?? '')
  )
    throw new Error(`Invalid ${description} release artifact`);
  const url = new URL(record.url);
  if (
    url.protocol !== 'https:' ||
    url.username ||
    url.password ||
    url.hash ||
    url.search
  )
    throw new Error(`Unsafe ${description} release URL`);
}

export function installerFileName(installerUrl: string): string {
  const fileName = decodeURIComponent(
    path.posix.basename(new URL(installerUrl).pathname)
  );
  if (!fileName)
    throw new Error(`Installer URL has no file name: ${installerUrl}`);
  return fileName;
}

export function assertMirrorUrl(value: string): string {
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw new Error(`Invalid mainland mirror URL: ${JSON.stringify(value)}`);
  }
  if (url.protocol !== 'https:' || url.username || url.password)
    throw new Error(`Unsafe mainland mirror URL: ${value}`);
  return value;
}

// R2 object keys stored beside each uploaded release; never change them.
export function mirrorRecordKey(
  version: ProductVersion,
  platform: string
): string {
  return `${version}/${platform}/mirror/mainland.json`;
}

export function fragmentKey(version: ProductVersion, platform: string): string {
  return `${version}/${platform}/updater/platform-manifest.json`;
}

export function managedPayloadKey(
  version: ProductVersion,
  platform: string
): string {
  return `${version}/${platform}/managed/BazaarPlusPlus_${version}_${platform}-managed.zip`;
}

export function managedPayloadChunkIndexKey(
  version: ProductVersion,
  platform: string
): string {
  return `${version}/${platform}/managed/BazaarPlusPlus_${version}_${platform}-managed.chunks.txt`;
}

export function managedChunksBaseUrl(baseUrl: string): string {
  return `${assertReleaseOrigin(baseUrl)}/${MANAGED_CHUNKS_PREFIX}`;
}

export function assertReleaseOrigin(baseUrl: string): string {
  const base = new URL(baseUrl);
  if (
    base.protocol !== 'https:' ||
    base.username ||
    base.password ||
    base.search ||
    base.hash
  )
    throw new Error('Unsafe release origin');
  return baseUrl.replace(/\/$/, '');
}

export function buildMirrorRecord({
  version,
  platform,
  url,
  fileName,
  verified
}: BuildMirrorRecordOptions): MirrorRecord {
  return validateMirrorRecord(
    {
      schemaVersion: 1,
      version: assertProductVersion(version),
      platform,
      url,
      fileName,
      verified: Boolean(verified)
    },
    version,
    platform,
    fileName
  );
}

export function validateMirrorRecord(
  record: MirrorRecord,
  version: ProductVersion,
  platform: string,
  fileName: string
): MirrorRecord {
  if (
    record?.schemaVersion !== 1 ||
    record.version !== version ||
    record.platform !== platform ||
    typeof record.verified !== 'boolean'
  )
    throw new Error(
      `Invalid ${platform} mainland mirror record for ${version}`
    );
  assertMirrorUrl(record.url);
  if (record.fileName !== fileName)
    throw new Error(
      `${platform} mainland mirror was recorded for ${record.fileName}, but the release ships ${fileName}`
    );
  return record;
}

export function positiveInteger(value: number): boolean {
  return Number.isSafeInteger(value) && value > 0;
}

function assertChunkIndex(
  record: ManagedPayloadChunkIndexDownload,
  parentUrl: string,
  expectedKey: string,
  platform: string
): void {
  assertRecord(record, `${platform} Managed Payload chunk index`);
  if (typeof record.signature !== 'string' || !record.signature.trim())
    throw new Error(
      `Missing Managed Payload chunk index signature: ${platform}`
    );
  const indexUrl = new URL(record.url);
  if (indexUrl.pathname !== `${RELEASE_BASE_PATH}/${expectedKey}`)
    throw new Error(
      `Unexpected Managed Payload chunk index URL: ${record.url}`
    );
  const parent = new URL(parentUrl);
  if (indexUrl.origin !== parent.origin)
    throw new Error(
      `Managed Payload chunk index origin differs from Managed Payload: ${record.url}`
    );
  const chunksUrl = new URL(record.chunksBaseUrl);
  if (
    chunksUrl.protocol !== 'https:' ||
    chunksUrl.username ||
    chunksUrl.password ||
    chunksUrl.search ||
    chunksUrl.hash ||
    chunksUrl.origin !== parent.origin ||
    chunksUrl.pathname !== `${RELEASE_BASE_PATH}/${MANAGED_CHUNKS_PREFIX}`
  )
    throw new Error(
      `Unexpected Managed Payload chunksBaseUrl: ${record.chunksBaseUrl}`
    );
}

export function assertManagedPayload(
  record: ManagedPayloadDownload,
  version: ProductVersion,
  platform: string,
  expectedChunkIndexKey?: string,
  buildId?: CandidateBuildId
): void {
  assertRecord(record, `${platform} Managed Payload`);
  if (typeof record.signature !== 'string' || !record.signature.trim())
    throw new Error(`Missing Managed Payload signature: ${platform}`);
  if (
    !new URL(record.url).pathname.startsWith(
      `${RELEASE_BASE_PATH}/${releasePrefix(version, buildId)}/${platform}/managed/`
    )
  )
    throw new Error(`Artifact URL is outside its release: ${record.url}`);
  if (record.chunkIndex !== undefined) {
    if (!expectedChunkIndexKey)
      throw new Error(
        `Unexpected Managed Payload chunk index without expected key: ${platform}`
      );
    assertChunkIndex(
      record.chunkIndex,
      record.url,
      expectedChunkIndexKey,
      platform
    );
  }
}
