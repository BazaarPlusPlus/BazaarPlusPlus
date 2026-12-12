import { isDeepStrictEqual } from 'node:util';
import { assertProductVersion, compareProductVersions } from './product.ts';
import type { ProductVersion } from './product.ts';
import {
  LOCKSTEP_PLATFORM_KEYS,
  RELEASE_PLATFORM_KEYS,
  releasePlatformByKey
} from './release-platforms.ts';
import type { ManagedPayloadDownload } from './downloads.ts';
import * as android from './android-manifest.ts';
import type {
  AndroidCarriedRelease,
  AndroidCarriedReleaseOptions,
  AndroidPlatformFragment,
  AndroidPlatformManifest
} from './android-manifest.ts';
import * as desktop from './desktop-manifest.ts';
import type {
  DesktopPlatformFragment,
  DesktopPlatformManifest,
  ReleaseManifest
} from './desktop-manifest.ts';
import {
  assertReleaseOrigin,
  assertBuildId,
  candidateBuildId,
  candidatePrefix,
  installerFileName,
  validateMirrorRecord
} from './manifest-core.ts';
import type {
  ManagedPayloadTarget,
  ReleaseArtifact,
  MirrorRecord,
  CandidateBuildId
} from './manifest-core.ts';

export {
  MANAGED_CHUNKS_PREFIX,
  managedChunkKey
} from './managed-payload-chunks.ts';
export {
  RELEASE_MANIFEST_PATH,
  modManifestPath,
  platformManifestPath
} from './downloads.ts';
export {
  assertBuildId,
  candidateBuildId,
  parseBuildId,
  matchesBuildSpec,
  candidatePrefix,
  candidateKey,
  finalKeyFromCandidate,
  candidateFragmentKey,
  candidateMirrorRecordKey,
  candidateCurrentKey,
  candidatePromotedKey,
  buildCandidatePointer,
  validateCandidatePointer,
  installerFileName,
  assertMirrorUrl,
  mirrorRecordKey,
  fragmentKey,
  managedPayloadKey,
  managedPayloadChunkIndexKey,
  managedChunksBaseUrl,
  buildMirrorRecord,
  validateMirrorRecord
} from './manifest-core.ts';
export type {
  ReleaseArtifact,
  MirrorRecord,
  CandidateBuildId,
  BuildIdSpec,
  CandidatePointer,
  BuildMirrorRecordOptions
} from './manifest-core.ts';
export {
  releaseManifestPlatformCommit,
  buildPlatformFragment,
  mergeReleaseManifest
} from './desktop-manifest.ts';
export type {
  UpdaterArtifact,
  DesktopSelfUpdateFacts,
  DesktopPlatformFragment,
  UpdaterEntry,
  DesktopDownload,
  DesktopPlatformManifest,
  ReleaseManifest,
  BuildPlatformFragmentOptions,
  MergeReleaseManifestOptions
} from './desktop-manifest.ts';
export {
  ANDROID_GAME_SIGNERS,
  androidNonManagedPayloadDigest,
  androidAppVersionCode,
  androidAppKey,
  interopPackageKey,
  androidManagedPayloadKey,
  androidManagedPayloadChunkIndexKey,
  buildAndroidFragment
} from './android-manifest.ts';
export type {
  AndroidLoader,
  AndroidAdaptations,
  AndroidReleaseFacts,
  AndroidPlatformFragment,
  AndroidDownloadRelease,
  AndroidPlatformManifest,
  AndroidCarriedRelease,
  AndroidNonManagedPayloadDigestOptions,
  ManagedPayloadChunkIndexFacts,
  AndroidAdaptationFacts,
  BuildAndroidFragmentOptions,
  AndroidCarriedReleaseOptions
} from './android-manifest.ts';

export type PlatformFragment =
  | DesktopPlatformFragment
  | AndroidPlatformFragment;

export type PlatformManifest =
  | DesktopPlatformManifest
  | AndroidPlatformManifest;

export interface FinalizeCandidateFragmentOptions {
  baseUrl: string;
  selfUpdatable: boolean;
}

export interface BuildPlatformManifestOptions {
  version: ProductVersion;
  fragment: PlatformFragment;
  mirror?: MirrorRecord | null;
  existing?: PlatformManifest | null;
  now?: Date;
}

export interface BuildLatestManifestOptions {
  version: ProductVersion;
  fragments: readonly PlatformFragment[];
  mirrors?: Partial<Record<string, MirrorRecord>>;
  existingLatest?: ReleaseManifest | null;
  now?: Date;
}

export function mirrorArtifact(fragment: PlatformFragment): ReleaseArtifact {
  return fragment.kind === 'android-app' ? fragment.app : fragment.installer;
}

export function mirrorFileName(fragment: PlatformFragment): string {
  return installerFileName(mirrorArtifact(fragment).url);
}

// SharedReleaseFixturesTest reads this declaration from manifest.ts to check the App certificate (ADR 0009).
export const ANDROID_RELEASE_SIGNER_SHA256 =
  '0d53bd4d2011c3e3181eb291c2154a0162f5dd9f4c4330b7bbc3728840851ce9';

export function androidCarriedRelease(
  options: AndroidCarriedReleaseOptions
): AndroidCarriedRelease {
  return android.carriedRelease(options, ANDROID_RELEASE_SIGNER_SHA256);
}

export function managedPayloads(
  fragment: PlatformFragment
): ManagedPayloadTarget[] {
  return releasePlatformByKey(fragment.platform).kind === 'android'
    ? android.managedPayloads(fragment as AndroidPlatformFragment)
    : desktop.managedPayloads(fragment as DesktopPlatformFragment);
}

export function fragmentArtifacts(
  fragment: PlatformFragment
): ReleaseArtifact[] {
  return releasePlatformByKey(fragment.platform).kind === 'android'
    ? android.fragmentArtifacts(fragment as AndroidPlatformFragment)
    : desktop.fragmentArtifacts(fragment as DesktopPlatformFragment);
}

function validateFragmentWithPrefix<F extends PlatformFragment>(
  fragment: F,
  version: ProductVersion,
  platform: string,
  buildId?: CandidateBuildId
): F {
  if (releasePlatformByKey(platform).kind === 'android')
    android.validateAndroidFragment(
      fragment as AndroidPlatformFragment,
      version,
      platform,
      buildId
    );
  else
    desktop.validateDesktopFragment(
      fragment as DesktopPlatformFragment,
      version,
      platform,
      buildId
    );
  return fragment;
}

export function validatePlatformFragment<F extends PlatformFragment>(
  fragment: F,
  version: ProductVersion,
  platform: string
): F {
  return validateFragmentWithPrefix(fragment, version, platform);
}

export function validateCandidateFragment<F extends PlatformFragment>(
  fragment: F,
  version: ProductVersion,
  buildId: CandidateBuildId,
  platform: string
): F {
  return validateFragmentWithPrefix(
    fragment,
    version,
    platform,
    assertBuildId(buildId)
  );
}

export function finalizeCandidateFragment<F extends PlatformFragment>(
  candidate: F,
  { baseUrl, selfUpdatable }: FinalizeCandidateFragmentOptions
): F {
  const origin = assertReleaseOrigin(baseUrl);
  const version = assertProductVersion(candidate.version);
  const buildId = candidateBuildId(candidate.gitCommit);
  validateCandidateFragment(candidate, version, buildId, candidate.platform);
  const candidateOriginPrefix = `${origin}/${candidatePrefix(version, buildId)}/`;
  const finalOriginPrefix = `${origin}/${version}/`;
  const rewriteUrl = (url: string): string => {
    if (!url.startsWith(candidateOriginPrefix))
      throw new Error(`Candidate artifact URL is outside its build: ${url}`);
    return `${finalOriginPrefix}${url.slice(candidateOriginPrefix.length)}`;
  };
  const rewriteManaged = (
    payload: ManagedPayloadDownload
  ): ManagedPayloadDownload => ({
    ...payload,
    url: rewriteUrl(payload.url),
    ...(payload.chunkIndex === undefined
      ? {}
      : {
          chunkIndex: {
            ...payload.chunkIndex,
            url: rewriteUrl(payload.chunkIndex.url)
          }
        })
  });
  const rewrite = { rewriteUrl, rewriteManaged, selfUpdatable };
  const finalized =
    candidate.kind === 'android-app'
      ? android.finalizeFragment(candidate, rewrite)
      : desktop.finalizeFragment(candidate, rewrite);
  return validatePlatformFragment(finalized, version, candidate.platform) as F;
}

export function validatePlatformManifest<M extends PlatformManifest>(
  manifest: M,
  platform: string
): M {
  if (releasePlatformByKey(platform).kind === 'android')
    android.validateAndroidPlatformManifest(
      manifest as AndroidPlatformManifest,
      platform
    );
  else
    desktop.validateDesktopPlatformManifest(
      manifest as DesktopPlatformManifest,
      platform
    );
  return manifest;
}

export function buildPlatformManifest({
  version,
  fragment,
  mirror = null,
  existing = null,
  now = new Date()
}: BuildPlatformManifestOptions): PlatformManifest {
  assertProductVersion(version);
  const platform = fragment?.platform;
  if (!RELEASE_PLATFORM_KEYS.includes(platform))
    throw new Error(`Unknown release platform fragment: ${platform}`);
  validatePlatformFragment(fragment, version, platform);
  if (existing) {
    validatePlatformManifest(existing, platform);
    if (compareProductVersions(version, existing.version) < 0)
      throw new Error(
        `Refusing ${platform} release rollback from ${existing.version} to ${version}`
      );
  }
  const reuse = existing?.version === version;
  // Once published, the manifest's own mirror address is authoritative; a
  // record can only confirm it, never replace it.
  const publishedMirror = reuse
    ? existing.downloads[platform].mainlandUrl
    : undefined;
  const mainlandUrl = mirror
    ? validateMirrorRecord(mirror, version, platform, mirrorFileName(fragment))
        .url
    : publishedMirror;
  const manifest: PlatformManifest = {
    version,
    gitCommit: fragment.gitCommit,
    notes: reuse ? existing.notes : `Release ${version}`,
    pub_date: reuse ? existing.pub_date : now.toISOString(),
    ...(releasePlatformByKey(platform).kind === 'android'
      ? android.manifestEntries(
          fragment as AndroidPlatformFragment,
          mainlandUrl
        )
      : desktop.manifestEntries(
          fragment as DesktopPlatformFragment,
          mainlandUrl
        ))
  };
  if (reuse) {
    for (const field of ['gitCommit', 'platforms', 'downloads'] as const) {
      if (!isDeepStrictEqual(existing[field], manifest[field]))
        throw new Error(
          `Published ${version} ${platform} ${field} differs; publish a new product version`
        );
    }
  }
  return manifest;
}

export function buildLatestManifest({
  version,
  fragments,
  mirrors = {},
  existingLatest,
  now = new Date()
}: BuildLatestManifestOptions): ReleaseManifest {
  assertProductVersion(version);
  if (
    !Array.isArray(fragments) ||
    fragments.length !== LOCKSTEP_PLATFORM_KEYS.length
  )
    throw new Error(`Release ${version} requires every lockstep platform`);
  const platformManifests = fragments.map((fragment) =>
    buildPlatformManifest({
      version,
      fragment,
      mirror: mirrors[fragment?.platform] ?? null,
      now
    })
  );
  return desktop.mergeReleaseManifest({ platformManifests, existingLatest });
}
