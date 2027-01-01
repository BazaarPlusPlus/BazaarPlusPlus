import type { Env } from '../env';
import { readBoundedText } from '../http/bounded-text';
import {
  PUSH_APNS_EXPIRATION_SECONDS,
  PUSH_COOLDOWN_MS,
  PUSH_DAILY_QUOTA,
  PUSH_DISPATCH_BATCH_LIMIT,
  PUSH_DISPATCH_CONCURRENCY,
  PUSH_MAX_ATTEMPTS,
  PUSH_RETRY_DELAY_MS
} from '../limits';
import { logError, logEvent } from '../observability';
import {
  type ApnsEnvironment,
  clearApnsJwtCache,
  decryptPushToken,
  generateGrantGeneration,
  generateOpaqueId,
  getApnsProviderJwt,
  readPushTokenSecret
} from './push-crypto';

// English strings act as APNs localization keys so older iOS builds without
// Localizable.strings display readable English while localized builds resolve
// en / zh-Hans / zh-Hant via the app bundle.
const GENERIC_GHOST_ALERT = {
  'title-loc-key': 'New Ghost Battle',
  'loc-key': 'A player faced your ghost board. Tap to watch the replay.'
} as const;
const APNS_TIMEOUT_MS = 10_000;
const PERMANENT_INVALID_TOKEN_REASONS = new Set([
  'BadDeviceToken',
  'DeviceTokenNotForTopic',
  'Unregistered'
]);

export interface PushDispatchSummary {
  readonly processed: number;
  readonly sent: number;
  readonly skipped: number;
  readonly deferred: number;
  readonly retried: number;
  readonly failed: number;
}

interface ApnsConfig {
  readonly teamId: string;
  readonly keyId: string;
  readonly privateKeyPem: string;
  readonly topic: string;
  readonly environment: ApnsEnvironment;
  readonly tokenSecret: string;
  readonly host: string;
}

function readApnsConfig(env: Env): ApnsConfig | null {
  if (env.APNS_PUSH_ENABLED !== 'true') return null;
  const teamId = env.APNS_TEAM_ID?.trim() ?? '';
  const keyId = env.APNS_KEY_ID?.trim() ?? '';
  const privateKeyPem = env.APNS_PRIVATE_KEY_P8?.trim() ?? '';
  const topic = env.APNS_TOPIC?.trim() ?? '';
  const environment = env.APNS_ENVIRONMENT;
  const tokenSecret = readPushTokenSecret(env.PUSH_TOKEN_SECRET);
  if (
    teamId.length === 0 ||
    keyId.length === 0 ||
    privateKeyPem.length === 0 ||
    topic.length === 0 ||
    tokenSecret === null ||
    (environment !== 'sandbox' && environment !== 'production')
  ) {
    return null;
  }
  const host =
    environment === 'production'
      ? 'https://api.push.apple.com'
      : 'https://api.sandbox.push.apple.com';
  return {
    teamId,
    keyId,
    privateKeyPem,
    topic,
    environment,
    tokenSecret,
    host
  };
}

export function utcQuotaDay(nowMs: number): string {
  return new Date(nowMs).toISOString().slice(0, 10);
}

interface ClaimedDeliveryRow {
  seq: number;
  locator: string;
  receiver_account_id: string;
  grant_generation: string | null;
  expires_at_ms: number;
  attempts: number;
  token_hmac: string | null;
  token_cipher: string | null;
  registration_version: number | null;
  registered_at_ms: number | null;
  quota_day: string;
}

interface PendingInspectRow {
  due_at_ms: number | null;
  seq: number;
  expires_at_ms: number;
  grant_generation: string | null;
  active_generation: string | null;
  grant_token_cipher: string | null;
  grant_expires_at_ms: number | null;
  quota_day: string | null;
  quota_used: number | null;
  last_sent_at_ms: number | null;
}

type DeliveryOutcome = 'sent' | 'skipped' | 'deferred' | 'retried' | 'failed';

async function claimAndSendOne(
  db: D1Database,
  config: ApnsConfig,
  jwt: string,
  seq: number,
  clock: () => number
): Promise<DeliveryOutcome> {
  const claimNow = clock();
  const attemptId = generateOpaqueId();
  const today = utcQuotaDay(claimNow);
  const cooldownCutoff = claimNow - PUSH_COOLDOWN_MS;

  // Atomic batch: claim the inbox item only if grant, generation, daily quota, and cooldown all hold,
  // then increment the account's daily quota only if our unique attempt_id won the claim.
  const [, , claimedResult] = await db.batch([
    db
      .prepare(
        `UPDATE ghost_inbox
         SET delivery_state = 'sending',
             due_at_ms = NULL,
             attempt_id = ?2,
             attempted_at_ms = ?3,
             attempts = attempts + 1
         WHERE seq = ?1
           AND delivery_state = 'pending'
           AND due_at_ms <= ?3
           AND expires_at_ms > ?3
           AND grant_generation IS NOT NULL
           AND EXISTS (
             SELECT 1 FROM push_grants AS g
             WHERE g.account_id = ghost_inbox.receiver_account_id
               AND g.generation = ghost_inbox.grant_generation
               AND g.token_cipher IS NOT NULL
               AND g.expires_at_ms > ?3
               AND (g.quota_day != ?4 OR g.quota_used < ?5)
               AND g.last_sent_at_ms <= ?6
           )`
      )
      .bind(seq, attemptId, claimNow, today, PUSH_DAILY_QUOTA, cooldownCutoff),
    db
      .prepare(
        `UPDATE push_grants
         SET quota_used = CASE WHEN quota_day = ?3 THEN quota_used + 1 ELSE 1 END,
             quota_day = ?3,
             last_sent_at_ms = ?4
         WHERE account_id = (
           SELECT receiver_account_id FROM ghost_inbox
           WHERE seq = ?1 AND attempt_id = ?2 AND delivery_state = 'sending'
         )`
      )
      .bind(seq, attemptId, today, claimNow),
    db
      .prepare(
        `SELECT i.seq, i.locator, i.receiver_account_id, i.grant_generation,
                i.expires_at_ms, i.attempts,
                g.token_hmac, g.token_cipher, g.registration_version, g.registered_at_ms,
                g.quota_day
         FROM ghost_inbox AS i
         JOIN push_grants AS g ON g.account_id = i.receiver_account_id
         WHERE i.seq = ?1 AND i.attempt_id = ?2 AND i.delivery_state = 'sending'`
      )
      .bind(seq, attemptId)
  ]);

  const claimed =
    (claimedResult.results as ClaimedDeliveryRow[] | undefined)?.[0] ?? null;

  if (claimed === null) {
    const inspected = await db
      .prepare(
        `SELECT i.seq, i.due_at_ms, i.expires_at_ms, i.grant_generation,
                g.generation AS active_generation,
                g.token_cipher AS grant_token_cipher,
                g.expires_at_ms AS grant_expires_at_ms,
                g.quota_day, g.quota_used, g.last_sent_at_ms
         FROM ghost_inbox AS i
         LEFT JOIN push_grants AS g ON g.account_id = i.receiver_account_id
         WHERE i.seq = ?1 AND i.delivery_state = 'pending'`
      )
      .bind(seq)
      .first<PendingInspectRow>();
    if (inspected === null) return 'skipped';
    if (inspected.due_at_ms === null || inspected.due_at_ms > claimNow) {
      return 'deferred';
    }

    const grantValid =
      inspected.expires_at_ms > claimNow &&
      inspected.grant_generation !== null &&
      inspected.active_generation === inspected.grant_generation &&
      inspected.grant_token_cipher !== null &&
      inspected.grant_expires_at_ms !== null &&
      inspected.grant_expires_at_ms > claimNow;
    const withinDailyQuota =
      inspected.quota_day !== today ||
      (inspected.quota_used ?? 0) < PUSH_DAILY_QUOTA;

    if (!grantValid || !withinDailyQuota) {
      await db
        .prepare(
          `UPDATE ghost_inbox
           SET delivery_state = 'skipped', due_at_ms = NULL
           WHERE seq = ?1 AND delivery_state = 'pending'`
        )
        .bind(seq)
        .run();
      return 'skipped';
    }

    const nextDue = (inspected.last_sent_at_ms ?? 0) + PUSH_COOLDOWN_MS;
    if (nextDue <= claimNow) return 'deferred';
    if (nextDue >= inspected.expires_at_ms) {
      await db
        .prepare(
          `UPDATE ghost_inbox
           SET delivery_state = 'skipped', due_at_ms = NULL
           WHERE seq = ?1 AND delivery_state = 'pending'`
        )
        .bind(seq)
        .run();
      return 'skipped';
    }
    await db
      .prepare(
        `UPDATE ghost_inbox
         SET due_at_ms = ?2
         WHERE seq = ?1 AND delivery_state = 'pending' AND due_at_ms = ?3`
      )
      .bind(seq, nextDue, inspected.due_at_ms)
      .run();
    return 'deferred';
  }

  if (
    claimed.token_cipher === null ||
    claimed.token_hmac === null ||
    claimed.registration_version === null
  ) {
    await markState(db, seq, attemptId, 'failed');
    return 'failed';
  }

  const deviceToken = await decryptPushToken(
    config.tokenSecret,
    claimed.receiver_account_id,
    config.environment,
    config.topic,
    claimed.token_cipher
  );
  if (deviceToken === null) {
    await markState(db, seq, attemptId, 'failed');
    logError('push.dispatch.decrypt_failed', { seq });
    return 'failed';
  }

  const sendNow = clock();
  if (claimed.expires_at_ms <= sendNow) {
    await markState(db, seq, attemptId, 'skipped');
    return 'skipped';
  }

  const payload = JSON.stringify({
    aps: { alert: GENERIC_GHOST_ALERT },
    v: 1,
    id: claimed.locator
  });
  const expirationSec = Math.floor(
    Math.min(
      sendNow + PUSH_APNS_EXPIRATION_SECONDS * 1000,
      claimed.expires_at_ms
    ) / 1000
  );

  let response: Response;
  try {
    response = await fetch(`${config.host}/3/device/${deviceToken}`, {
      method: 'POST',
      headers: {
        authorization: `bearer ${jwt}`,
        'apns-topic': config.topic,
        'apns-push-type': 'alert',
        'apns-priority': '10',
        'apns-expiration': String(expirationSec),
        'apns-collapse-id': claimed.locator,
        'content-type': 'application/json'
      },
      body: payload,
      redirect: 'manual',
      signal: AbortSignal.timeout(APNS_TIMEOUT_MS)
    });
  } catch {
    // Ambiguous transport failure: never auto-resend visible alerts to avoid duplicate chimes.
    await markState(db, seq, attemptId, 'failed');
    logError('push.dispatch.transport_error', { seq });
    return 'failed';
  }

  if (response.status === 200) {
    await response.body?.cancel().catch(() => undefined);
    await markState(db, seq, attemptId, 'sent');
    return 'sent';
  }

  const responseNow = clock();
  let reason = 'unknown';
  let apnsTimestampMs: number | null = null;
  try {
    const raw = await readBoundedText(response, 16 * 1024);
    if (raw !== null) {
      const body = JSON.parse(raw) as { reason?: unknown; timestamp?: unknown };
      if (typeof body.reason === 'string') reason = body.reason;
      if (
        typeof body.timestamp === 'number' &&
        Number.isFinite(body.timestamp)
      ) {
        apnsTimestampMs = body.timestamp;
      }
    }
  } catch {
    await response.body?.cancel().catch(() => undefined);
  }

  if (response.status === 403) clearApnsJwtCache();

  if (
    response.status === 410 ||
    (response.status === 400 && PERMANENT_INVALID_TOKEN_REASONS.has(reason))
  ) {
    // A delayed token rejection must not clear a newer registration.
    const nextGeneration = generateGrantGeneration();
    const maxRegisteredAt =
      apnsTimestampMs !== null
        ? Math.min(apnsTimestampMs, responseNow)
        : (claimed.registered_at_ms ?? responseNow);
    const [, revokeResult] = await db.batch([
      db
        .prepare(
          `UPDATE ghost_inbox
           SET delivery_state = 'failed', due_at_ms = NULL
           WHERE seq = ?1 AND attempt_id = ?2`
        )
        .bind(seq, attemptId),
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
           WHERE account_id = ?1
             AND token_hmac = ?2
             AND registration_version = ?3
             AND registered_at_ms <= ?6`
        )
        .bind(
          claimed.receiver_account_id,
          claimed.token_hmac,
          claimed.registration_version,
          nextGeneration,
          responseNow,
          maxRegisteredAt
        )
    ]);
    const clearedGrant = (revokeResult.meta?.changes ?? 0) > 0;
    logEvent(
      clearedGrant
        ? 'push.dispatch.unregistered'
        : 'push.dispatch.stale_unregistered',
      { seq, status: response.status, reason, cleared_grant: clearedGrant }
    );
    return 'failed';
  }

  const retryAt = responseNow + PUSH_RETRY_DELAY_MS;
  if (
    (response.status === 429 || response.status >= 500) &&
    claimed.attempts < PUSH_MAX_ATTEMPTS &&
    retryAt < claimed.expires_at_ms
  ) {
    // Refund only this attempt's reservation. Keep last_sent_at_ms for the APNs cooldown.
    await db.batch([
      db
        .prepare(
          `UPDATE push_grants
         SET quota_used = MAX(0, quota_used - 1)
         WHERE account_id = (
           SELECT receiver_account_id FROM ghost_inbox
           WHERE seq = ?1 AND attempt_id = ?2 AND delivery_state = 'sending'
         ) AND quota_day = ?3`
        )
        .bind(seq, attemptId, claimed.quota_day),
      db
        .prepare(
          `UPDATE ghost_inbox
         SET delivery_state = 'pending', due_at_ms = ?3
         WHERE seq = ?1 AND attempt_id = ?2 AND delivery_state = 'sending'`
        )
        .bind(seq, attemptId, retryAt)
    ]);
    logEvent('push.dispatch.retry_scheduled', {
      seq,
      status: response.status,
      reason
    });
    return 'retried';
  }

  await markState(db, seq, attemptId, 'failed');
  logError('push.dispatch.rejected', {
    seq,
    status: response.status,
    reason
  });
  return 'failed';
}

async function markState(
  db: D1Database,
  seq: number,
  attemptId: string,
  state: 'sent' | 'skipped' | 'failed'
): Promise<void> {
  await db
    .prepare(
      `UPDATE ghost_inbox
       SET delivery_state = ?3, due_at_ms = NULL
       WHERE seq = ?1 AND attempt_id = ?2`
    )
    .bind(seq, attemptId, state)
    .run();
}

export async function dispatchDueGhostNotifications(
  env: Env,
  scheduledAtMs = Date.now(),
  limit = PUSH_DISPATCH_BATCH_LIMIT,
  clock: () => number = Date.now
): Promise<PushDispatchSummary> {
  const config = readApnsConfig(env);
  if (config === null) {
    return {
      processed: 0,
      sent: 0,
      skipped: 0,
      deferred: 0,
      retried: 0,
      failed: 0
    };
  }

  const due = await env.DB.prepare(
    `SELECT seq
     FROM ghost_inbox INDEXED BY idx_ghost_inbox_due
     WHERE due_at_ms <= ?1
     ORDER BY due_at_ms ASC, seq ASC
     LIMIT ?2`
  )
    .bind(
      scheduledAtMs,
      Math.max(1, Math.min(limit, PUSH_DISPATCH_BATCH_LIMIT))
    )
    .all<{ seq: number }>();

  const seqs = due.results.map((r) => r.seq);
  const summary = {
    processed: 0,
    sent: 0,
    skipped: 0,
    deferred: 0,
    retried: 0,
    failed: 0
  };
  if (seqs.length === 0) return summary;

  let jwt: string;
  try {
    jwt = await getApnsProviderJwt(
      config.teamId,
      config.keyId,
      config.privateKeyPem,
      clock()
    );
  } catch {
    logError('push.dispatch.jwt_failed', { count: seqs.length });
    return summary;
  }

  let cursor = 0;
  async function workerLoop(): Promise<void> {
    while (cursor < seqs.length) {
      const seq = seqs[cursor];
      cursor += 1;
      summary.processed += 1;
      try {
        const outcome = await claimAndSendOne(env.DB, config!, jwt, seq, clock);
        summary[outcome] += 1;
      } catch (error) {
        summary.failed += 1;
        logError('push.dispatch.item_error', {
          seq,
          error_name: error instanceof Error ? error.name : 'unknown'
        });
      }
    }
  }

  const workers = Array.from(
    { length: Math.min(PUSH_DISPATCH_CONCURRENCY, seqs.length) },
    () => workerLoop()
  );
  await Promise.all(workers);

  logEvent('push.dispatch.batch', summary);
  return summary;
}
