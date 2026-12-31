import fs from 'node:fs';
import crypto from 'node:crypto';
import { readProductVersion } from '../product.ts';
import { putImmutable, putImmutableFile } from '../storage/r2-store.ts';
import {
  ANDROID_RELEASE_SIGNER_SHA256,
  buildAndroidFragment,
  candidateBuildId,
  candidateKey
} from '../manifest.ts';
import {
  uploadManagedChunks,
  verifyAndExtractChunksForUpload
} from '../payload/managed-payload-chunks.ts';
import type { ManagedPayloadChunkRecord } from '../payload/managed-payload-chunks.ts';
import type {
  AndroidPlatformFragment,
  AndroidPlatformManifest,
  ReleaseArtifact
} from '../manifest.ts';
import type { ObjectStore } from '../storage/r2-store.ts';
import { releasePlatform } from '../release-platforms.ts';
import {
  gitStateForRoot,
  installerRoot
} from '../desktop/artifact-manifest.ts';
import type { GitState } from '../desktop/artifact-manifest.ts';
import { readAndroidArtifacts } from './android-release.ts';
import { ANDROID_SOURCES } from '../snapshots/snapshot-lock.ts';
import {
  readPlatformManifest,
  assertVersionNotPromoted,
  objectKey,
  writeCandidate
} from '../storage/candidate-store.ts';

export interface UploadAndroidPlatformOptions {
  workspaceRoot: string;
  baseUrl: string;
  store: ObjectStore;
  gitState?: (rootDir: string) => GitState;
  releaseSignerSha256?: string;
  log?: (line: string) => void;
}

// Android upgrades require the signer to match the already-installed App (ADR 0009).
export async function assertAndroidSigner(
  store: ObjectStore,
  fragment: AndroidPlatformFragment,
  releaseSignerSha256 = ANDROID_RELEASE_SIGNER_SHA256
): Promise<void> {
  const {
    platform,
    app: { signerSha256 }
  } = fragment;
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
  releaseSignerSha256,
  log = () => {}
}: UploadAndroidPlatformOptions): Promise<AndroidPlatformFragment> {
  const version = readProductVersion(workspaceRoot);
  const { manifest, files } = await readAndroidArtifacts(workspaceRoot);
  const checkout = gitState(installerRoot(workspaceRoot));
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
  await assertAndroidSigner(store, fragment, releaseSignerSha256);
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
  await writeCandidate(store, fragment);
  return fragment;
}
