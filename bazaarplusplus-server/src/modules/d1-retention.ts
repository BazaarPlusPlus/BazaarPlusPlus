import {
  D1_RETENTION_BATCH_SIZE,
  D1_RETENTION_MAX_BATCHES,
  D1_RETENTION_MS
} from '../limits';
import { logError, logEvent } from '../observability';
import { utcQuotaDay } from './apns-dispatcher';

const AUTH_CHALLENGE_RETENTION_MS = 24 * 60 * 60 * 1000;

export async function pruneExpiredAuthState(
  db: D1Database,
  scheduledAtMs: number
): Promise<void> {
  const challengeCutoff = scheduledAtMs - AUTH_CHALLENGE_RETENTION_MS;
  const targets = [
    ['attest_challenges', 'challenge_id', scheduledAtMs],
    ['bpp_web_sessions', 'session_hash', scheduledAtMs],
    ['bpp_email_challenges', 'challenge_id', challengeCutoff],
    ['bpp_bind_codes', 'code_hash', scheduledAtMs]
  ] as const;
  try {
    for (let batch = 0; batch < D1_RETENTION_MAX_BATCHES; batch++) {
      const results = await db.batch(
        targets.map(([table, key, cutoff]) =>
          db
            .prepare(
              `DELETE FROM ${table} WHERE ${key} IN (
          SELECT ${key} FROM ${table} WHERE expires_at_ms < ?1 ORDER BY expires_at_ms LIMIT ?2
        )`
            )
            .bind(cutoff, D1_RETENTION_BATCH_SIZE)
        )
      );
      if (
        results.every((result) => result.meta.changes < D1_RETENTION_BATCH_SIZE)
      )
        break;
    }
  } catch (error) {
    logError('d1.auth_retention.failed', { scheduled_at_ms: scheduledAtMs });
    throw error;
  }
}

export async function pruneExpiredBundles(
  db: D1Database,
  scheduledAtMs: number
): Promise<{ deleted: number; hasMore: boolean }> {
  const cutoff = scheduledAtMs - D1_RETENTION_MS;
  let deleted = 0;
  let hasMore = false;
  try {
    for (let batch = 0; batch < D1_RETENTION_MAX_BATCHES; batch += 1) {
      // RETURNING counts parent Bundles only; D1 changes also includes cascades.
      // Each statement commits independently, so an interrupted run keeps progress.
      const result = await db
        .prepare(
          `DELETE FROM bundles
         WHERE bundle_id IN (
           SELECT bundle_id FROM bundles INDEXED BY idx_bundles_stored_retention
           WHERE stored_at_ms < ?1
           ORDER BY stored_at_ms ASC, bundle_id ASC
           LIMIT ?2
         )
         RETURNING bundle_id`
        )
        .bind(cutoff, D1_RETENTION_BATCH_SIZE)
        .all<{ bundle_id: string }>();
      deleted += result.results.length;
      if (result.results.length < D1_RETENTION_BATCH_SIZE) break;
      if (batch === D1_RETENTION_MAX_BATCHES - 1) {
        const remaining = await db
          .prepare(
            `SELECT bundle_id FROM bundles INDEXED BY idx_bundles_stored_retention
           WHERE stored_at_ms < ?1 LIMIT 1`
          )
          .bind(cutoff)
          .first();
        hasMore = remaining !== null;
      }
    }
  } catch (error) {
    logError('d1.retention.failed', {
      scheduled_at_ms: scheduledAtMs,
      cutoff_ms: cutoff,
      deleted_bundles: deleted
    });
    throw error;
  }
  logEvent('d1.retention', {
    scheduled_at_ms: scheduledAtMs,
    cutoff_ms: cutoff,
    deleted_bundles: deleted,
    has_more: hasMore
  });
  return { deleted, hasMore };
}

/** Active Share IDs keep their reviews readable beyond the Bundle retention window. */
export async function pruneExpiredReviews(
  db: D1Database,
  scheduledAtMs: number
): Promise<number> {
  const cutoff = scheduledAtMs - D1_RETENTION_MS;
  let deleted = 0;
  try {
    for (let batch = 0; batch < D1_RETENTION_MAX_BATCHES; batch += 1) {
      // oxlint-disable-next-line no-await-in-loop -- each bounded delete commits before the next.
      const [shares, reviews] = await db.batch([
        db
          .prepare(`DELETE FROM review_shares WHERE share_id IN (
          SELECT share_id FROM review_shares WHERE expires_at_ms <= ?1
          ORDER BY expires_at_ms LIMIT ?2
        )`)
          .bind(scheduledAtMs, D1_RETENTION_BATCH_SIZE),
        db
          .prepare(`DELETE FROM run_choice_reviews WHERE run_id IN (
          SELECT run_id FROM run_choice_reviews INDEXED BY idx_run_choice_reviews_stored_at
          WHERE stored_at_ms < ?1 AND NOT EXISTS (
            SELECT 1 FROM review_shares s
            WHERE s.run_id = run_choice_reviews.run_id AND s.expires_at_ms > ?2
          )
          ORDER BY stored_at_ms LIMIT ?3
        ) RETURNING run_id`)
          .bind(cutoff, scheduledAtMs, D1_RETENTION_BATCH_SIZE)
      ]);
      deleted += reviews.results.length;
      if (
        shares.meta.changes < D1_RETENTION_BATCH_SIZE &&
        reviews.results.length < D1_RETENTION_BATCH_SIZE
      )
        break;
    }
  } catch (error) {
    logError('d1.review_retention.failed', {
      scheduled_at_ms: scheduledAtMs,
      cutoff_ms: cutoff,
      deleted_reviews: deleted
    });
    throw error;
  }
  logEvent('d1.review_retention', {
    scheduled_at_ms: scheduledAtMs,
    cutoff_ms: cutoff,
    deleted_reviews: deleted
  });
  return deleted;
}

export async function pruneExpiredPushState(
  db: D1Database,
  scheduledAtMs: number
): Promise<{
  deletedInbox: number;
  deletedGrants: number;
  deletedPollGrants: number;
}> {
  const today = utcQuotaDay(scheduledAtMs);
  let deletedInbox = 0;
  let deletedGrants = 0;
  let deletedPollGrants = 0;
  try {
    for (let batch = 0; batch < D1_RETENTION_MAX_BATCHES; batch += 1) {
      // oxlint-disable-next-line no-await-in-loop -- bounded batches commit independently
      const [inbox, grants, pollGrants, pollRevocations] = await db.batch([
        db
          .prepare(
            `DELETE FROM ghost_inbox
             WHERE seq IN (
               SELECT seq FROM ghost_inbox INDEXED BY idx_ghost_inbox_expires
               WHERE expires_at_ms <= ?1
               ORDER BY expires_at_ms ASC, seq ASC
               LIMIT ?2
             )
             RETURNING seq`
          )
          .bind(scheduledAtMs, D1_RETENTION_BATCH_SIZE),
        // Preserve same-day quota counters until UTC day rolls over so re-registration cannot reset daily caps.
        db
          .prepare(
            `DELETE FROM push_grants
             WHERE account_id IN (
               SELECT account_id FROM push_grants INDEXED BY idx_push_grants_expires
               WHERE expires_at_ms <= ?1
                 AND quota_day < ?2
               ORDER BY expires_at_ms ASC, quota_day ASC, account_id ASC
               LIMIT ?3
             )
             RETURNING account_id`
          )
          .bind(scheduledAtMs, today, D1_RETENTION_BATCH_SIZE),
        db
          .prepare(
            `DELETE FROM ghost_poll_grants
             WHERE (account_id, slot) IN (
               SELECT account_id, slot FROM ghost_poll_grants INDEXED BY idx_ghost_poll_grants_expires
               WHERE expires_at_ms <= ?1
               ORDER BY expires_at_ms ASC, account_id ASC, slot ASC
               LIMIT ?2
             )
             RETURNING account_id`
          )
          .bind(scheduledAtMs, D1_RETENTION_BATCH_SIZE),
        db
          .prepare(
            `DELETE FROM ghost_poll_revocations
             WHERE (installation_id, revoke_hash) IN (
               SELECT installation_id, revoke_hash
               FROM ghost_poll_revocations INDEXED BY idx_ghost_poll_revocations_expires
               WHERE expires_at_ms <= ?1
               ORDER BY expires_at_ms ASC, installation_id ASC, revoke_hash ASC
               LIMIT ?2
             )`
          )
          .bind(scheduledAtMs, D1_RETENTION_BATCH_SIZE)
      ]);
      deletedInbox += inbox.results.length;
      deletedGrants += grants.results.length;
      deletedPollGrants += pollGrants.results.length;
      if (
        inbox.results.length < D1_RETENTION_BATCH_SIZE &&
        grants.results.length < D1_RETENTION_BATCH_SIZE &&
        pollGrants.results.length < D1_RETENTION_BATCH_SIZE &&
        (pollRevocations.meta.changes ?? 0) < D1_RETENTION_BATCH_SIZE
      ) {
        break;
      }
    }
  } catch (error) {
    logError('d1.push_retention.failed', {
      scheduled_at_ms: scheduledAtMs,
      deleted_inbox: deletedInbox,
      deleted_grants: deletedGrants,
      deleted_poll_grants: deletedPollGrants
    });
    throw error;
  }
  logEvent('d1.push_retention', {
    scheduled_at_ms: scheduledAtMs,
    deleted_inbox: deletedInbox,
    deleted_grants: deletedGrants,
    deleted_poll_grants: deletedPollGrants
  });
  return { deletedInbox, deletedGrants, deletedPollGrants };
}
