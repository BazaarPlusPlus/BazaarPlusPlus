import { toHex } from '../bundle/hex';
import { type OpenedBundle, openBundle } from '../bundle/open';
import { BUNDLE_CONTENT_TYPE, BUNDLE_VERSION } from '../bundle/prefix';
import type { Env } from '../env';
import { apiError, HttpError, invalidBundle } from '../errors';
import { clientRateLimitKey } from '../http/request';
import type { BundleReceipt } from '../http/schemas';
import {
  MAX_BUNDLE_BYTES,
  MAX_BUNDLE_FUTURE_SKEW_MS,
  R2_RETENTION_MS
} from '../limits';
import {
  contractVersion,
  integrityHeader,
  logError,
  logEvent
} from '../observability';
import {
  type CommitOutcome,
  commitBundle,
  conflictError,
  inspectExistingBundle
} from './bundle-commit';
import {
  enqueueApprovedBundleNotifications,
  verifyOptionalUploadSession
} from './ghost-push-gate';
import { isPollTokenPrefix } from './ghost-poll';
import { parseBearerToken } from './ghost-session';

function parseContentDigest(value: string | null): string {
  const match = /^sha-256=:([A-Za-z0-9+/]{43}=):$/.exec(value ?? '');
  if (match === null) {
    throw apiError(
      'invalid_content_digest',
      'Content-Digest must contain exactly one sha-256 value'
    );
  }
  try {
    const binary = atob(match[1]);
    if (binary.length !== 32) throw new Error('wrong digest length');
    return toHex(
      Uint8Array.from(binary, (character) => character.charCodeAt(0))
    );
  } catch {
    throw apiError('invalid_content_digest', 'Content-Digest is invalid');
  }
}

function parseContentLength(value: string | null): number {
  if (value === null) {
    throw apiError('content_length_required', 'Content-Length is required');
  }
  if (!/^[1-9][0-9]*$/.test(value)) {
    throw apiError('invalid_content_length', 'Content-Length is invalid');
  }
  const length = Number(value);
  if (!Number.isSafeInteger(length)) {
    throw apiError('invalid_content_length', 'Content-Length is invalid');
  }
  if (length >= MAX_BUNDLE_BYTES + 1) {
    throw apiError('bundle_too_large', 'Bundle reaches the 8 MiB limit');
  }
  return length;
}

async function validateExistingObject(
  env: Env,
  key: string,
  incomingDigest: string,
  incomingBundleId: string
): Promise<number> {
  const object = await env.BUNDLE_BUCKET.get(key);
  if (object === null) {
    throw apiError(
      'storage_unavailable',
      'Conditional R2 conflict object disappeared'
    );
  }
  try {
    const opened = await openBundle(object.body, object.size, null);
    await opened.body.pipeTo(new WritableStream<Uint8Array>());
    const digest = await opened.digest;
    if (
      opened.descriptor.bundleId !== incomingBundleId ||
      digest !== incomingDigest
    ) {
      throw conflictError('bundle_id_conflict');
    }
    return object.uploaded.getTime();
  } catch (error) {
    if (error instanceof HttpError && error.code === 'bundle_id_conflict')
      throw error;
    logError('bundle.orphan.invalid', {
      object_key: key,
      reason: 'existing_object_invalid'
    });
    throw apiError('storage_unavailable', 'Existing Bundle object is invalid');
  }
}

interface ObjectWrite {
  created: boolean;
  storedAtMs: number;
  // When the last body byte reached the R2 stream; null when the body was not streamed.
  bodyReceivedAtMs: number | null;
}

async function putConditionally(
  env: Env,
  opened: OpenedBundle,
  digest: string
): Promise<ObjectWrite> {
  const descriptor = opened.descriptor;
  const attemptId = crypto.randomUUID();
  const fixed = new FixedLengthStream(descriptor.objectBytes);
  let bodyReceivedAtMs = null as number | null;
  const pump = opened.body.pipeTo(fixed.writable).then(() => {
    bodyReceivedAtMs = Date.now();
    return undefined;
  });
  void pump.catch(() => undefined);
  let object: R2Object | null;
  try {
    object = await env.BUNDLE_BUCKET.put(descriptor.objectKey, fixed.readable, {
      onlyIf: { etagDoesNotMatch: '*' },
      httpMetadata: { contentType: BUNDLE_CONTENT_TYPE },
      customMetadata: {
        upload_attempt_id: attemptId,
        bundle_version: String(BUNDLE_VERSION),
        manifest_length: String(descriptor.manifestBytes),
        bundle_sha256: digest
      }
    });
  } catch (putError) {
    await fixed.readable.cancel(putError).catch(() => undefined);
    const pumpError = await pump.then(
      () => null,
      (error: unknown) => error
    );
    if (pumpError instanceof HttpError) {
      const candidate = await env.BUNDLE_BUCKET.head(
        descriptor.objectKey
      ).catch(() => null);
      if (candidate?.customMetadata?.upload_attempt_id === attemptId) {
        await env.BUNDLE_BUCKET.delete(descriptor.objectKey).catch(
          () => undefined
        );
      }
      throw pumpError;
    }
    throw apiError('storage_unavailable', 'R2 Bundle write failed');
  }

  if (object === null) {
    await fixed.readable
      .cancel('conditional R2 conflict')
      .catch(() => undefined);
    await pump.catch(() => undefined);
    const storedAtMs = await validateExistingObject(
      env,
      descriptor.objectKey,
      digest,
      descriptor.bundleId
    );
    return { created: false, storedAtMs, bodyReceivedAtMs: null };
  }

  try {
    await pump;
    await opened.digest;
    return {
      created: true,
      storedAtMs: object.uploaded.getTime(),
      bodyReceivedAtMs
    };
  } catch (error) {
    await env.BUNDLE_BUCKET.delete(descriptor.objectKey).catch(() => undefined);
    if (error instanceof HttpError) throw error;
    throw apiError('storage_unavailable', 'R2 Bundle streaming failed');
  }
}

export async function ingestBundle(
  request: Request,
  env: Env,
  requestId: string
): Promise<{ status: 200 | 201; receipt: BundleReceipt }> {
  let rateLimit: RateLimitOutcome;
  try {
    rateLimit = await env.BUNDLE_UPLOAD_RATE_LIMITER.limit({
      key: clientRateLimitKey(request)
    });
  } catch {
    throw apiError('storage_unavailable', 'Upload rate limiter is unavailable');
  }
  if (!rateLimit.success) {
    throw apiError('rate_limited', 'Bundle upload rate exceeded', {
      headers: { 'Retry-After': '60' }
    });
  }
  const uploadBearer = parseBearerToken(request);
  if (
    uploadBearer.present &&
    uploadBearer.token !== null &&
    isPollTokenPrefix(uploadBearer.token)
  ) {
    throw apiError(
      'unauthorized',
      'Ghost poll tokens cannot be used to upload bundles'
    );
  }
  // Workers advance Date.now() only across I/O, so these timings omit CPU work.
  const startedAt = Date.now();
  if (request.headers.get('Content-Type') !== BUNDLE_CONTENT_TYPE) {
    throw apiError(
      'unsupported_content_type',
      'Bundle content type is unsupported'
    );
  }
  const contentLength = parseContentLength(
    request.headers.get('Content-Length')
  );
  const digest = parseContentDigest(request.headers.get('Content-Digest'));
  if (request.body === null) {
    throw apiError('invalid_content_length', 'Bundle body is missing');
  }
  const opened = await openBundle(request.body, contentLength, digest);
  const manifestReadAt = Date.now();
  const { descriptor } = opened;
  if (descriptor.battles.length === 0) {
    await opened.body.pipeTo(new WritableStream<Uint8Array>());
    await opened.digest;
    throw apiError('run_without_battles', 'Bundle has no Battle projection');
  }
  if (descriptor.createdAtMs < startedAt - R2_RETENTION_MS) {
    await opened.body.pipeTo(new WritableStream<Uint8Array>());
    await opened.digest;
    throw apiError('bundle_too_old', 'Bundle was created outside R2 retention');
  }
  const latest = startedAt + MAX_BUNDLE_FUTURE_SKEW_MS;
  if (descriptor.createdAtMs > latest) {
    await opened.body.cancel('future Bundle').catch(() => undefined);
    throw invalidBundle(
      'bundle_in_future',
      'Bundle creation time is too far in the future'
    );
  }
  if (descriptor.battles.some((battle) => battle.recorded_at_ms > latest)) {
    await opened.body.cancel('future Battle').catch(() => undefined);
    throw invalidBundle(
      'battle_in_future',
      'Battle recording time is too far in the future'
    );
  }
  const session = await verifyOptionalUploadSession(
    request,
    env,
    descriptor.uploaderAccountId,
    startedAt
  );
  const ingestFields = {
    request_id: requestId,
    bundle_id: descriptor.bundleId,
    run_id: descriptor.runId,
    uploader_verified: session.verified,
    integrity_header: integrityHeader(request),
    integrity_verdict: descriptor.environmentIntegrity?.verdict,
    integrity_minisign:
      descriptor.environmentIntegrity?.has_minisign_verification,
    bundler_version: contractVersion(
      request.headers.get('X-BPP-Mod-Version') ?? descriptor.bundlerVersion
    )
  };
  let existing: CommitOutcome | null;
  try {
    existing = await inspectExistingBundle(env.DB, descriptor, digest);
  } catch (error) {
    await opened.body.cancel(error).catch(() => undefined);
    throw apiError('storage_unavailable', 'Bundle index is unavailable');
  }
  const inspectedAt = Date.now();
  if (existing?.kind === 'duplicate') {
    await opened.body.cancel('duplicate Bundle').catch(() => undefined);
    logEvent('bundle.ingest', {
      ...ingestFields,
      outcome: 'duplicate'
    });
    return { status: 200, receipt: existing.receipt };
  }
  if (existing?.kind === 'conflict') {
    const error = conflictError(existing.reason);
    await opened.body.cancel(error).catch(() => undefined);
    logEvent('bundle.ingest', {
      ...ingestFields,
      outcome: 'conflict',
      conflict_reason: existing.reason
    });
    throw error;
  }

  const objectWrite = await putConditionally(env, opened, digest);
  const now = Date.now();
  let outcome: CommitOutcome;
  try {
    outcome = await commitBundle(
      env.DB,
      descriptor,
      digest,
      {
        availableAtMs: now,
        storedAtMs: objectWrite.storedAtMs
      },
      session.verified
    );
  } catch (error) {
    if (error instanceof HttpError && error.status === 503) {
      logError('bundle.ingest.orphan', {
        request_id: requestId,
        bundle_id: descriptor.bundleId,
        object_key: descriptor.objectKey,
        bundler_version: contractVersion(
          request.headers.get('X-BPP-Mod-Version') ?? descriptor.bundlerVersion
        )
      });
    }
    throw error;
  }
  const committedAt = Date.now();
  if (outcome.kind === 'duplicate') {
    logEvent('bundle.ingest', {
      ...ingestFields,
      outcome: 'duplicate'
    });
    return { status: 200, receipt: outcome.receipt };
  }
  if (outcome.kind === 'conflict') {
    if (objectWrite.created) {
      await env.BUNDLE_BUCKET.delete(descriptor.objectKey).catch(
        () => undefined
      );
    }
    logEvent('bundle.ingest', {
      ...ingestFields,
      outcome: 'conflict',
      conflict_reason: outcome.reason
    });
    throw conflictError(outcome.reason);
  }

  if (outcome.insertedBattleIds.length > 0) {
    const fields = { request_id: requestId, bundle_id: descriptor.bundleId };
    try {
      if (session.verified) {
        const { cooledDown, ...counts } =
          await enqueueApprovedBundleNotifications(
            env.DB,
            descriptor,
            outcome.insertedBattleIds,
            committedAt
          );
        logEvent('ghost.push.gate', {
          ...fields,
          verified: true,
          ...counts,
          cooled_down: cooledDown
        });
      } else {
        logEvent('ghost.push.gate', {
          ...fields,
          verified: false,
          reason: session.reason
        });
      }
    } catch {
      logError('ghost.push.enqueue_failed', fields);
    }
  }

  logEvent('bundle.ingest', {
    ...ingestFields,
    bytes: descriptor.objectBytes,
    has_screenshot: descriptor.screenshot !== null,
    outcome: 'stored',
    // store_ms covers the remaining body transfer and R2 finishing the PUT.
    manifest_ms: manifestReadAt - startedAt,
    inspect_ms: inspectedAt - manifestReadAt,
    body_ms:
      objectWrite.bodyReceivedAtMs === null
        ? null
        : objectWrite.bodyReceivedAtMs - inspectedAt,
    store_ms: now - inspectedAt,
    commit_ms: committedAt - now,
    total_ms: Date.now() - startedAt
  });
  return { status: 201, receipt: outcome.receipt };
}
