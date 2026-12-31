import { toHex } from '../bundle/hex';
import { isZeroUuid, validBundleId, validIdentifier } from '../bundle/manifest';
import type { Env } from '../env';
import { apiError } from '../errors';
import {
  clientRateLimitKey,
  enforceRateLimit,
  oneQueryValue
} from '../http/request';
import type {
  GhostBattleSummary,
  GhostInboxResponse,
  GhostResolveResponse,
  PushRegisterResponse
} from '../http/schemas';
import {
  GHOST_INBOX_DEFAULT_LIMIT,
  GHOST_INBOX_MAX_LIMIT,
  GHOST_LOOKBACK_MS,
  GHOST_PRESIGNED_GET_TTL_SECONDS,
  PUSH_GRANT_TTL_MS,
  R2_RETENTION_MS
} from '../limits';
import { logEvent } from '../observability';
import { createBundleDownloadSigner } from '../presigner';
import { fromBase64Url, sha256Hex, toBase64Url } from './account-crypto';
import {
  readGameAccountClaim,
  readJsonObject,
  requireCodeSecret,
  verifyGameAccountClaim
} from './account-service';
import {
  checkPresentedGhostSession,
  requireAttestation,
  parseBearerToken,
  verifyGhostSessionToken
} from './ghost-session';
import {
  type ApnsEnvironment,
  encryptPushToken,
  generateGrantGeneration,
  generateOpaqueId,
  hmacPushToken,
  readPushTokenSecret
} from './push-crypto';

const APNS_TOKEN_HEX = /^[0-9a-fA-F]{64,256}$/;
const SHA256_HEX = /^[0-9a-f]{64}$/;
const LOCATOR_PATTERN = /^[A-Za-z0-9_-]{22}$/;
const INSTALLATION_ID_MIN = 16;
const INSTALLATION_ID_MAX = 64;
const REVOKE_SECRET_MIN = 32;
const REVOKE_SECRET_MAX = 128;

const encoder = new TextEncoder();
const decoder = new TextDecoder('utf-8', { fatal: true, ignoreBOM: false });

export interface ApprovedGhostNotificationEvent {
  readonly source: string;
  readonly eventKey: string;
  readonly uploaderAccountId: string;
  readonly battleId: string;
  readonly bundleId: string;
}

export type EnqueueGhostNotificationResult =
  | {
      readonly status: 'enqueued';
      readonly seq: number;
      readonly locator: string;
      readonly deliveryState: 'pending' | 'none';
    }
  | { readonly status: 'duplicate' | 'cooled_down' }
  | {
      readonly status: 'rejected';
      readonly reason:
        | 'invalid_event'
        | 'zero_uploader'
        | 'missing_summary'
        | 'self_battle'
        | 'expired';
    };

async function accountHash(accountId: string): Promise<string> {
  const bytes = new Uint8Array(
    await crypto.subtle.digest('SHA-256', encoder.encode(accountId))
  );
  return toHex(bytes.subarray(0, 8));
}

export function requirePushTokenSecret(env: Env): string {
  const secret = readPushTokenSecret(env.PUSH_TOKEN_SECRET);
  if (secret === null) {
    throw apiError(
      'internal_error',
      'Push token encryption secret is not configured'
    );
  }
  return secret;
}

export function resolvePushDeployment(env: Env): {
  readonly environment: ApnsEnvironment;
  readonly topic: string;
} {
  const environment = env.APNS_ENVIRONMENT;
  if (environment !== 'sandbox' && environment !== 'production') {
    throw apiError(
      'internal_error',
      'APNs environment configuration is invalid'
    );
  }
  const topic = env.APNS_TOPIC?.trim() ?? '';
  if (topic.length === 0 || topic.length > 128 || /\s/.test(topic)) {
    throw apiError('internal_error', 'APNs topic configuration is invalid');
  }
  return { environment, topic };
}

async function requireGhostSession(
  request: Request,
  env: Env,
  nowMs: number
): Promise<string> {
  const bearer = parseBearerToken(request);
  if (!bearer.present || bearer.token === null) {
    throw apiError('unauthorized', 'A valid Ghost session token is required');
  }
  const secret = requireCodeSecret(env);
  const verified = await verifyGhostSessionToken(secret, bearer.token, nowMs);
  if (verified === null) {
    throw apiError('unauthorized', 'A valid Ghost session token is required');
  }
  requireAttestation(env, verified);
  return verified.gameAccountId;
}

function readInstallationId(body: Record<string, unknown>): string {
  const value = body.installation_id;
  if (typeof value !== 'string') {
    throw apiError('invalid_body', 'installation_id must be a string', {
      details: { field: 'installation_id' }
    });
  }
  const trimmed = value.trim();
  if (
    trimmed.length < INSTALLATION_ID_MIN ||
    trimmed.length > INSTALLATION_ID_MAX ||
    !validIdentifier(trimmed)
  ) {
    throw apiError('invalid_body', 'installation_id is invalid', {
      details: { field: 'installation_id' }
    });
  }
  return trimmed;
}

function readApnsToken(body: Record<string, unknown>): string {
  const value = body.apns_token;
  if (typeof value !== 'string') {
    throw apiError('invalid_body', 'apns_token must be a string', {
      details: { field: 'apns_token' }
    });
  }
  const trimmed = value.trim();
  if (trimmed.length % 2 !== 0 || !APNS_TOKEN_HEX.test(trimmed)) {
    throw apiError('invalid_body', 'apns_token is invalid', {
      details: { field: 'apns_token' }
    });
  }
  return trimmed.toLowerCase();
}

function readRevokeHash(body: Record<string, unknown>): string {
  const value = body.revoke_hash;
  if (typeof value !== 'string' || !SHA256_HEX.test(value)) {
    throw apiError('invalid_body', 'revoke_hash is invalid', {
      details: { field: 'revoke_hash' }
    });
  }
  return value;
}

function readOptionalReplace(body: Record<string, unknown>): boolean {
  if (body.replace === undefined) return false;
  if (typeof body.replace !== 'boolean') {
    throw apiError('invalid_body', 'replace must be a boolean', {
      details: { field: 'replace' }
    });
  }
  return body.replace;
}

async function encodeInboxCursor(
  accountId: string,
  seq: number
): Promise<string> {
  const hash = await accountHash(accountId);
  return toBase64Url(encoder.encode(`v1:${hash}:${seq}`));
}

async function decodeInboxCursor(
  raw: string,
  accountId: string
): Promise<number> {
  if (raw.length === 0 || raw.length > 128) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  const bytes = fromBase64Url(raw);
  if (bytes === null || toBase64Url(bytes) !== raw) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  let text: string;
  try {
    text = decoder.decode(bytes);
  } catch {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  const match = /^v1:([0-9a-f]{16}):([1-9][0-9]*)$/.exec(text);
  if (match === null) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  const seq = Number(match[2]);
  if (!Number.isSafeInteger(seq)) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  const expectedHash = await accountHash(accountId);
  if (match[1] !== expectedHash) {
    throw apiError(
      'account_mismatch',
      'Inbox cursor does not belong to the authenticated account'
    );
  }
  return seq;
}

interface ExistingGrantRow {
  account_id: string;
  installation_id: string | null;
  token_cipher: string | null;
  registration_version: number;
  generation: string;
  expires_at_ms: number;
}

export async function registerPushGrant(
  request: Request,
  env: Env,
  requestId: string
): Promise<PushRegisterResponse> {
  await enforceRateLimit(env.PUSH_RATE_LIMITER, clientRateLimitKey(request));
  const tokenSecret = requirePushTokenSecret(env);
  const { environment, topic } = resolvePushDeployment(env);
  await checkPresentedGhostSession(request, env);
  const body = await readJsonObject(request);
  const claim = readGameAccountClaim(body);
  const installationId = readInstallationId(body);
  const apnsToken = readApnsToken(body);
  const revokeHash = readRevokeHash(body);
  const replace = readOptionalReplace(body);

  const official = await verifyGameAccountClaim(claim);
  if (isZeroUuid(official.id)) {
    throw apiError('invalid_body', 'game_account_id is invalid', {
      details: { field: 'game_account_id' }
    });
  }

  const now = Date.now();
  const expiresAtMs = now + PUSH_GRANT_TTL_MS;
  const [tokenHmac, tokenCipher] = await Promise.all([
    hmacPushToken(tokenSecret, environment, topic, apnsToken),
    encryptPushToken(tokenSecret, official.id, environment, topic, apnsToken)
  ]);

  let current: ExistingGrantRow | null;
  let collidingRows: Array<{ account_id: string; expires_at_ms: number }>;
  try {
    const [currentRow, collidingResult] = await Promise.all([
      env.DB.prepare(
        `SELECT account_id, installation_id, token_cipher, registration_version, generation, expires_at_ms
         FROM push_grants
         WHERE account_id = ?1`
      )
        .bind(official.id)
        .first<ExistingGrantRow>(),
      env.DB.prepare(
        `SELECT account_id, expires_at_ms
         FROM push_grants
         WHERE account_id != ?1
           AND (installation_id = ?2 OR token_hmac = ?3)`
      )
        .bind(official.id, installationId, tokenHmac)
        .all<{ account_id: string; expires_at_ms: number }>()
    ]);
    current = currentRow;
    collidingRows = collidingResult.results;
  } catch {
    throw apiError('storage_unavailable', 'Push grant storage is unavailable');
  }

  if (collidingRows.some((row) => row.expires_at_ms > now)) {
    throw apiError(
      'push_device_conflict',
      'Installation or push token is actively registered to another account'
    );
  }

  const hasActiveGrant =
    current !== null &&
    current.token_cipher !== null &&
    current.expires_at_ms > now;
  const sameInstallation =
    current !== null &&
    hasActiveGrant &&
    current.installation_id === installationId;

  if (hasActiveGrant && !sameInstallation && !replace) {
    throw apiError(
      'push_device_conflict',
      'Another active installation is already registered for this account'
    );
  }

  const generation =
    sameInstallation && current !== null
      ? current.generation
      : generateGrantGeneration();
  const registrationVersion =
    current === null ? 1 : current.registration_version + 1;

  const statements: D1PreparedStatement[] = [];
  if (collidingRows.length > 0) {
    statements.push(
      env.DB.prepare(
        `UPDATE push_grants
         SET installation_id = NULL, token_hmac = NULL, token_cipher = NULL, revoke_hash = NULL
         WHERE account_id != ?1
           AND (installation_id = ?2 OR token_hmac = ?3)
           AND expires_at_ms <= ?4`
      ).bind(official.id, installationId, tokenHmac, now)
    );
  }

  let grantWriteIndex = statements.length;
  if (current === null) {
    statements.push(
      env.DB.prepare(
        `INSERT INTO push_grants (
           account_id, installation_id, token_hmac, token_cipher,
           registration_version, registered_at_ms, generation, expires_at_ms, revoke_hash
         ) VALUES (?1, ?2, ?3, ?4, 1, ?5, ?6, ?7, ?8)`
      ).bind(
        official.id,
        installationId,
        tokenHmac,
        tokenCipher,
        now,
        generation,
        expiresAtMs,
        revokeHash
      )
    );
  } else {
    grantWriteIndex = statements.length;
    statements.push(
      env.DB.prepare(
        `UPDATE push_grants
         SET installation_id = ?2,
             token_hmac = ?3,
             token_cipher = ?4,
             registration_version = ?5,
             registered_at_ms = ?6,
             generation = ?7,
             expires_at_ms = ?8,
             revoke_hash = ?9
         WHERE account_id = ?1
           AND registration_version = ?10`
      ).bind(
        official.id,
        installationId,
        tokenHmac,
        tokenCipher,
        registrationVersion,
        now,
        generation,
        expiresAtMs,
        revokeHash,
        current.registration_version
      )
    );
    if (hasActiveGrant && !sameInstallation) {
      // Only skip prior generation pushes if our grant UPDATE actually won the CAS
      // (both new registration_version and unique new generation match).
      statements.push(
        env.DB.prepare(
          `UPDATE ghost_inbox
           SET delivery_state = 'skipped', due_at_ms = NULL
           WHERE receiver_account_id = ?1
             AND grant_generation = ?2
             AND delivery_state = 'pending'
             AND EXISTS (
               SELECT 1 FROM push_grants
               WHERE account_id = ?1
                 AND registration_version = ?3
                 AND generation = ?4
             )`
        ).bind(official.id, current.generation, registrationVersion, generation)
      );
    }
  }

  let results: D1Result[];
  try {
    results = await env.DB.batch(statements);
  } catch (error) {
    if (
      error instanceof Error &&
      /UNIQUE constraint failed|SQLITE_CONSTRAINT/i.test(error.message)
    ) {
      throw apiError(
        'push_device_conflict',
        'Push registration conflicted with a concurrent update'
      );
    }
    throw apiError('storage_unavailable', 'Failed to store push registration');
  }
  const writeResult = results[grantWriteIndex];
  if (current !== null && (writeResult?.meta?.changes ?? 0) !== 1) {
    throw apiError(
      'push_device_conflict',
      'Push registration conflicted with a concurrent update'
    );
  }

  logEvent('push.registered', {
    request_id: requestId,
    account_hash: await accountHash(official.id),
    replaced: hasActiveGrant && !sameInstallation,
    renewed: sameInstallation
  });
  return {
    generation,
    expires_at_ms: expiresAtMs,
    registration_version: registrationVersion
  };
}

export async function revokePushGrant(
  request: Request,
  env: Env,
  requestId: string
): Promise<void> {
  await enforceRateLimit(env.PUSH_RATE_LIMITER, clientRateLimitKey(request));
  await checkPresentedGhostSession(request, env);
  const body = await readJsonObject(request);
  const now = Date.now();
  const nextGeneration = generateGrantGeneration();

  const hasGameClaim =
    body.game_token !== undefined || body.game_account_id !== undefined;
  const hasDeviceRevoke =
    body.installation_id !== undefined ||
    body.generation !== undefined ||
    body.revoke_secret !== undefined;

  if (hasGameClaim === hasDeviceRevoke) {
    throw apiError(
      'invalid_body',
      'Provide either device revoke credentials or an official game account claim'
    );
  }

  if (hasGameClaim) {
    const claim = readGameAccountClaim(body);
    const official = await verifyGameAccountClaim(claim);
    try {
      await env.DB.batch(
        buildRevokePushStatementsForGameAccount(
          env.DB,
          official.id,
          now,
          nextGeneration
        )
      );
    } catch {
      throw apiError(
        'storage_unavailable',
        'Failed to revoke push registration'
      );
    }
    logEvent('push.revoked', {
      request_id: requestId,
      account_hash: await accountHash(official.id),
      mode: 'game_claim'
    });
    return;
  }

  const installationId = readInstallationId(body);
  const generation =
    typeof body.generation === 'string' &&
    LOCATOR_PATTERN.test(body.generation.trim())
      ? body.generation.trim()
      : null;
  if (generation === null) {
    throw apiError('invalid_body', 'generation is invalid', {
      details: { field: 'generation' }
    });
  }
  const rawSecret = body.revoke_secret;
  if (
    typeof rawSecret !== 'string' ||
    rawSecret.length < REVOKE_SECRET_MIN ||
    rawSecret.length > REVOKE_SECRET_MAX
  ) {
    throw apiError('invalid_body', 'revoke_secret is invalid', {
      details: { field: 'revoke_secret' }
    });
  }
  const revokeHash = await sha256Hex(rawSecret);

  try {
    // Only mutates when installation_id, generation, and revoke_hash all match;
    // silent no-op otherwise keeps DELETE idempotent without disclosing existence.
    await env.DB.batch([
      env.DB.prepare(
        `UPDATE ghost_inbox
         SET delivery_state = 'skipped', due_at_ms = NULL
         WHERE delivery_state = 'pending'
           AND grant_generation = ?2
           AND receiver_account_id IN (
             SELECT account_id FROM push_grants
             WHERE installation_id = ?1
               AND generation = ?2
               AND revoke_hash = ?3
           )`
      ).bind(installationId, generation, revokeHash),
      env.DB.prepare(
        `UPDATE push_grants
         SET installation_id = NULL,
             token_hmac = NULL,
             token_cipher = NULL,
             revoke_hash = NULL,
             generation = ?4,
             registration_version = registration_version + 1,
             expires_at_ms = ?5
         WHERE installation_id = ?1
           AND generation = ?2
           AND revoke_hash = ?3`
      ).bind(installationId, generation, revokeHash, nextGeneration, now)
    ]);
  } catch {
    throw apiError('storage_unavailable', 'Failed to revoke push registration');
  }
  logEvent('push.revoked', { request_id: requestId, mode: 'device_secret' });
}

export function buildRevokePushStatementsForGameAccount(
  db: D1Database,
  gameAccountId: string,
  nowMs: number,
  nextGeneration = generateGrantGeneration()
): D1PreparedStatement[] {
  return [
    db
      .prepare(
        `UPDATE ghost_inbox
         SET delivery_state = 'skipped', due_at_ms = NULL
         WHERE receiver_account_id = ?1
           AND delivery_state = 'pending'`
      )
      .bind(gameAccountId),
    db
      .prepare(
        `UPDATE push_grants
         SET installation_id = NULL,
             token_hmac = NULL,
             token_cipher = NULL,
             revoke_hash = NULL,
             generation = ?2,
             registration_version = registration_version + 1,
             expires_at_ms = ?3
         WHERE account_id = ?1`
      )
      .bind(gameAccountId, nextGeneration, nowMs)
  ];
}

/**
 * Must be placed BEFORE deleting `bpp_account_game_identities` or nulling
 * `bpp_accounts.game_account_id` in the same D1 batch.
 */
export function buildRevokePushStatementsForWebAccount(
  db: D1Database,
  bppAccountId: string,
  nowMs: number,
  guard?: {
    readonly expectedLinkedAtMs: number | null;
    readonly expectedGameAccountId: string | null;
  },
  nextGeneration = generateGrantGeneration()
): D1PreparedStatement[] {
  if (guard !== undefined) {
    const accountCondition = `EXISTS (
      SELECT 1 FROM bpp_accounts
      WHERE account_id = ?1
        AND linked_at_ms IS ?2
        AND game_account_id IS ?3
    )`;
    const identitySubquery = `SELECT game_account_id FROM bpp_accounts
      WHERE account_id = ?1 AND game_account_id IS NOT NULL
      UNION
      SELECT game_account_id FROM bpp_account_game_identities
      WHERE account_id = ?1`;
    return [
      db
        .prepare(
          `UPDATE ghost_inbox
           SET delivery_state = 'skipped', due_at_ms = NULL
           WHERE delivery_state = 'pending'
             AND ${accountCondition}
             AND receiver_account_id IN (${identitySubquery})`
        )
        .bind(
          bppAccountId,
          guard.expectedLinkedAtMs,
          guard.expectedGameAccountId
        ),
      db
        .prepare(
          `UPDATE push_grants
           SET installation_id = NULL,
               token_hmac = NULL,
               token_cipher = NULL,
               revoke_hash = NULL,
               generation = ?4,
               registration_version = registration_version + 1,
               expires_at_ms = ?5
           WHERE ${accountCondition}
             AND account_id IN (${identitySubquery})`
        )
        .bind(
          bppAccountId,
          guard.expectedLinkedAtMs,
          guard.expectedGameAccountId,
          nextGeneration,
          nowMs
        ),
      db
        .prepare(
          `DELETE FROM ghost_poll_grants
           WHERE ${accountCondition}
             AND account_id IN (${identitySubquery})`
        )
        .bind(
          bppAccountId,
          guard.expectedLinkedAtMs,
          guard.expectedGameAccountId
        )
    ];
  }

  const identitySubquery = `SELECT game_account_id FROM bpp_accounts
    WHERE account_id = ?1 AND game_account_id IS NOT NULL
    UNION
    SELECT game_account_id FROM bpp_account_game_identities
    WHERE account_id = ?1`;
  return [
    db
      .prepare(
        `UPDATE ghost_inbox
         SET delivery_state = 'skipped', due_at_ms = NULL
         WHERE delivery_state = 'pending'
           AND receiver_account_id IN (${identitySubquery})`
      )
      .bind(bppAccountId),
    db
      .prepare(
        `UPDATE push_grants
         SET installation_id = NULL,
             token_hmac = NULL,
             token_cipher = NULL,
             revoke_hash = NULL,
             generation = ?2,
             registration_version = registration_version + 1,
             expires_at_ms = ?3
         WHERE account_id IN (${identitySubquery})`
      )
      .bind(bppAccountId, nextGeneration, nowMs),
    db
      .prepare(
        `DELETE FROM ghost_poll_grants
         WHERE account_id IN (${identitySubquery})`
      )
      .bind(bppAccountId)
  ];
}

interface InboxListRow {
  seq: number;
  locator: string;
  created_at_ms: number;
  expires_at_ms: number;
}

export async function listGhostInbox(
  request: Request,
  env: Env,
  requestId: string
): Promise<GhostInboxResponse> {
  await enforceRateLimit(
    env.GHOST_INBOX_RATE_LIMITER,
    clientRateLimitKey(request)
  );
  const now = Date.now();
  const accountId = await requireGhostSession(request, env, now);

  const url = new URL(request.url);
  const allowed = new Set(['after', 'limit']);
  for (const key of url.searchParams.keys()) {
    if (!allowed.has(key)) {
      throw apiError('invalid_query', `Unknown query parameter: ${key}`, {
        details: { field: key }
      });
    }
  }

  const afterRaw = oneQueryValue(url.searchParams, 'after', false);
  const afterSeq =
    afterRaw === null ? 0 : await decodeInboxCursor(afterRaw, accountId);

  const limitRaw = oneQueryValue(url.searchParams, 'limit', false);
  let limit = GHOST_INBOX_DEFAULT_LIMIT;
  if (limitRaw !== null) {
    if (!/^[1-9][0-9]*$/.test(limitRaw)) {
      throw apiError('invalid_query', 'limit must be an integer', {
        details: { field: 'limit' }
      });
    }
    limit = Number(limitRaw);
  }
  if (
    !Number.isSafeInteger(limit) ||
    limit < 1 ||
    limit > GHOST_INBOX_MAX_LIMIT
  ) {
    throw apiError(
      'invalid_query',
      `limit must be between 1 and ${GHOST_INBOX_MAX_LIMIT}`,
      { details: { field: 'limit' } }
    );
  }

  let rows: InboxListRow[];
  try {
    const result = await env.DB.prepare(
      `SELECT seq, locator, created_at_ms, expires_at_ms
       FROM ghost_inbox INDEXED BY idx_ghost_inbox_receiver_seq
       WHERE receiver_account_id = ?1
         AND seq > ?2
         AND expires_at_ms > ?3
       ORDER BY seq ASC
       LIMIT ?4`
    )
      .bind(accountId, afterSeq, now, limit + 1)
      .all<InboxListRow>();
    rows = result.results;
  } catch {
    throw apiError('storage_unavailable', 'Ghost inbox query failed');
  }

  const hasMore = rows.length > limit;
  const page = hasMore ? rows.slice(0, limit) : rows;
  const last = page.at(-1);
  const nextCursor =
    last !== undefined
      ? await encodeInboxCursor(accountId, last.seq)
      : afterRaw;

  logEvent('ghost.inbox', {
    request_id: requestId,
    account_hash: await accountHash(accountId),
    row_count: page.length,
    has_more: hasMore
  });
  return {
    items: page.map((row) => ({
      id: row.locator,
      created_at_ms: row.created_at_ms,
      expires_at_ms: row.expires_at_ms
    })),
    next_cursor: nextCursor,
    has_more: hasMore
  };
}

interface ResolvedGhostRow {
  battle_id: string;
  bundle_id: string;
  recorded_at_ms: number;
  is_final_battle: number;
  uploader_account_id: string;
  opponent_account_id: string;
  day: number;
  hour: number;
  result: string;
  winner_combatant_id: string;
  player_display_name: string;
  player_hero_name: string | null;
  opponent_hero_name: string | null;
  player_rank: string | null;
  player_rating: number | null;
  opponent_level: number | null;
  opponent_prestige: number | null;
  opponent_victories: number | null;
  object_key: string;
  stored_at_ms: number;
}

interface InboxResolveRow {
  receiver_account_id: string;
  uploader_account_id: string;
  battle_id: string;
  bundle_id: string;
  expires_at_ms: number;
}

export async function resolveGhostBattle(
  request: Request,
  env: Env,
  requestId: string
): Promise<GhostResolveResponse> {
  await enforceRateLimit(
    env.GHOST_INBOX_RATE_LIMITER,
    clientRateLimitKey(request)
  );
  const now = Date.now();
  const accountId = await requireGhostSession(request, env, now);
  const body = await readJsonObject(request);

  const hasId = body.id !== undefined;
  const hasComposite =
    body.uploader_account_id !== undefined ||
    body.battle_id !== undefined ||
    body.bundle_id !== undefined;

  if (hasId === hasComposite) {
    throw apiError(
      'invalid_body',
      'Provide either id or (uploader_account_id, battle_id, bundle_id)'
    );
  }

  let uploaderAccountId: string;
  let battleId: string;
  let expectedBundleId: string;
  let mode: 'locator' | 'composite';

  if (hasId) {
    mode = 'locator';
    if (
      typeof body.id !== 'string' ||
      !LOCATOR_PATTERN.test(body.id) ||
      Object.keys(body).length !== 1
    ) {
      throw apiError('invalid_body', 'id is invalid', {
        details: { field: 'id' }
      });
    }
    let inboxRow: InboxResolveRow | null;
    try {
      inboxRow = await env.DB.prepare(
        `SELECT receiver_account_id, uploader_account_id, battle_id, bundle_id, expires_at_ms
         FROM ghost_inbox
         WHERE locator = ?1`
      )
        .bind(body.id)
        .first<InboxResolveRow>();
    } catch {
      throw apiError('storage_unavailable', 'Ghost inbox lookup failed');
    }

    if (
      inboxRow === null ||
      inboxRow.receiver_account_id !== accountId ||
      inboxRow.expires_at_ms <= now
    ) {
      throw apiError('not_found', 'Ghost battle was not found');
    }

    uploaderAccountId = inboxRow.uploader_account_id;
    battleId = inboxRow.battle_id;
    expectedBundleId = inboxRow.bundle_id;
  } else {
    mode = 'composite';
    const rawUploader = body.uploader_account_id;
    const rawBattle = body.battle_id;
    const rawBundle = body.bundle_id;
    if (
      typeof rawUploader !== 'string' ||
      !validIdentifier(rawUploader) ||
      typeof rawBattle !== 'string' ||
      !validIdentifier(rawBattle) ||
      typeof rawBundle !== 'string' ||
      !validBundleId(rawBundle) ||
      Object.keys(body).length !== 3
    ) {
      throw apiError(
        'invalid_body',
        'uploader_account_id, battle_id, and bundle_id must be valid identifiers'
      );
    }
    uploaderAccountId = rawUploader;
    battleId = rawBattle;
    expectedBundleId = rawBundle;
  }

  let row: ResolvedGhostRow | null;
  try {
    row = await env.DB.prepare(
      `SELECT g.battle_id, g.bundle_id, g.recorded_at_ms, g.is_final_battle,
              g.uploader_account_id, g.opponent_account_id,
              g.day, g.hour, g.result, g.winner_combatant_id,
              g.player_display_name, g.player_hero_name, g.opponent_hero_name,
              g.player_rank, g.player_rating,
              g.opponent_level, g.opponent_prestige, g.opponent_victories,
              g.object_key, b.stored_at_ms
       FROM ghost_battle_summaries AS g
       JOIN bundles AS b ON b.bundle_id = g.bundle_id
       WHERE g.uploader_account_id = ?1
         AND g.battle_id = ?2`
    )
      .bind(uploaderAccountId, battleId)
      .first<ResolvedGhostRow>();
  } catch {
    throw apiError('storage_unavailable', 'Ghost battle resolve failed');
  }

  const ghostWindowExpiresAtMs =
    row === null ? 0 : row.recorded_at_ms + GHOST_LOOKBACK_MS;
  const r2ExpiresAtMs = row === null ? 0 : row.stored_at_ms + R2_RETENTION_MS;
  const effectiveExpiresAtMs = Math.min(ghostWindowExpiresAtMs, r2ExpiresAtMs);
  const remainingSeconds = Math.floor((effectiveExpiresAtMs - now) / 1000);

  if (
    row === null ||
    row.opponent_account_id !== accountId ||
    row.bundle_id !== expectedBundleId ||
    remainingSeconds < 1
  ) {
    throw apiError('not_found', 'Ghost battle was not found');
  }

  const ttlSeconds = Math.min(
    GHOST_PRESIGNED_GET_TTL_SECONDS,
    remainingSeconds
  );
  let signed: { url: string; expiresAtMs: number };
  try {
    const signer = createBundleDownloadSigner(env);
    signed = await signer.sign(row.object_key, now, ttlSeconds);
  } catch {
    throw apiError('storage_unavailable', 'Ghost Battle URL signing failed');
  }

  const battle: GhostBattleSummary = {
    battle_id: row.battle_id,
    bundle_id: row.bundle_id,
    recorded_at_ms: row.recorded_at_ms,
    is_final_battle: row.is_final_battle === 1,
    day: row.day,
    hour: row.hour,
    result: row.result,
    winner_combatant_id: row.winner_combatant_id,
    player: {
      account_id: row.uploader_account_id,
      display_name: row.player_display_name,
      hero_name: row.player_hero_name,
      rank: row.player_rank,
      rating: row.player_rating
    },
    opponent: {
      account_id: row.opponent_account_id,
      hero_name: row.opponent_hero_name,
      level: row.opponent_level,
      prestige: row.opponent_prestige,
      victories: row.opponent_victories
    },
    download_url: signed.url,
    download_expires_at_ms: signed.expiresAtMs
  };

  logEvent('ghost.resolve', {
    request_id: requestId,
    account_hash: await accountHash(accountId),
    mode
  });
  return { battle };
}

interface SummaryLookupRow {
  opponent_account_id: string;
  bundle_id: string;
  recorded_at_ms: number;
  stored_at_ms: number;
  grant_generation: string | null;
  grant_token_cipher: string | null;
  grant_expires_at_ms: number | null;
}

/**
 * Single Line A/B seam: Line B gates invoke this only for verified/approved events.
 * Derives receiver and expiry strictly from the committed first-write Ghost summary and parent Bundle.
 */
export async function enqueueGhostNotification(
  db: D1Database,
  event: ApprovedGhostNotificationEvent,
  nowMs = Date.now(),
  pairCooldownMs = 0
): Promise<EnqueueGhostNotificationResult> {
  if (
    event.source.trim().length === 0 ||
    event.eventKey.trim().length === 0 ||
    !validIdentifier(event.uploaderAccountId) ||
    !validIdentifier(event.battleId) ||
    !validBundleId(event.bundleId)
  ) {
    return { status: 'rejected', reason: 'invalid_event' };
  }
  if (isZeroUuid(event.uploaderAccountId)) {
    return { status: 'rejected', reason: 'zero_uploader' };
  }

  const summary = await db
    .prepare(
      `SELECT g.opponent_account_id, g.bundle_id, g.recorded_at_ms, b.stored_at_ms,
              p.generation AS grant_generation,
              p.token_cipher AS grant_token_cipher,
              p.expires_at_ms AS grant_expires_at_ms
       FROM ghost_battle_summaries AS g
       JOIN bundles AS b ON b.bundle_id = g.bundle_id
       LEFT JOIN push_grants AS p ON p.account_id = g.opponent_account_id
       WHERE g.uploader_account_id = ?1
         AND g.battle_id = ?2`
    )
    .bind(event.uploaderAccountId, event.battleId)
    .first<SummaryLookupRow>();

  if (summary === null || summary.bundle_id !== event.bundleId) {
    return { status: 'rejected', reason: 'missing_summary' };
  }
  if (
    isZeroUuid(summary.opponent_account_id) ||
    summary.opponent_account_id === event.uploaderAccountId
  ) {
    return { status: 'rejected', reason: 'self_battle' };
  }

  const expiresAtMs = Math.min(
    summary.recorded_at_ms + GHOST_LOOKBACK_MS,
    summary.stored_at_ms + R2_RETENTION_MS
  );
  if (expiresAtMs <= nowMs) {
    return { status: 'rejected', reason: 'expired' };
  }

  const hasActivePush =
    summary.grant_generation !== null &&
    summary.grant_token_cipher !== null &&
    summary.grant_expires_at_ms !== null &&
    summary.grant_expires_at_ms > nowMs;
  const deliveryState: 'pending' | 'none' = hasActivePush ? 'pending' : 'none';
  const dueAtMs = hasActivePush ? nowMs : null;
  const grantGeneration = hasActivePush ? summary.grant_generation : null;
  const locator = generateOpaqueId();

  const inserted = await db
    .prepare(
      `INSERT INTO ghost_inbox (
         locator, receiver_account_id, grant_generation,
         uploader_account_id, battle_id, bundle_id,
         source, event_key, created_at_ms, expires_at_ms,
         delivery_state, due_at_ms
       ) SELECT ?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12
       WHERE ?13 IS NULL OR NOT EXISTS (
         SELECT 1 FROM ghost_inbox
         WHERE receiver_account_id = ?2 AND uploader_account_id = ?4 AND created_at_ms > ?13
       )
       ON CONFLICT DO NOTHING
       RETURNING seq, locator`
    )
    .bind(
      locator,
      summary.opponent_account_id,
      grantGeneration,
      event.uploaderAccountId,
      event.battleId,
      summary.bundle_id,
      event.source,
      event.eventKey,
      nowMs,
      expiresAtMs,
      deliveryState,
      dueAtMs,
      pairCooldownMs > 0 ? nowMs - pairCooldownMs : null
    )
    .first<{ seq: number; locator: string }>();

  if (inserted === null) {
    if (pairCooldownMs > 0) {
      const duplicate = await db
        .prepare(
          `SELECT 1 FROM ghost_inbox WHERE event_key = ?1 OR (uploader_account_id = ?2 AND battle_id = ?3) LIMIT 1`
        )
        .bind(event.eventKey, event.uploaderAccountId, event.battleId)
        .first();
      if (!duplicate) return { status: 'cooled_down' };
    }
    return { status: 'duplicate' };
  }
  return {
    status: 'enqueued',
    seq: inserted.seq,
    locator: inserted.locator,
    deliveryState
  };
}
