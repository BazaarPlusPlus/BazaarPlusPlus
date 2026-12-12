import crypto from 'node:crypto';
import { isDeepStrictEqual } from 'node:util';
import { assertProductVersion } from './product.ts';
import type { ProductVersion } from './product.ts';
import type { ReleasePlatformKey } from './release-platforms.ts';
import { DOWNLOAD_PLATFORM_KEYS } from './downloads.ts';
import type {
  AndroidAdaptation,
  AndroidAppDownload,
  AndroidGameRelease,
  InteropPackageDownload,
  ManagedPayloadDownload
} from './downloads.ts';
import type { FragmentRewrite } from './manifest-core.ts';
import { ANDROID_SOURCES } from './snapshot-lock.ts';
import type { AndroidSource, LoaderPin } from './snapshot-lock.ts';
import {
  SHA256,
  GIT_COMMIT,
  RELEASE_BASE_PATH,
  assertRecord,
  positiveInteger,
  assertManagedPayload,
  assertReleaseOrigin,
  assertBuildId,
  candidateBuildId,
  candidateKey,
  assertMirrorUrl,
  managedPayloadKey,
  managedPayloadChunkIndexKey,
  managedChunksBaseUrl
} from './manifest-core.ts';
import type { ReleaseArtifact, CandidateBuildId } from './manifest-core.ts';

export type AndroidLoader = Pick<LoaderPin, 'tag' | 'sha256'>;

export type AndroidAdaptations = Record<AndroidSource, AndroidAdaptation>;

// Older Apps and mods read the publisher's adaptation from the top-level fields (ADR 0019).
export type AndroidReleaseFacts = {
  app: AndroidAppDownload;
  managedPayload: ManagedPayloadDownload;
  interop: InteropPackageDownload;
  game: AndroidGameRelease;
  loader: AndroidLoader;
  selfUpdatable: boolean;
  historyDatabaseUserVersion: number;
  nonManagedPayloadDigest: string;
  adaptations?: AndroidAdaptations;
};

export interface AndroidPlatformFragment extends AndroidReleaseFacts {
  schemaVersion: 1;
  kind: 'android-app';
  version: ProductVersion;
  platform: ReleasePlatformKey;
  gitCommit: string;
  adaptations: AndroidAdaptations;
  installer?: undefined;
  updater?: undefined;
  signatureFile?: undefined;
}

export interface AndroidDownloadRelease extends AndroidReleaseFacts {
  mainlandUrl?: string;
  apk?: undefined;
}

export interface AndroidPlatformManifest {
  version: ProductVersion;
  gitCommit: string;
  notes: string;
  pub_date: string;
  platforms?: undefined;
  downloads: Record<string, AndroidDownloadRelease>;
}

export interface AndroidCarriedRelease {
  version: ProductVersion;
  gitCommit: string;
  downloads: Record<string, Omit<AndroidReleaseFacts, 'app'>>;
}

export interface AndroidNonManagedPayloadDigestOptions {
  loader: AndroidLoader;
  nativeLibs?: Record<string, { sha256: string }>;
  updaterSha256: string;
}

export interface ManagedPayloadChunkIndexFacts {
  size: number;
  sha256: string;
  signature: string;
}

export interface AndroidAdaptationFacts {
  game: AndroidGameRelease;
  interop: Omit<InteropPackageDownload, 'url'>;
  managedPayload: Omit<ManagedPayloadDownload, 'url' | 'chunkIndex'> & {
    chunkIndex?: ManagedPayloadChunkIndexFacts;
  };
}

export interface BuildAndroidFragmentOptions {
  version: ProductVersion;
  gitCommit: string;
  baseUrl: string;
  app: Pick<AndroidAppDownload, 'size' | 'sha256' | 'signerSha256'>;
  adaptations: Record<AndroidSource, AndroidAdaptationFacts>;
  loader: AndroidLoader;
  selfUpdatable: boolean;
  historyDatabaseUserVersion: number;
  nonManagedPayloadDigest: string;
  buildId?: CandidateBuildId;
}

export type AndroidCarriedReleaseOptions = Omit<
  BuildAndroidFragmentOptions,
  'app' | 'selfUpdatable'
>;

// The Android App selects an adaptation by the installed game's signer (ADR 0019).
export const ANDROID_GAME_SIGNERS: Readonly<Record<AndroidSource, string>> =
  Object.freeze({
    publisher:
      'f8f508cf8b590e715a2f5bdba78098f03daf988cf828dd61fcbee8aa9b21632a',
    play: 'f093884efa76e15b6375faa0c1ef195f4f5c411719e568e043fd82103c399b72'
  });

// The fragment and the App's assets/bpp-runtime.json must carry the same digest for self-update.
export function androidNonManagedPayloadDigest({
  loader,
  nativeLibs = {},
  updaterSha256
}: AndroidNonManagedPayloadDigestOptions): string {
  if (!SHA256.test(updaterSha256 ?? ''))
    throw new Error('An Android App runtime needs its Updater plugin digest');
  const libs = Object.keys(nativeLibs)
    .sort()
    .map((name) => ({ name, sha256: nativeLibs[name].sha256 }));
  return crypto
    .createHash('sha256')
    .update(
      JSON.stringify({
        loader: { tag: loader.tag, sha256: loader.sha256 },
        nativeLibs: libs,
        updaterSha256
      })
    )
    .digest('hex');
}

// Android uses versionCode to enforce upgrade ordering.
export function androidAppVersionCode(version: ProductVersion): number {
  const [major, minor, patch] = assertProductVersion(version)
    .split('.')
    .map(Number);
  const code = major * 1_000_000 + minor * 1_000 + patch;
  // Use Google Play's versionCode ceiling.
  if (minor > 999 || patch > 999 || code < 1 || code > 2_100_000_000)
    throw new Error(
      `${version} has no Android versionCode (major * 1000000 + minor * 1000 + patch, minor and patch below 1000)`
    );
  return code;
}

const ANDROID_PLATFORM = DOWNLOAD_PLATFORM_KEYS.android;

export function androidAppKey(version: ProductVersion): string {
  assertProductVersion(version);
  return `${version}/${ANDROID_PLATFORM}/app/BazaarPlusPlus_${version}_${ANDROID_PLATFORM}.apk`;
}

export function interopPackageKey(zipSha256: string): string {
  if (!SHA256.test(zipSha256 ?? ''))
    throw new Error(`Invalid Interop Package digest: ${zipSha256}`);
  return `android/interop/${zipSha256}.zip`;
}

const BASE64 =
  /^(?:[A-Za-z0-9+/]{4})+(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$/;

function assertInteropRecord(
  record: InteropPackageDownload,
  description: string
): InteropPackageDownload {
  assertRecord(record, `${description} Interop Package`);
  if (
    !SHA256.test(record.snapshotSha256 ?? '') ||
    typeof record.signature !== 'string' ||
    !BASE64.test(record.signature)
  )
    throw new Error(`Invalid ${description} Interop Package`);
  if (
    new URL(record.url).pathname !==
    `${RELEASE_BASE_PATH}/${interopPackageKey(record.sha256)}`
  )
    throw new Error(`Unexpected Interop Package URL: ${record.url}`);
  return record;
}

function assertAndroidGame(
  game: AndroidGameRelease,
  description: string
): AndroidGameRelease {
  if (
    typeof game?.gameVersion !== 'string' ||
    !game.gameVersion ||
    !positiveInteger(game.versionCode) ||
    !SHA256.test(game.il2cppSha256 ?? '') ||
    !SHA256.test(game.metadataSha256 ?? '')
  )
    throw new Error(`Invalid ${description} game`);
  return game;
}

// The tag must be a plain token because loaderDirectory uses it in a path.
function assertAndroidLoader(
  loader: AndroidLoader,
  description: string
): AndroidLoader {
  if (
    typeof loader?.tag !== 'string' ||
    !/^[A-Za-z0-9][A-Za-z0-9._-]*$/.test(loader.tag) ||
    !SHA256.test(loader.sha256 ?? '')
  )
    throw new Error(`Invalid ${description} loader`);
  return loader;
}

// App 6.2.5 checks only the version's managed/ prefix. Newer Apps require the exact key.
export function androidManagedPayloadKey(
  version: ProductVersion,
  source: AndroidSource
): string {
  return `${version}/${ANDROID_PLATFORM}/managed/${source}/BazaarPlusPlus_${version}_${ANDROID_PLATFORM}-${source}-managed.zip`;
}

export function androidManagedPayloadChunkIndexKey(
  version: ProductVersion,
  source: AndroidSource
): string {
  return `${version}/${ANDROID_PLATFORM}/managed/${source}/BazaarPlusPlus_${version}_${ANDROID_PLATFORM}-${source}-managed.chunks.txt`;
}

export function buildAndroidFragment({
  version,
  gitCommit,
  baseUrl,
  app,
  adaptations: facts,
  loader,
  selfUpdatable,
  historyDatabaseUserVersion,
  nonManagedPayloadDigest,
  buildId
}: BuildAndroidFragmentOptions): AndroidPlatformFragment {
  assertProductVersion(version);
  if (!GIT_COMMIT.test(gitCommit ?? ''))
    throw new Error('Android fragment requires an identified product build');
  if (
    buildId !== undefined &&
    assertBuildId(buildId) !== candidateBuildId(gitCommit)
  )
    throw new Error(
      `Candidate build id ${buildId} does not match commit ${gitCommit}`
    );
  const origin = assertReleaseOrigin(baseUrl);
  const appObjectKey =
    buildId === undefined
      ? androidAppKey(version)
      : candidateKey(version, buildId, androidAppKey(version));
  const adaptation = (source: AndroidSource): AndroidAdaptation => {
    const { game, interop, managedPayload } = facts?.[source] ?? {};
    const interopSha256 = interop?.sha256 ?? '';
    const managedKey =
      buildId === undefined
        ? androidManagedPayloadKey(version, source)
        : candidateKey(
            version,
            buildId,
            androidManagedPayloadKey(version, source)
          );
    const chunkIndexKey =
      buildId === undefined
        ? androidManagedPayloadChunkIndexKey(version, source)
        : candidateKey(
            version,
            buildId,
            androidManagedPayloadChunkIndexKey(version, source)
          );
    return {
      signerSha256: ANDROID_GAME_SIGNERS[source],
      game: {
        gameVersion: game?.gameVersion,
        versionCode: game?.versionCode,
        il2cppSha256: game?.il2cppSha256,
        metadataSha256: game?.metadataSha256
      },
      interop: {
        url: (SHA256.test(interopSha256)
          ? `${origin}/${interopPackageKey(interopSha256)}`
          : undefined) as string,
        size: interop?.size,
        sha256: interop?.sha256,
        snapshotSha256: interop?.snapshotSha256,
        signature: interop?.signature
      },
      managedPayload: {
        url: `${origin}/${managedKey}`,
        size: managedPayload?.size,
        sha256: managedPayload?.sha256,
        signature: managedPayload?.signature?.trim(),
        ...(managedPayload?.chunkIndex === undefined
          ? {}
          : {
              chunkIndex: {
                url: `${origin}/${chunkIndexKey}`,
                size: managedPayload.chunkIndex.size,
                sha256: managedPayload.chunkIndex.sha256,
                signature: managedPayload.chunkIndex.signature.trim(),
                chunksBaseUrl: managedChunksBaseUrl(origin)
              }
            })
      }
    } as AndroidAdaptation;
  };
  const adaptations = Object.fromEntries(
    ANDROID_SOURCES.map((source) => [source, adaptation(source)])
  ) as AndroidAdaptations;
  const { game, interop, managedPayload } = adaptations.publisher;
  const fragment: AndroidPlatformFragment = {
    schemaVersion: 1,
    kind: 'android-app',
    version,
    platform: ANDROID_PLATFORM,
    gitCommit,
    app: {
      url: `${origin}/${appObjectKey}`,
      size: app?.size,
      sha256: app?.sha256,
      versionCode: androidAppVersionCode(version),
      signerSha256: app?.signerSha256
    },
    game: { ...game },
    interop: { ...interop },
    managedPayload: { ...managedPayload },
    loader: { tag: loader?.tag, sha256: loader?.sha256 },
    selfUpdatable,
    historyDatabaseUserVersion,
    nonManagedPayloadDigest,
    adaptations
  };
  return validateAndroidFragment(fragment, version, ANDROID_PLATFORM, buildId);
}

// The App uses its carried manifest when offline. The APK cannot include its own digest.
export function carriedRelease(
  { baseUrl, ...release }: AndroidCarriedReleaseOptions,
  releaseSignerSha256: string
): AndroidCarriedRelease {
  const fragment = buildAndroidFragment({
    ...release,
    baseUrl,
    app: {
      size: 1,
      sha256: '0'.repeat(64),
      signerSha256: releaseSignerSha256
    },
    selfUpdatable: false
  });
  return {
    version: fragment.version,
    gitCommit: fragment.gitCommit,
    downloads: {
      [ANDROID_PLATFORM]: Object.fromEntries(
        ANDROID_RELEASE_FIELDS.filter((field) => field !== 'app').map(
          (field) => [field, fragment[field]]
        )
      ) as Omit<AndroidReleaseFacts, 'app'>
    }
  };
}

const ANDROID_RELEASE_FIELDS: readonly (keyof AndroidReleaseFacts)[] =
  Object.freeze([
    'app',
    'managedPayload',
    'interop',
    'game',
    'loader',
    'selfUpdatable',
    'historyDatabaseUserVersion',
    'nonManagedPayloadDigest',
    'adaptations'
  ]);

function validateAndroidRelease(
  release: AndroidReleaseFacts,
  version: ProductVersion,
  platform: string,
  buildId?: CandidateBuildId
): void {
  const { app, managedPayload } = release;
  if (
    typeof release.selfUpdatable !== 'boolean' ||
    !positiveInteger(release.historyDatabaseUserVersion) ||
    !SHA256.test(release.nonManagedPayloadDigest ?? '')
  )
    throw new Error(`Invalid ${platform} release facts for ${version}`);
  assertAndroidGame(release.game, `${platform} ${version}`);
  assertAndroidLoader(release.loader, `${platform} ${version}`);
  assertRecord(app, `${platform} Android App`);
  if (
    app.versionCode !== androidAppVersionCode(version) ||
    !SHA256.test(app.signerSha256 ?? '')
  )
    throw new Error(`Invalid ${platform} Android App for ${version}`);
  const expectedAppKey =
    buildId === undefined
      ? androidAppKey(version)
      : candidateKey(version, buildId, androidAppKey(version));
  if (new URL(app.url).pathname !== `${RELEASE_BASE_PATH}/${expectedAppKey}`)
    throw new Error(`Unexpected Android App URL: ${app.url}`);
  assertInteropRecord(release.interop, `${platform} ${version}`);
  const { adaptations } = release;
  // A manifest promoted before ADR 0019 has one Managed Payload per version.
  const baseManagedKey = adaptations
    ? androidManagedPayloadKey(version, 'publisher')
    : managedPayloadKey(version, platform);
  const managedKey =
    buildId === undefined
      ? baseManagedKey
      : candidateKey(version, buildId, baseManagedKey);
  const baseChunkIndexKey = adaptations
    ? androidManagedPayloadChunkIndexKey(version, 'publisher')
    : managedPayloadChunkIndexKey(version, platform);
  const managedChunkIndexKey =
    buildId === undefined
      ? baseChunkIndexKey
      : candidateKey(version, buildId, baseChunkIndexKey);
  assertManagedPayload(
    managedPayload,
    version,
    platform,
    managedChunkIndexKey,
    buildId
  );
  if (
    new URL(managedPayload.url).pathname !==
    `${RELEASE_BASE_PATH}/${managedKey}`
  )
    throw new Error(`Unexpected Managed Payload URL: ${managedPayload.url}`);
  if (adaptations === undefined) return;
  if (!isDeepStrictEqual(Object.keys(adaptations), ANDROID_SOURCES))
    throw new Error(
      `${platform} ${version} adaptations must be exactly ${ANDROID_SOURCES.join(', ')}`
    );
  for (const source of ANDROID_SOURCES) {
    const adaptation = adaptations[source];
    const description = `${platform} ${version} ${source}`;
    if (adaptation?.signerSha256 !== ANDROID_GAME_SIGNERS[source])
      throw new Error(`Invalid ${description} game signer`);
    assertAndroidGame(adaptation.game, description);
    assertInteropRecord(adaptation.interop, description);
    const sourceManagedKey =
      buildId === undefined
        ? androidManagedPayloadKey(version, source)
        : candidateKey(
            version,
            buildId,
            androidManagedPayloadKey(version, source)
          );
    const sourceChunkIndexKey =
      buildId === undefined
        ? androidManagedPayloadChunkIndexKey(version, source)
        : candidateKey(
            version,
            buildId,
            androidManagedPayloadChunkIndexKey(version, source)
          );
    assertManagedPayload(
      adaptation.managedPayload,
      version,
      platform,
      sourceChunkIndexKey,
      buildId
    );
    if (
      new URL(adaptation.managedPayload.url).pathname !==
      `${RELEASE_BASE_PATH}/${sourceManagedKey}`
    )
      throw new Error(
        `Unexpected Managed Payload URL: ${adaptation.managedPayload.url}`
      );
  }
  const { game, interop } = adaptations.publisher;
  if (
    !isDeepStrictEqual(release.game, game) ||
    !isDeepStrictEqual(release.interop, interop) ||
    !isDeepStrictEqual(managedPayload, adaptations.publisher.managedPayload)
  )
    throw new Error(
      `${platform} ${version} game, interop and managedPayload must be the publisher adaptation's`
    );
}

export function validateAndroidFragment(
  fragment: AndroidPlatformFragment,
  version: ProductVersion,
  platform: string,
  buildId?: CandidateBuildId
): AndroidPlatformFragment {
  if (fragment?.kind !== 'android-app')
    throw new Error(
      `${platform} platform fragment for ${version} is of kind ${JSON.stringify(fragment?.kind)}, not android-app`
    );
  if (
    fragment.schemaVersion !== 1 ||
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
  if (fragment.adaptations === undefined)
    throw new Error(
      `${platform} platform fragment for ${version} has no adaptations`
    );
  validateAndroidRelease(fragment, version, platform, buildId);
  return fragment;
}

export function validateAndroidPlatformManifest(
  manifest: AndroidPlatformManifest,
  platform: string
): AndroidPlatformManifest {
  if (
    !manifest ||
    typeof manifest !== 'object' ||
    !GIT_COMMIT.test(manifest.gitCommit ?? '') ||
    typeof manifest.notes !== 'string' ||
    typeof manifest.pub_date !== 'string' ||
    manifest.platforms !== undefined ||
    !isDeepStrictEqual(Object.keys(manifest.downloads ?? {}), [platform])
  )
    throw new Error(`Invalid ${platform} platform manifest`);
  assertProductVersion(manifest.version);
  const { mainlandUrl, ...release } = manifest.downloads[platform];
  validateAndroidRelease(release, manifest.version, platform);
  if (mainlandUrl !== undefined) assertMirrorUrl(mainlandUrl);
  return manifest;
}

export function fragmentArtifacts(
  android: AndroidPlatformFragment
): ReleaseArtifact[] {
  const artifacts: ReleaseArtifact[] = [
    android.app,
    ...Object.values(android.adaptations).flatMap(
      ({ interop, managedPayload }) => [
        interop,
        managedPayload,
        ...(managedPayload.chunkIndex ? [managedPayload.chunkIndex] : [])
      ]
    )
  ];
  return artifacts.filter(
    (artifact, index) =>
      artifacts.findIndex(({ url }) => url === artifact.url) === index
  );
}

export function finalizeFragment(
  android: AndroidPlatformFragment,
  { rewriteUrl, rewriteManaged, selfUpdatable }: FragmentRewrite
): AndroidPlatformFragment {
  const adaptations = Object.fromEntries(
    ANDROID_SOURCES.map((source) => [
      source,
      {
        ...android.adaptations[source],
        managedPayload: rewriteManaged(
          android.adaptations[source].managedPayload
        )
      }
    ])
  ) as AndroidAdaptations;
  return {
    ...android,
    app: { ...android.app, url: rewriteUrl(android.app.url) },
    managedPayload: { ...adaptations.publisher.managedPayload },
    selfUpdatable,
    adaptations
  };
}

export function manifestEntries(
  fragment: AndroidPlatformFragment,
  mainlandUrl: string | undefined
): Pick<AndroidPlatformManifest, 'downloads'> {
  const platform = fragment.platform;
  const release = Object.fromEntries(
    ANDROID_RELEASE_FIELDS.map((field) => [field, fragment[field]])
  ) as AndroidReleaseFacts;
  return {
    downloads: {
      [platform]:
        mainlandUrl === undefined ? release : { ...release, mainlandUrl }
    }
  };
}
