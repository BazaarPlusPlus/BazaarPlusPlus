import path from 'node:path';
import { isDeepStrictEqual } from 'node:util';
import { assertProductVersion, compareProductVersions } from './product.ts';
import type { ProductVersion } from './product.ts';
import {
  LOCKSTEP_PLATFORM_KEYS,
  RELEASE_PLATFORMS
} from './release-platforms.ts';
import type { ReleasePlatformKey } from './release-platforms.ts';
import type {
  DesktopGameRelease,
  ManagedPayloadDownload
} from './downloads.ts';
import type { ArtifactManifest, ArtifactRecord } from './artifact-manifest.ts';
import type { PlatformManifest } from './manifest.ts';
import type { FragmentRewrite } from './manifest-core.ts';
import {
  SHA256,
  GIT_COMMIT,
  RELEASE_BASE_PATH,
  assertRecord,
  positiveInteger,
  assertManagedPayload,
  assertReleaseOrigin,
  releasePrefix,
  assertBuildId,
  candidateBuildId,
  candidateKey,
  assertMirrorUrl,
  managedPayloadKey,
  managedPayloadChunkIndexKey,
  managedChunksBaseUrl
} from './manifest-core.ts';
import type { ReleaseArtifact, CandidateBuildId } from './manifest-core.ts';

export interface UpdaterArtifact extends ReleaseArtifact {
  signature: string;
}

export type DesktopSelfUpdateFacts = {
  managedPayload: ManagedPayloadDownload;
  selfUpdatable: boolean;
  historyDatabaseUserVersion: number;
  nonManagedPayloadDigest: string;
};

/** Fragments uploaded before desktop game compatibility was tracked may omit `game`. */
export interface DesktopPlatformFragment extends DesktopSelfUpdateFacts {
  schemaVersion: 1;
  kind?: undefined;
  version: ProductVersion;
  platform: ReleasePlatformKey;
  gitCommit: string;
  installer: ReleaseArtifact;
  updater: UpdaterArtifact;
  signatureFile: ReleaseArtifact;
  app?: undefined;
  interop?: undefined;
  game?: DesktopGameRelease;
  loader?: undefined;
}

export interface UpdaterEntry {
  url: string;
  signature: string;
}

export interface DesktopDownload
  extends ReleaseArtifact, DesktopSelfUpdateFacts {
  mainlandUrl?: string;
  game?: DesktopGameRelease;
  apk?: undefined;
  app?: undefined;
}

export interface DesktopPlatformManifest {
  version: ProductVersion;
  gitCommit: string;
  notes: string;
  pub_date: string;
  platforms: Record<string, UpdaterEntry>;
  downloads: Record<string, DesktopDownload>;
}

export interface ReleaseManifest {
  version: ProductVersion;
  gitCommit?: string;
  gitCommits?: Record<string, string>;
  notes: string;
  pub_date: string;
  platforms: Record<string, UpdaterEntry>;
  downloads: Record<string, DesktopDownload>;
}

type ArtifactManifestFacts = Omit<
  ArtifactManifest,
  'schemaVersion' | 'payloadBuild' | 'builtAt'
>;

export interface BuildPlatformFragmentOptions {
  manifest: ArtifactManifestFacts;
  baseUrl: string;
  selfUpdatable: boolean;
  game: DesktopGameRelease;
  buildId?: CandidateBuildId;
}

export interface MergeReleaseManifestOptions {
  platformManifests: readonly PlatformManifest[] | null | undefined;
  existingLatest: ReleaseManifest | null | undefined;
}

export function releaseManifestPlatformCommit(
  manifest: ReleaseManifest,
  platform: string
): string | undefined {
  return manifest.gitCommit ?? manifest.gitCommits?.[platform];
}

function assertDesktopGame(
  game: DesktopGameRelease,
  description: string
): DesktopGameRelease {
  if (
    typeof game?.gameVersion !== 'string' ||
    !game.gameVersion ||
    !SHA256.test(game.managedSha256 ?? '')
  )
    throw new Error(`Invalid ${description} game`);
  return game;
}

const DESKTOP_SELF_UPDATE_FIELDS: readonly (keyof DesktopSelfUpdateFacts)[] =
  Object.freeze([
    'managedPayload',
    'selfUpdatable',
    'historyDatabaseUserVersion',
    'nonManagedPayloadDigest'
  ]);

function assertSelfUpdateFacts(
  release: DesktopSelfUpdateFacts,
  version: ProductVersion,
  platform: string,
  buildId?: CandidateBuildId
): void {
  if (
    typeof release.selfUpdatable !== 'boolean' ||
    !positiveInteger(release.historyDatabaseUserVersion) ||
    !SHA256.test(release.nonManagedPayloadDigest ?? '')
  )
    throw new Error(`Invalid ${platform} self-update facts for ${version}`);
  const expectedManagedKey =
    buildId === undefined
      ? managedPayloadKey(version, platform)
      : candidateKey(version, buildId, managedPayloadKey(version, platform));
  const expectedChunkIndexKey =
    buildId === undefined
      ? managedPayloadChunkIndexKey(version, platform)
      : candidateKey(
          version,
          buildId,
          managedPayloadChunkIndexKey(version, platform)
        );
  assertManagedPayload(
    release.managedPayload,
    version,
    platform,
    expectedChunkIndexKey,
    buildId
  );
  if (
    new URL(release.managedPayload.url).pathname !==
    `${RELEASE_BASE_PATH}/${expectedManagedKey}`
  )
    throw new Error(
      `Unexpected Managed Payload URL: ${release.managedPayload.url}`
    );
}

export function buildPlatformFragment({
  manifest,
  baseUrl,
  selfUpdatable,
  game,
  buildId
}: BuildPlatformFragmentOptions): DesktopPlatformFragment {
  const version = assertProductVersion(manifest.appVersion);
  const definition = RELEASE_PLATFORMS.find(
    (platform) =>
      platform.key === manifest.releasePlatformKey &&
      platform.buildPlatform === manifest.buildPlatform
  );
  if (
    !definition ||
    definition.kind !== 'tauri' ||
    manifest.dirty ||
    !GIT_COMMIT.test(manifest.gitCommit ?? '')
  )
    throw new Error(
      'Platform fragment requires a clean, identified product build'
    );
  if (
    buildId !== undefined &&
    assertBuildId(buildId) !== candidateBuildId(manifest.gitCommit)
  )
    throw new Error(
      `Candidate build id ${buildId} does not match commit ${manifest.gitCommit}`
    );
  const origin = assertReleaseOrigin(baseUrl);
  const prefix = releasePrefix(version, buildId);
  const record = (
    artifact: ArtifactRecord,
    category: string
  ): ReleaseArtifact => ({
    url: `${origin}/${prefix}/${definition.key}/${category}/${encodeURIComponent(path.basename(artifact.path))}`,
    size: artifact.size,
    sha256: artifact.sha256
  });
  const managedKey =
    buildId === undefined
      ? managedPayloadKey(version, definition.key)
      : candidateKey(
          version,
          buildId,
          managedPayloadKey(version, definition.key)
        );
  const chunkIndexKey =
    buildId === undefined
      ? managedPayloadChunkIndexKey(version, definition.key)
      : candidateKey(
          version,
          buildId,
          managedPayloadChunkIndexKey(version, definition.key)
        );
  const fragment: DesktopPlatformFragment = {
    schemaVersion: 1,
    version,
    platform: definition.key,
    gitCommit: manifest.gitCommit,
    installer: record(manifest.installer, 'installer'),
    updater: {
      ...record(manifest.updater, 'updater'),
      signature: manifest.signature.content.trim()
    },
    signatureFile: record(manifest.signature, 'updater'),
    game: {
      gameVersion: game?.gameVersion,
      managedSha256: game?.managedSha256
    },
    managedPayload: {
      url: `${origin}/${managedKey}`,
      size: manifest.managedPayload?.size,
      sha256: manifest.managedPayload?.sha256,
      signature: manifest.managedPayload?.signature?.trim(),
      ...(manifest.managedPayload?.chunkIndex === undefined
        ? {}
        : {
            chunkIndex: {
              url: `${origin}/${chunkIndexKey}`,
              size: manifest.managedPayload.chunkIndex.size,
              sha256: manifest.managedPayload.chunkIndex.sha256,
              signature: manifest.managedPayload.chunkIndex.signature.trim(),
              chunksBaseUrl: managedChunksBaseUrl(origin)
            }
          })
    },
    selfUpdatable,
    historyDatabaseUserVersion: manifest.historyDatabaseUserVersion,
    nonManagedPayloadDigest: manifest.nonManagedPayloadDigest
  };
  return validateDesktopFragment(fragment, version, definition.key, buildId);
}

function assertDesktopArtifactPath(
  url: string,
  prefix: string,
  platform: string,
  category: string
): void {
  if (
    !new URL(url).pathname.startsWith(
      `${RELEASE_BASE_PATH}/${prefix}/${platform}/${category}/`
    )
  )
    throw new Error(`Artifact URL is outside its release: ${url}`);
}

export function validateDesktopFragment(
  fragment: DesktopPlatformFragment,
  version: ProductVersion,
  platform: string,
  buildId?: CandidateBuildId
): DesktopPlatformFragment {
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
  assertSelfUpdateFacts(fragment, version, platform, buildId);
  const { game } = fragment;
  if (game !== undefined) assertDesktopGame(game, `${platform} ${version}`);
  assertRecord(fragment.installer, 'installer');
  assertRecord(fragment.updater, 'updater');
  assertRecord(fragment.signatureFile, 'signature');
  if (
    typeof fragment.updater.signature !== 'string' ||
    !fragment.updater.signature.trim()
  )
    throw new Error(`Missing updater signature: ${platform}`);
  const prefix = releasePrefix(version, buildId);
  for (const [record, category] of [
    [fragment.installer, 'installer'],
    [fragment.updater, 'updater'],
    [fragment.signatureFile, 'updater']
  ] as const) {
    assertDesktopArtifactPath(record.url, prefix, platform, category);
  }
  return fragment;
}

function assertSafeHttps(value: string, description: string): string {
  const url = new URL(value);
  if (url.protocol !== 'https:' || url.username || url.password)
    throw new Error(`Unsafe ${description} URL`);
  return value;
}

export function validateDesktopPlatformManifest(
  manifest: DesktopPlatformManifest,
  platform: string
): DesktopPlatformManifest {
  if (
    !manifest ||
    typeof manifest !== 'object' ||
    !GIT_COMMIT.test(manifest.gitCommit ?? '') ||
    typeof manifest.notes !== 'string' ||
    typeof manifest.pub_date !== 'string' ||
    !isDeepStrictEqual(Object.keys(manifest.platforms ?? {}), [platform]) ||
    !isDeepStrictEqual(Object.keys(manifest.downloads ?? {}), [platform])
  )
    throw new Error(`Invalid ${platform} platform manifest`);
  assertProductVersion(manifest.version);
  const updater = manifest.platforms[platform];
  if (
    typeof updater?.signature !== 'string' ||
    !updater.signature.trim() ||
    typeof updater.url !== 'string'
  )
    throw new Error(`Invalid ${platform} platform manifest updater entry`);
  assertSafeHttps(updater.url, `${platform} updater`);
  const { mainlandUrl, game, ...release } = manifest.downloads[platform];
  const installer: ReleaseArtifact & Partial<DesktopSelfUpdateFacts> = {
    ...release
  };
  for (const field of DESKTOP_SELF_UPDATE_FIELDS) delete installer[field];
  assertRecord(installer, `${platform} installer`);
  assertDesktopArtifactPath(
    installer.url,
    manifest.version,
    platform,
    'installer'
  );
  assertDesktopArtifactPath(updater.url, manifest.version, platform, 'updater');
  assertSelfUpdateFacts(release, manifest.version, platform);
  if (mainlandUrl !== undefined) assertMirrorUrl(mainlandUrl);
  if (game !== undefined)
    assertDesktopGame(game, `${platform} ${manifest.version}`);
  return manifest;
}

// Installers fall back to latest.json, so it cannot advance ahead of any Lockstep Platform (ADR 0003).
export function mergeReleaseManifest({
  platformManifests,
  existingLatest
}: MergeReleaseManifestOptions): ReleaseManifest {
  const byPlatform = new Map(
    (platformManifests ?? []).map((manifest) => [
      Object.keys(manifest?.platforms ?? {})[0],
      manifest
    ])
  );
  const ordered = LOCKSTEP_PLATFORM_KEYS.map((key) => {
    const manifest = byPlatform.get(key);
    if (!manifest)
      throw new Error(
        `Release requires every lockstep platform; missing ${key}`
      );
    return validateDesktopPlatformManifest(
      manifest as DesktopPlatformManifest,
      key
    );
  });
  if (new Set(ordered.map((manifest) => manifest.version)).size !== 1)
    throw new Error('Release platform versions differ');
  const commits = ordered.map((manifest) => manifest.gitCommit);
  const sameCommit = new Set(commits).size === 1;
  const version = ordered[0].version;
  if (
    existingLatest &&
    compareProductVersions(version, existingLatest.version) < 0
  )
    throw new Error(
      `Refusing release rollback from ${existingLatest.version} to ${version}`
    );
  const reuse = existingLatest?.version === version;
  const newestPubDate = ordered
    .map((manifest) => manifest.pub_date)
    .sort()
    .at(-1);
  if (newestPubDate === undefined)
    throw new Error('Release requires every lockstep platform');
  const latest: ReleaseManifest = {
    version,
    ...(sameCommit
      ? { gitCommit: ordered[0].gitCommit }
      : {
          gitCommits: Object.fromEntries(
            LOCKSTEP_PLATFORM_KEYS.map((key, index) => [
              key,
              ordered[index].gitCommit
            ])
          )
        }),
    notes: reuse ? existingLatest.notes : `Release ${version}`,
    pub_date: reuse ? existingLatest.pub_date : newestPubDate,
    platforms: {},
    downloads: {}
  };
  for (const manifest of ordered) {
    const [key] = Object.keys(manifest.platforms);
    latest.platforms[key] = manifest.platforms[key];
    latest.downloads[key] = manifest.downloads[key];
  }
  if (reuse) {
    for (const field of [
      'gitCommit',
      'gitCommits',
      'platforms',
      'downloads'
    ] as const) {
      if (!isDeepStrictEqual(existingLatest[field], latest[field]))
        throw new Error(
          `Published ${version} ${field} differs; publish a new product version`
        );
    }
  }
  return latest;
}

export function fragmentArtifacts(
  desktop: DesktopPlatformFragment
): ReleaseArtifact[] {
  return [
    desktop.installer,
    desktop.updater,
    desktop.signatureFile,
    desktop.managedPayload,
    ...(desktop.managedPayload.chunkIndex
      ? [desktop.managedPayload.chunkIndex]
      : [])
  ];
}

export function finalizeFragment(
  desktop: DesktopPlatformFragment,
  { rewriteUrl, rewriteManaged, selfUpdatable }: FragmentRewrite
): DesktopPlatformFragment {
  return {
    ...desktop,
    installer: { ...desktop.installer, url: rewriteUrl(desktop.installer.url) },
    updater: { ...desktop.updater, url: rewriteUrl(desktop.updater.url) },
    signatureFile: {
      ...desktop.signatureFile,
      url: rewriteUrl(desktop.signatureFile.url)
    },
    managedPayload: rewriteManaged(desktop.managedPayload),
    selfUpdatable
  };
}

// Tauri accepts a static manifest with just the current platform's key.
export function manifestEntries(
  desktop: DesktopPlatformFragment,
  mainlandUrl: string | undefined
): Pick<DesktopPlatformManifest, 'platforms' | 'downloads'> {
  const platform = desktop.platform;
  return {
    platforms: {
      [platform]: {
        url: desktop.updater.url,
        signature: desktop.updater.signature
      }
    },
    downloads: {
      [platform]: {
        ...desktop.installer,
        ...(mainlandUrl === undefined ? {} : { mainlandUrl }),
        ...(desktop.game === undefined ? {} : { game: desktop.game }),
        ...(Object.fromEntries(
          DESKTOP_SELF_UPDATE_FIELDS.map((field) => [field, desktop[field]])
        ) as DesktopSelfUpdateFacts)
      }
    }
  };
}
