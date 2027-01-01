import { toHex } from '../bundle/hex';
import { isZeroUuid, validIdentifier } from '../bundle/manifest';
import type { Env } from '../env';
import { apiError } from '../errors';
import {
  clientRateLimitKey,
  enforceRateLimit,
  oneQueryValue
} from '../http/request';
import type {
  GhostPollInboxResponse,
  PushPollRegisterResponse
} from '../http/schemas';
import {
  GHOST_POLL_GRANT_TTL_MS,
  GHOST_POLL_INTERVAL_SECONDS,
  GHOST_POLL_SCAN_LIMIT
} from '../limits';
import { logEvent } from '../observability';
import { fromBase64Url, sha256Hex, toBase64Url } from './account-crypto';
import {
  readGameAccountClaim,
  readJsonObject,
  requireCodeSecret,
  verifyGameAccountClaim
} from './account-service';
import { checkPresentedGhostSession, parseBearerToken } from './ghost-session';
import { generateGrantGeneration } from './push-crypto';

export const POLL_TOKEN_PREFIX = 'bppp1.';
const POLL_TOKEN_PATTERN = /^bppp1\.[A-Za-z0-9_-]{43}$/;
const POLL_CURSOR_PATTERN = /^p1\.(0|[1-9][0-9]*)\.([A-Za-z0-9_-]{43})$/;
const POLL_CURSOR_DOMAIN = 'bpp-ghost-poll-cursor:v1';
const SHA256_HEX = /^[0-9a-f]{64}$/;
const GENERATION_PATTERN = /^[A-Za-z0-9_-]{22}$/;
const INSTALLATION_ID_MIN = 16;
const INSTALLATION_ID_MAX = 64;
const REVOKE_SECRET_MIN = 32;
const REVOKE_SECRET_MAX = 128;

const encoder = new TextEncoder();

export function isPollTokenPrefix(value: string): boolean {
  return value.startsWith(POLL_TOKEN_PREFIX);
}

function generatePollToken(): string {
  const bytes = new Uint8Array(32);
  crypto.getRandomValues(bytes);
  return `${POLL_TOKEN_PREFIX}${toBase64Url(bytes)}`;
}

async function accountHash(accountId: string): Promise<string> {
  const bytes = new Uint8Array(
    await crypto.subtle.digest('SHA-256', encoder.encode(accountId))
  );
  return toHex(bytes.subarray(0, 8));
}

async function deriveCursorKey(secret: string): Promise<CryptoKey> {
  const master = await crypto.subtle.importKey(
    'raw',
    encoder.encode(secret.trim()),
    { name: 'HMAC', hash: 'SHA-256' },
    false,
    ['sign']
  );
  const subkey = await crypto.subtle.sign(
    'HMAC',
    master,
    encoder.encode(POLL_CURSOR_DOMAIN)
  );
  return crypto.subtle.importKey(
    'raw',
    subkey,
    { name: 'HMAC', hash: 'SHA-256' },
    false,
    ['sign', 'verify']
  );
}

function cursorMessage(
  accountId: string,
  generation: string,
  seq: number
): Uint8Array {
  return encoder.encode(`p1:${accountId}:${generation}:${seq}`);
}

export async function encodePollCursor(
  secret: string,
  accountId: string,
  generation: string,
  seq: number
): Promise<string> {
  if (!Number.isSafeInteger(seq) || seq < 0) {
    throw apiError('internal_error', 'Poll cursor sequence is invalid');
  }
  const key = await deriveCursorKey(secret);
  const signature = await crypto.subtle.sign(
    'HMAC',
    key,
    cursorMessage(accountId, generation, seq)
  );
  return `p1.${seq}.${toBase64Url(new Uint8Array(signature))}`;
}

export async function decodePollCursor(
  secret: string,
  raw: string,
  accountId: string,
  generation: string
): Promise<number> {
  if (raw.length === 0 || raw.length > 128) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  const match = POLL_CURSOR_PATTERN.exec(raw);
  if (match === null) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  const seq = Number(match[1]);
  if (!Number.isSafeInteger(seq) || seq < 0) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  const sigBytes = fromBase64Url(match[2]);
  if (
    sigBytes === null ||
    sigBytes.byteLength !== 32 ||
    toBase64Url(sigBytes) !== match[2]
  ) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  const key = await deriveCursorKey(secret);
  const ok = await crypto.subtle.verify(
    'HMAC',
    key,
    sigBytes,
    cursorMessage(accountId, generation, seq)
  );
  if (!ok) {
    throw apiError('invalid_query', 'after cursor is invalid', {
      details: { field: 'after' }
    });
  }
  return seq;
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

function readRevokeHash(body: Record<string, unknown>): string {
  const value = body.revoke_hash;
  if (typeof value !== 'string' || !SHA256_HEX.test(value)) {
    throw apiError('invalid_body', 'revoke_hash is invalid', {
      details: { field: 'revoke_hash' }
    });
  }
  return value;
}

export type GhostPollSlot = 'android' | 'desktop';

function readOptionalPollSlot(
  body: Record<string, unknown>,
  defaultWhenOmitted: GhostPollSlot | null
): GhostPollSlot | null {
  if (body.slot === undefined) return defaultWhenOmitted;
  if (body.slot === 'android' || body.slot === 'desktop') {
    return body.slot;
  }
  throw apiError('invalid_body', 'slot must be android or desktop', {
    details: { field: 'slot' }
  });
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

function readOptionalExpectedGeneration(
  body: Record<string, unknown>,
  replace: boolean
): string | null {
  const rawGen = body.expected_generation;
  if (rawGen === undefined) return null;
  if (replace) {
    throw apiError(
      'invalid_body',
      'replace cannot be true when renewing with expected_generation',
      { details: { field: 'replace' } }
    );
  }
  if (typeof rawGen !== 'string' || !GENERATION_PATTERN.test(rawGen.trim())) {
    throw apiError('invalid_body', 'expected_generation is invalid', {
      details: { field: 'expected_generation' }
    });
  }
  return rawGen.trim();
}

interface ExistingPollGrantRow {
  account_id: string;
  slot: GhostPollSlot;
  installation_id: string;
  registration_version: number;
  generation: string;
  expires_at_ms: number;
}

export async function registerPollGrant(
  request: Request,
  env: Env,
  requestId: string
): Promise<PushPollRegisterResponse> {
  await enforceRateLimit(env.PUSH_RATE_LIMITER, clientRateLimitKey(request));
  const codeSecret = requireCodeSecret(env);
  await checkPresentedGhostSession(request, env);
  const body = await readJsonObject(request);
  const claim = readGameAccountClaim(body);
  const installationId = readInstallationId(body);
  const revokeHash = readRevokeHash(body);
  const slot = readOptionalPollSlot(body, 'android') ?? 'android';
  const replace = readOptionalReplace(body);
  const expectedGeneration = readOptionalExpectedGeneration(body, replace);

  const official = await verifyGameAccountClaim(claim);
  if (isZeroUuid(official.id)) {
    throw apiError('invalid_body', 'game_account_id is invalid', {
      details: { field: 'game_account_id' }
    });
  }

  const now = Date.now();
  const expiresAtMs = now + GHOST_POLL_GRANT_TTL_MS;
  const pollToken = generatePollToken();
  const tokenHash = await sha256Hex(pollToken);

  let current: ExistingPollGrantRow | null;
  let colliding: {
    account_id: string;
    slot: GhostPollSlot;
    expires_at_ms: number;
  } | null;
  try {
    const [currentRow, collidingRow] = await Promise.all([
      env.DB.prepare(
        `SELECT account_id, slot, installation_id, registration_version, generation, expires_at_ms
         FROM ghost_poll_grants
         WHERE account_id = ?1
           AND slot = ?2`
      )
        .bind(official.id, slot)
        .first<ExistingPollGrantRow>(),
      env.DB.prepare(
        `SELECT account_id, slot, expires_at_ms
         FROM ghost_poll_grants
         WHERE installation_id = ?1
           AND NOT (account_id = ?2 AND slot = ?3)`
      )
        .bind(installationId, official.id, slot)
        .first<{
          account_id: string;
          slot: GhostPollSlot;
          expires_at_ms: number;
        }>()
    ]);
    current = currentRow;
    colliding = collidingRow;
  } catch {
    throw apiError('storage_unavailable', 'Poll grant storage is unavailable');
  }

  if (colliding !== null && colliding.expires_at_ms > now) {
    throw apiError(
      'push_device_conflict',
      'Installation is actively registered to another account or slot',
      { details: { reason: 'installation_in_use' } }
    );
  }

  const hasActiveGrant = current !== null && current.expires_at_ms > now;
  const sameInstallation =
    current !== null &&
    hasActiveGrant &&
    current.installation_id === installationId;

  if (expectedGeneration !== null) {
    if (
      !sameInstallation ||
      current === null ||
      current.generation !== expectedGeneration
    ) {
      throw apiError(
        'push_device_conflict',
        'Poll renewal did not match an active registration',
        { details: { reason: 'stale_renewal' } }
      );
    }
  } else if (hasActiveGrant && !sameInstallation && !replace) {
    throw apiError(
      'push_device_conflict',
      'Another active installation is already registered for this account',
      { details: { reason: 'other_device_active' } }
    );
  }

  const generation =
    sameInstallation && current !== null
      ? current.generation
      : generateGrantGeneration();
  const registrationVersion =
    current === null ? 1 : current.registration_version + 1;

  const statements: D1PreparedStatement[] = [];
  if (colliding !== null) {
    statements.push(
      env.DB.prepare(
        `DELETE FROM ghost_poll_grants
         WHERE installation_id = ?1
           AND NOT (account_id = ?2 AND slot = ?3)
           AND expires_at_ms <= ?4`
      ).bind(installationId, official.id, slot, now)
    );
  }

  const grantWriteIndex = statements.length;
  let preRevokeCleanupIndex = -1;
  if (current === null) {
    statements.push(
      env.DB.prepare(
        `INSERT INTO ghost_poll_grants (
           account_id, slot, installation_id, token_hash,
           registration_version, registered_at_ms, generation, expires_at_ms, revoke_hash
         ) VALUES (?1, ?2, ?3, ?4, 1, ?5, ?6, ?7, ?8)`
      ).bind(
        official.id,
        slot,
        installationId,
        tokenHash,
        now,
        generation,
        expiresAtMs,
        revokeHash
      )
    );
    preRevokeCleanupIndex = statements.length;
    statements.push(
      env.DB.prepare(
        `DELETE FROM ghost_poll_grants
         WHERE account_id = ?1
           AND slot = ?2
           AND installation_id = ?3
           AND revoke_hash = ?4
           AND EXISTS (
             SELECT 1 FROM ghost_poll_revocations
             WHERE installation_id = ?3
               AND revoke_hash = ?4
               AND expires_at_ms > ?5
           )`
      ).bind(official.id, slot, installationId, revokeHash, now)
    );
  } else {
    statements.push(
      env.DB.prepare(
        `UPDATE ghost_poll_grants
         SET installation_id = ?3,
             token_hash = ?4,
             registration_version = ?5,
             registered_at_ms = ?6,
             generation = ?7,
             expires_at_ms = ?8,
             revoke_hash = ?9
         WHERE account_id = ?1
           AND slot = ?2
           AND registration_version = ?10
           AND generation = ?11
           AND NOT EXISTS (
             SELECT 1 FROM ghost_poll_revocations
             WHERE installation_id = ?3
               AND revoke_hash = ?9
               AND expires_at_ms > ?6
           )`
      ).bind(
        official.id,
        slot,
        installationId,
        tokenHash,
        registrationVersion,
        now,
        generation,
        expiresAtMs,
        revokeHash,
        current.registration_version,
        current.generation
      )
    );
  }

  const maxSeqIndex = statements.length;
  statements.push(
    env.DB.prepare(
      `SELECT COALESCE(MAX(seq), 0) AS max_seq
       FROM ghost_inbox INDEXED BY idx_ghost_inbox_receiver_seq
       WHERE receiver_account_id = ?1`
    ).bind(official.id)
  );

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
        'Poll registration conflicted with a concurrent update',
        { details: { reason: 'concurrent_update' } }
      );
    }
    throw apiError('storage_unavailable', 'Failed to store poll registration');
  }
  const writeResult = results[grantWriteIndex];
  const revokedBeforeCommit =
    preRevokeCleanupIndex >= 0 &&
    (results[preRevokeCleanupIndex]?.meta?.changes ?? 0) > 0;
  if (
    revokedBeforeCommit ||
    (current !== null && (writeResult?.meta?.changes ?? 0) !== 1)
  ) {
    throw apiError(
      'push_device_conflict',
      'Poll registration conflicted with a concurrent update',
      {
        details: {
          reason: revokedBeforeCommit
            ? 'registration_revoked'
            : 'concurrent_update'
        }
      }
    );
  }

  const maxSeqRow = (
    results[maxSeqIndex]?.results as Array<{ max_seq: number }> | undefined
  )?.[0];
  const maxSeq = maxSeqRow?.max_seq ?? 0;
  const initialCursor = await encodePollCursor(
    codeSecret,
    official.id,
    generation,
    maxSeq
  );

  logEvent('push.poll.registered', {
    request_id: requestId,
    account_hash: await accountHash(official.id),
    replaced: hasActiveGrant && !sameInstallation,
    renewed: sameInstallation
  });
  return {
    poll_token: pollToken,
    generation,
    registration_version: registrationVersion,
    expires_at_ms: expiresAtMs,
    poll_interval_seconds: GHOST_POLL_INTERVAL_SECONDS,
    initial_cursor: initialCursor
  };
}

export async function revokePollGrant(
  request: Request,
  env: Env,
  requestId: string
): Promise<void> {
  await enforceRateLimit(env.PUSH_RATE_LIMITER, clientRateLimitKey(request));
  await checkPresentedGhostSession(request, env);
  const body = await readJsonObject(request);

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
    const slot = readOptionalPollSlot(body, null);
    const official = await verifyGameAccountClaim(claim);
    try {
      if (slot === null) {
        await env.DB.prepare(
          `DELETE FROM ghost_poll_grants WHERE account_id = ?1`
        )
          .bind(official.id)
          .run();
      } else {
        await env.DB.prepare(
          `DELETE FROM ghost_poll_grants
           WHERE account_id = ?1
             AND slot = ?2`
        )
          .bind(official.id, slot)
          .run();
      }
    } catch {
      throw apiError(
        'storage_unavailable',
        'Failed to revoke poll registration'
      );
    }
    logEvent('push.poll.revoked', {
      request_id: requestId,
      account_hash: await accountHash(official.id),
      mode: 'game_claim',
      ...(slot === null ? {} : { slot })
    });
    return;
  }

  const installationId = readInstallationId(body);
  let generation: string | null = null;
  if (body.generation !== undefined) {
    if (
      typeof body.generation !== 'string' ||
      !GENERATION_PATTERN.test(body.generation.trim())
    ) {
      throw apiError('invalid_body', 'generation is invalid', {
        details: { field: 'generation' }
      });
    }
    generation = body.generation.trim();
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
  if (generation === null) {
    await enforceRateLimit(
      env.ACCOUNT_RATE_LIMITER,
      `poll-revoke:${clientRateLimitKey(request)}`
    );
  }
  const revokeHash = await sha256Hex(rawSecret);
  try {
    if (generation !== null) {
      await env.DB.prepare(
        `DELETE FROM ghost_poll_grants WHERE installation_id = ?1 AND generation = ?2 AND revoke_hash = ?3`
      )
        .bind(installationId, generation, revokeHash)
        .run();
    } else {
      const tombstoneExpiresAtMs = Date.now() + 10 * 60 * 1000;
      const tombstoneStmt = env.DB.prepare(
        `INSERT INTO ghost_poll_revocations (
         installation_id, revoke_hash, expires_at_ms
       ) VALUES (?1, ?2, ?3)
       ON CONFLICT(installation_id, revoke_hash) DO UPDATE SET
         expires_at_ms = MAX(ghost_poll_revocations.expires_at_ms, excluded.expires_at_ms)`
      ).bind(installationId, revokeHash, tombstoneExpiresAtMs);
      const deleteStmt = env.DB.prepare(
        `DELETE FROM ghost_poll_grants WHERE installation_id = ?1 AND revoke_hash = ?2`
      ).bind(installationId, revokeHash);
      await env.DB.batch([tombstoneStmt, deleteStmt]);
    }
  } catch {
    throw apiError('storage_unavailable', 'Failed to revoke poll registration');
  }
  logEvent('push.poll.revoked', {
    request_id: requestId,
    mode: 'device_secret'
  });
}

interface PollGrantAuthRow {
  account_id: string;
  slot: GhostPollSlot;
  generation: string;
  registration_version: number;
  expires_at_ms: number;
}

interface PollInboxRow {
  seq: number;
  locator: string;
  created_at_ms: number;
  expires_at_ms: number;
}

export async function pollGhostInbox(
  request: Request,
  env: Env,
  requestId: string
): Promise<GhostPollInboxResponse> {
  await enforceRateLimit(
    env.GHOST_INBOX_RATE_LIMITER,
    clientRateLimitKey(request)
  );
  await checkPresentedGhostSession(request, env);
  const bearer = parseBearerToken(request);
  if (
    !bearer.present ||
    bearer.token === null ||
    !POLL_TOKEN_PATTERN.test(bearer.token)
  ) {
    throw apiError('unauthorized', 'A valid Ghost poll token is required');
  }
  const tokenHash = await sha256Hex(bearer.token);
  await enforceRateLimit(
    env.GHOST_INBOX_RATE_LIMITER,
    `poll-token:${tokenHash.slice(0, 32)}`
  );

  const codeSecret = requireCodeSecret(env);
  const url = new URL(request.url);
  for (const key of url.searchParams.keys()) {
    if (key !== 'after') {
      throw apiError('invalid_query', `Unknown query parameter: ${key}`, {
        details: { field: key }
      });
    }
  }
  const afterRaw = oneQueryValue(url.searchParams, 'after', true);
  if (afterRaw === null) {
    throw apiError('invalid_query', 'after cursor is required', {
      details: { field: 'after' }
    });
  }

  const now = Date.now();
  let grant: PollGrantAuthRow | null;
  try {
    grant = await env.DB.prepare(
      `SELECT account_id, slot, generation, registration_version, expires_at_ms
       FROM ghost_poll_grants
       WHERE token_hash = ?1`
    )
      .bind(tokenHash)
      .first<PollGrantAuthRow>();
  } catch {
    throw apiError('storage_unavailable', 'Poll grant lookup failed');
  }
  if (grant === null || grant.expires_at_ms <= now) {
    throw apiError('unauthorized', 'A valid Ghost poll token is required');
  }

  const afterSeq = await decodePollCursor(
    codeSecret,
    afterRaw,
    grant.account_id,
    grant.generation
  );

  // Re-verify active grant and scan a strictly bounded raw-row window in one batch so
  // expired backlogs never trigger unbounded scans and concurrent revokes fail closed.
  let batchResults: D1Result[];
  try {
    batchResults = await env.DB.batch([
      env.DB.prepare(
        `SELECT 1 AS active
         FROM ghost_poll_grants
         WHERE token_hash = ?1
           AND account_id = ?2
           AND slot = ?3
           AND generation = ?4
           AND registration_version = ?5
           AND expires_at_ms > ?6`
      ).bind(
        tokenHash,
        grant.account_id,
        grant.slot,
        grant.generation,
        grant.registration_version,
        now
      ),
      env.DB.prepare(
        `SELECT seq, locator, created_at_ms, expires_at_ms
         FROM ghost_inbox INDEXED BY idx_ghost_inbox_receiver_seq
         WHERE receiver_account_id = ?1
           AND seq > ?2
         ORDER BY seq ASC
         LIMIT ?3`
      ).bind(grant.account_id, afterSeq, GHOST_POLL_SCAN_LIMIT + 1)
    ]);
  } catch {
    throw apiError('storage_unavailable', 'Ghost poll inbox query failed');
  }

  const stillActive = (batchResults[0]?.results?.length ?? 0) === 1;
  if (!stillActive) {
    throw apiError('unauthorized', 'A valid Ghost poll token is required');
  }

  const rawRows = (batchResults[1]?.results ?? []) as PollInboxRow[];
  const hasMore = rawRows.length > GHOST_POLL_SCAN_LIMIT;
  const scanned = hasMore ? rawRows.slice(0, GHOST_POLL_SCAN_LIMIT) : rawRows;
  const lastScanned = scanned.at(-1);
  const nextCursor =
    lastScanned !== undefined
      ? await encodePollCursor(
          codeSecret,
          grant.account_id,
          grant.generation,
          lastScanned.seq
        )
      : afterRaw;
  let latestRow: PollInboxRow | null = null;
  for (const row of scanned) {
    if (row.expires_at_ms > now) {
      latestRow = row;
    }
  }
  const latest =
    latestRow === null
      ? null
      : {
          id: latestRow.locator,
          seq: latestRow.seq,
          created_at_ms: latestRow.created_at_ms,
          expires_at_ms: latestRow.expires_at_ms
        };

  logEvent('ghost.inbox.poll', {
    request_id: requestId,
    account_hash: await accountHash(grant.account_id),
    scanned_count: scanned.length,
    has_latest: latest !== null,
    has_more: hasMore
  });
  return {
    latest,
    next_cursor: nextCursor,
    has_more: hasMore
  };
}
