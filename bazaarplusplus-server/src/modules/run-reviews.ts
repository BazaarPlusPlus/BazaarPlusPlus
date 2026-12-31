import { z } from 'zod';
import { IDENTIFIER } from '../bundle/manifest';
import type { Env } from '../env';
import { apiError } from '../errors';
import { readBoundedText } from '../http/json';
import { oneQueryValue } from '../http/request';
import {
  PublicReviewPayload,
  type ReviewAchievementsResponse,
  RunReviewBatchRequest,
  type RunReviewBatchResponse,
  type RunReviewPendingResponse,
  reviewRev
} from '../http/schemas';
import {
  R2_RETENTION_MS,
  REVIEW_BATCH_MAX_ITEMS,
  REVIEW_JSON_MAX_BYTES,
  REVIEW_PAYLOAD_MAX_BYTES,
  REVIEW_PENDING_DEFAULT_LIMIT,
  REVIEW_PENDING_MAX_LIMIT,
  REVIEW_SHARE_TTL_MS
} from '../limits';
import { createBundleDownloadSigner, signDownloadPage } from '../presigner';
import { logError } from '../observability';

const BASE64 = /^[A-Za-z0-9+/]*={0,2}$/;
const MAX_BASE64_CHARS = Math.ceil(REVIEW_PAYLOAD_MAX_BYTES / 3) * 4;

function invalid(index: number, field: string, message: string): never {
  throw apiError('invalid_body', `reviews[${index}].${field} ${message}`, {
    details: { index, field }
  });
}

function decodePayload(value: string, index: number): Uint8Array {
  const field = 'payload_gz_b64';
  if (value.length % 4 !== 0 || !BASE64.test(value)) {
    invalid(index, field, 'must be padded base64');
  }
  if (value.length > MAX_BASE64_CHARS) {
    invalid(index, field, `exceeds ${REVIEW_PAYLOAD_MAX_BYTES} bytes`);
  }
  const binary = atob(value);
  const bytes = Uint8Array.from(binary, (char) => char.charCodeAt(0));
  if (bytes.length > REVIEW_PAYLOAD_MAX_BYTES) {
    invalid(index, field, `exceeds ${REVIEW_PAYLOAD_MAX_BYTES} bytes`);
  }
  if (bytes[0] !== 0x1f || bytes[1] !== 0x8b) {
    invalid(index, field, 'must be gzip');
  }
  return bytes;
}

function reviewRow(
  item: RunReviewBatchRequest['reviews'][number],
  index: number
) {
  let badges: unknown;
  try {
    badges = JSON.parse(item.badges_json);
  } catch {
    badges = undefined;
  }
  if (
    !Array.isArray(badges) ||
    !badges.every((badge) => typeof badge === 'string')
  ) {
    invalid(index, 'badges_json', 'must be a JSON array of strings');
  }
  const payload = decodePayload(item.payload_gz_b64, index);
  return { item, payload };
}

const UPSERT = `INSERT INTO run_choice_reviews (
    run_id, hero, rev, title, badges_json, stored_at_ms, payload_gz, updated_at_ms
  ) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)
  ON CONFLICT(run_id) DO UPDATE SET
    hero = excluded.hero,
    rev = excluded.rev,
    title = excluded.title,
    badges_json = excluded.badges_json,
    stored_at_ms = excluded.stored_at_ms,
    payload_gz = excluded.payload_gz,
    updated_at_ms = excluded.updated_at_ms`;

/** Stores one batch of reviews; a Run's later review replaces its earlier one. */
export async function ingestRunReviews(
  request: Request,
  env: Env
): Promise<RunReviewBatchResponse> {
  // Allow 200 base64-encoded 64 KiB payloads plus metadata.
  const raw = await readBoundedText(request, 18 * 1024 * 1024);
  let body: unknown;
  try {
    body = JSON.parse(raw);
  } catch {
    logError('review.contract_rejection', { reason: 'invalid_json' });
    throw apiError('invalid_body', 'Request body is not valid JSON');
  }
  const reviews =
    typeof body === 'object' && body !== null
      ? (body as { reviews?: unknown }).reviews
      : undefined;
  if (
    !Array.isArray(reviews) ||
    reviews.length === 0 ||
    reviews.length > REVIEW_BATCH_MAX_ITEMS
  ) {
    logError('review.contract_rejection', { reason: 'invalid_batch_shape' });
    throw apiError(
      'invalid_body',
      `reviews must be an array of 1–${REVIEW_BATCH_MAX_ITEMS} items`,
      { details: { field: 'reviews' } }
    );
  }
  const parsed = RunReviewBatchRequest.safeParse(body);
  if (!parsed.success) {
    logError('review.contract_rejection', { reason: 'schema_invalid' });
    const issue = parsed.error.issues[0];
    const [, index, field] = issue.path;
    const invalidField =
      issue.code === 'unrecognized_keys' ? issue.keys[0] : field;
    throw apiError('invalid_body', 'Invalid review batch', {
      details: { index, field: invalidField ?? 'reviews' }
    });
  }
  let rows: ReturnType<typeof reviewRow>[];
  try {
    rows = parsed.data.reviews.map(reviewRow);
  } catch (error) {
    logError('review.contract_rejection', { reason: 'row_invalid' });
    throw error;
  }
  const db = env.REVIEWS_DB;
  const now = Date.now();
  try {
    const upsert = db.prepare(UPSERT);
    await db.batch(
      rows.map(({ item, payload }) =>
        upsert.bind(
          item.run_id,
          item.hero,
          item.rev,
          item.title,
          item.badges_json,
          item.stored_at_ms,
          payload,
          now
        )
      )
    );
  } catch {
    throw apiError('storage_unavailable', 'Review storage is unavailable');
  }
  return { ok: true, upserted: rows.length };
}

const queryInteger = z
  .string()
  .regex(/^(0|[1-9][0-9]*)$/)
  .transform(Number)
  .pipe(z.int().nonnegative());

const PendingQuery = z.strictObject({
  rev: reviewRev,
  limit: queryInteger
    .pipe(z.int().min(1).max(REVIEW_PENDING_MAX_LIMIT))
    .optional(),
  since_ms: queryInteger.optional(),
  after_stored_at_ms: queryInteger.optional(),
  after_run_id: z.string().regex(IDENTIFIER).optional()
});

interface PendingCandidate {
  bundle_id: string;
  run_id: string;
  stored_at_ms: number;
  hero: string | null;
  object_key: string;
}

interface RawPendingWindowRow extends PendingCandidate {
  eligible: number;
}

const PENDING_PAGE_SIZE = 100;
const PENDING_MAX_PAGES = 20;
const PENDING_MAX_CANDIDATES = PENDING_PAGE_SIZE * PENDING_MAX_PAGES;
const PENDING_RAW_WINDOW_SIZE = 300;
const PENDING_MAX_RAW_ROWS = PENDING_MAX_PAGES * PENDING_RAW_WINDOW_SIZE;
const PENDING_SPARSE_THRESHOLD = 20;
const REVIEWED_QUERY_CHUNK_SIZE = 80;

// Bounded flat time-order scan for dense backlogs: reads at most PENDING_RAW_WINDOW_SIZE
// rows via idx_bundles_stored_retention with no CTE materialization or global sort.
const PENDING_TIME_SELECT = `SELECT b.bundle_id, b.run_id, b.stored_at_ms, b.hero, b.object_key,
    (
      b.ended_at_ms IS NOT NULL
      AND (
        EXISTS (
          SELECT 1 FROM bpp_accounts a
          WHERE a.game_account_id = b.uploader_account_id
        )
        OR EXISTS (
          SELECT 1 FROM bpp_account_game_identities gi
          JOIN bpp_accounts a ON a.account_id = gi.account_id
          WHERE gi.game_account_id = b.uploader_account_id
            AND a.game_account_id IS NOT NULL
        )
      )
    ) AS eligible
  FROM bundles b INDEXED BY idx_bundles_stored_retention`;
const PENDING_TIME_FIRST = `${PENDING_TIME_SELECT}
  WHERE b.stored_at_ms >= ?1
  ORDER BY b.stored_at_ms DESC, b.bundle_id DESC
  LIMIT ?2`;
const PENDING_TIME_AT_OR_BELOW = `${PENDING_TIME_SELECT}
  WHERE b.stored_at_ms >= ?1 AND b.stored_at_ms <= ?2
  ORDER BY b.stored_at_ms DESC, b.bundle_id DESC
  LIMIT ?3`;

// Identity-driven fallback for sparse linked sets or >PENDING_RAW_WINDOW_SIZE
// same-millisecond ties: jumps directly to linked uploaders via idx_bundles_uploader_stored.
const PENDING_IDENTITY_COLUMNS = `WITH linked_identities(game_account_id) AS (
    SELECT game_account_id FROM bpp_accounts WHERE game_account_id IS NOT NULL
    UNION
    SELECT gi.game_account_id
    FROM bpp_account_game_identities gi
    JOIN bpp_accounts a ON a.account_id = gi.account_id
    WHERE a.game_account_id IS NOT NULL
  )
  SELECT b.bundle_id, b.run_id, b.stored_at_ms, b.hero, b.object_key
  FROM linked_identities li
  CROSS JOIN bundles b INDEXED BY idx_bundles_uploader_stored
    ON b.uploader_account_id = li.game_account_id
  WHERE b.stored_at_ms >= ?1 AND b.ended_at_ms IS NOT NULL`;
const PENDING_ORDER = 'ORDER BY b.stored_at_ms DESC, b.run_id DESC';
const PENDING_IDENTITY_FIRST = `${PENDING_IDENTITY_COLUMNS} ${PENDING_ORDER} LIMIT ?2`;
const PENDING_IDENTITY_AT_OR_BELOW = `${PENDING_IDENTITY_COLUMNS}
  AND b.stored_at_ms <= ?2
  ${PENDING_ORDER} LIMIT ?3`;
const PENDING_IDENTITY_AFTER_KEYSET = `${PENDING_IDENTITY_COLUMNS}
  AND b.stored_at_ms <= ?2
  AND (b.stored_at_ms < ?2 OR (b.stored_at_ms = ?2 AND b.run_id < ?3))
  ${PENDING_ORDER} LIMIT ?4`;

// Exact existence lookahead at a full raw-window boundary without sorting.
const PENDING_EXISTS_AT_OR_BELOW = `SELECT 1 AS found
  FROM (
    SELECT game_account_id FROM bpp_accounts WHERE game_account_id IS NOT NULL
    UNION ALL
    SELECT gi.game_account_id
    FROM bpp_account_game_identities gi
    JOIN bpp_accounts a ON a.account_id = gi.account_id
    WHERE a.game_account_id IS NOT NULL
  ) li
  CROSS JOIN bundles b INDEXED BY idx_bundles_uploader_stored
    ON b.uploader_account_id = li.game_account_id
  WHERE b.stored_at_ms >= ?1
    AND b.stored_at_ms <= ?2
    AND b.ended_at_ms IS NOT NULL
  LIMIT 1`;

function comparePendingDesc(a: PendingCandidate, b: PendingCandidate): number {
  if (b.stored_at_ms !== a.stored_at_ms) {
    return b.stored_at_ms - a.stored_at_ms;
  }
  return b.run_id > a.run_id ? 1 : b.run_id < a.run_id ? -1 : 0;
}

function parsePendingQuery(request: Request) {
  const params = new URL(request.url).searchParams;
  const raw: Record<string, string> = {};
  for (const key of params.keys()) {
    raw[key] = oneQueryValue(params, key, false)!;
  }
  const parsed = PendingQuery.safeParse(raw);
  if (!parsed.success) {
    logError('review.contract_rejection', { reason: 'query_invalid' });
    const issue = parsed.error.issues[0];
    const field =
      issue.code === 'unrecognized_keys' ? issue.keys[0] : issue.path[0];
    throw apiError(
      'invalid_query',
      `Invalid query parameter: ${String(field)}`,
      {
        details: { field }
      }
    );
  }
  const { after_stored_at_ms: afterTime, after_run_id: afterId } = parsed.data;
  if ((afterTime === undefined) !== (afterId === undefined)) {
    throw apiError('invalid_query', 'Both keyset position fields are required');
  }
  return {
    rev: parsed.data.rev,
    limit: parsed.data.limit ?? REVIEW_PENDING_DEFAULT_LIMIT,
    sinceMs: parsed.data.since_ms,
    cursor:
      afterTime === undefined || afterId === undefined
        ? null
        : { storedAtMs: afterTime, runId: afterId }
  };
}

async function reviewedRunIds(
  db: D1Database,
  rev: string,
  runIds: readonly string[]
): Promise<Set<string>> {
  const statements: D1PreparedStatement[] = [];
  for (let i = 0; i < runIds.length; i += REVIEWED_QUERY_CHUNK_SIZE) {
    const chunk = runIds.slice(i, i + REVIEWED_QUERY_CHUNK_SIZE);
    statements.push(
      db
        .prepare(
          `SELECT run_id FROM run_choice_reviews
           WHERE rev = ?1 AND run_id IN (${chunk.map((_, j) => `?${j + 2}`).join(',')})`
        )
        .bind(rev, ...chunk)
    );
  }
  if (statements.length === 0) return new Set();
  const results = await db.batch<{ run_id: string }>(statements);
  return new Set(
    results.flatMap(({ results: rows }) => rows.map((row) => row.run_id))
  );
}

/**
 * Finished Bundles of linked BPP Accounts without a stored review of `rev`,
 * newest first. One request scans at most 2,000 candidates and 6,000 raw rows;
 * `next_cursor` names the last scanned candidate, so a caller that skips a
 * failed Run neither repeats nor misses rows.
 */
export async function listPendingRunReviews(
  request: Request,
  env: Env
): Promise<RunReviewPendingResponse> {
  const query = parsePendingQuery(request);
  const now = Date.now();
  const sinceMs = Math.max(query.sinceMs ?? 0, now - R2_RETENTION_MS);
  const pending: PendingCandidate[] = [];
  let scanCursor: { storedAtMs: number; runId: string | null } | null =
    query.cursor;
  let last: PendingCandidate | null = null;
  let hasMore = false;
  let scanned = 0;
  let rawRowsScanned = 0;
  let useIdentityIndex = false;
  try {
    scan: while (
      scanned < PENDING_MAX_CANDIDATES &&
      (rawRowsScanned < PENDING_MAX_RAW_ROWS || last === null)
    ) {
      const remainingBudget = PENDING_MAX_CANDIDATES - scanned;
      let rows: PendingCandidate[];
      let nextFloorCursor: { storedAtMs: number; runId: null } | null = null;
      let batchHasMore = false;
      let floorHasKnownEligible = false;

      if (!useIdentityIndex) {
        const statement =
          scanCursor === null
            ? env.DB.prepare(PENDING_TIME_FIRST).bind(
                sinceMs,
                PENDING_RAW_WINDOW_SIZE
              )
            : env.DB.prepare(PENDING_TIME_AT_OR_BELOW).bind(
                sinceMs,
                scanCursor.storedAtMs,
                PENDING_RAW_WINDOW_SIZE
              );
        // oxlint-disable-next-line no-await-in-loop -- each bounded window advances the cursor.
        const { results: rawRows } = await statement.all<RawPendingWindowRow>();
        const rawCount = rawRows.length;
        rawRowsScanned += rawCount;
        if (rawCount === 0) {
          hasMore = false;
          break;
        }
        const hitWindowLimit = rawCount >= PENDING_RAW_WINDOW_SIZE;
        const floorMs = rawRows[rawCount - 1].stored_at_ms;
        const keysetCursor =
          scanCursor !== null && scanCursor.runId !== null ? scanCursor : null;
        const eligible: PendingCandidate[] = [];
        for (const row of rawRows) {
          if (row.eligible !== 1) continue;
          if (
            keysetCursor !== null &&
            (row.stored_at_ms > keysetCursor.storedAtMs ||
              (row.stored_at_ms === keysetCursor.storedAtMs &&
                row.run_id >= keysetCursor.runId!))
          ) {
            continue;
          }
          if (hitWindowLimit && row.stored_at_ms <= floorMs) {
            floorHasKnownEligible = true;
            continue;
          }
          eligible.push(row);
        }
        eligible.sort(comparePendingDesc);

        if (eligible.length === 0) {
          if (!hitWindowLimit) {
            hasMore = false;
            break;
          }
          if (rawRows[0].stored_at_ms > floorMs) {
            scanCursor = { storedAtMs: floorMs, runId: null };
          }
          if (rawRowsScanned >= PENDING_MAX_RAW_ROWS && last !== null) {
            hasMore =
              floorHasKnownEligible ||
              // oxlint-disable-next-line no-await-in-loop -- single boundary lookahead at raw-row budget cap.
              (await env.DB.prepare(PENDING_EXISTS_AT_OR_BELOW)
                .bind(sinceMs, floorMs)
                .first<{ found: number }>()) !== null;
            break;
          }
          useIdentityIndex = true;
          continue;
        }
        batchHasMore = hitWindowLimit;
        if (batchHasMore) {
          nextFloorCursor = { storedAtMs: floorMs, runId: null };
          if (
            eligible.length < PENDING_SPARSE_THRESHOLD &&
            rawRowsScanned < PENDING_MAX_RAW_ROWS
          ) {
            useIdentityIndex = true;
          }
        }
        rows = eligible;
      } else {
        const pageLimit = Math.min(PENDING_PAGE_SIZE, remainingBudget);
        const statement =
          scanCursor === null
            ? env.DB.prepare(PENDING_IDENTITY_FIRST).bind(
                sinceMs,
                pageLimit + 1
              )
            : scanCursor.runId === null
              ? env.DB.prepare(PENDING_IDENTITY_AT_OR_BELOW).bind(
                  sinceMs,
                  scanCursor.storedAtMs,
                  pageLimit + 1
                )
              : env.DB.prepare(PENDING_IDENTITY_AFTER_KEYSET).bind(
                  sinceMs,
                  scanCursor.storedAtMs,
                  scanCursor.runId,
                  pageLimit + 1
                );
        // oxlint-disable-next-line no-await-in-loop -- each page starts after the previous one.
        const { results } = await statement.all<PendingCandidate>();
        rows = results.slice(0, pageLimit);
        batchHasMore = results.length > pageLimit;
        // Re-probe the bounded time index once the identity fallback lands in a
        // full page with distinct timestamps while raw-window budget remains.
        if (
          batchHasMore &&
          rows.length === pageLimit &&
          rows[0].stored_at_ms !== rows[rows.length - 1].stored_at_ms &&
          rawRowsScanned < PENDING_MAX_RAW_ROWS
        ) {
          useIdentityIndex = false;
        }
      }

      const slice = rows.slice(0, remainingBudget);
      const truncatedByBudget = rows.length > slice.length;
      // oxlint-disable-next-line no-await-in-loop -- the reviewed set filters this slice only.
      const reviewed = await reviewedRunIds(
        env.REVIEWS_DB,
        query.rev,
        slice.map((row) => row.run_id)
      );
      for (const [index, row] of slice.entries()) {
        last = row;
        scanned++;
        if (!reviewed.has(row.run_id)) pending.push(row);
        if (pending.length === query.limit) {
          if (truncatedByBudget || index < slice.length - 1) {
            hasMore = true;
          } else if (batchHasMore && nextFloorCursor !== null) {
            hasMore =
              floorHasKnownEligible ||
              // oxlint-disable-next-line no-await-in-loop -- single boundary lookahead before returning.
              (await env.DB.prepare(PENDING_EXISTS_AT_OR_BELOW)
                .bind(sinceMs, nextFloorCursor.storedAtMs)
                .first<{ found: number }>()) !== null;
          } else {
            hasMore = batchHasMore;
          }
          break scan;
        }
      }
      const hitRequestCap =
        scanned >= PENDING_MAX_CANDIDATES ||
        (rawRowsScanned >= PENDING_MAX_RAW_ROWS && last !== null);
      if (truncatedByBudget) {
        hasMore = true;
      } else if (hitRequestCap && batchHasMore && nextFloorCursor !== null) {
        hasMore =
          floorHasKnownEligible ||
          // oxlint-disable-next-line no-await-in-loop -- single boundary lookahead at request budget cap.
          (await env.DB.prepare(PENDING_EXISTS_AT_OR_BELOW)
            .bind(sinceMs, nextFloorCursor.storedAtMs)
            .first<{ found: number }>()) !== null;
      } else {
        hasMore = batchHasMore;
      }
      if (!hasMore || last === null) break;
      scanCursor = nextFloorCursor ?? {
        storedAtMs: last.stored_at_ms,
        runId: last.run_id
      };
    }
  } catch {
    throw apiError('storage_unavailable', 'Pending review query failed');
  }
  const downloads = await signDownloadPage(
    createBundleDownloadSigner(env),
    pending.map((row) => row.object_key),
    now,
    'Bundle URL signing failed'
  );
  return {
    reviews: pending.map((row, index) => ({
      bundle_id: row.bundle_id,
      run_id: row.run_id,
      stored_at_ms: row.stored_at_ms,
      hero: row.hero,
      download_url: downloads[index].url,
      download_url_expires_at_ms: downloads[index].expiresAtMs
    })),
    next_cursor:
      hasMore && last !== null
        ? { after_stored_at_ms: last.stored_at_ms, after_run_id: last.run_id }
        : null,
    has_more: hasMore && last !== null
  };
}

async function gunzipJson(bytes: Uint8Array): Promise<unknown> {
  const reader = new Response(bytes)
    .body!.pipeThrough(new DecompressionStream('gzip'))
    .getReader();
  const chunks: Uint8Array[] = [];
  let length = 0;
  try {
    for (;;) {
      // oxlint-disable-next-line no-await-in-loop -- a stream reads in order.
      const { value, done } = await reader.read();
      if (done) break;
      length += value.length;
      if (length > REVIEW_JSON_MAX_BYTES) throw new Error('Review too large');
      chunks.push(value);
    }
  } finally {
    await reader.cancel().catch(() => undefined);
  }
  const json = new Uint8Array(length);
  let offset = 0;
  for (const chunk of chunks) {
    json.set(chunk, offset);
    offset += chunk.length;
  }
  return JSON.parse(new TextDecoder().decode(json));
}

/** The stored review of one Run as the website reads it, or null without one. */
export async function loadRunReview(db: D1Database, runId: string) {
  let row: {
    hero: string;
    stored_at_ms: number;
    payload_gz: ArrayBuffer | number[];
  } | null;
  try {
    row = await db
      .prepare(
        `SELECT hero, stored_at_ms, payload_gz
         FROM run_choice_reviews
         WHERE run_id = ?1`
      )
      .bind(runId)
      .first();
  } catch {
    throw apiError('storage_unavailable', 'Review storage is unavailable');
  }
  if (row === null) return null;
  return {
    ...(await readReviewPayload(row.payload_gz)),
    runId,
    hero: row.hero,
    storedAtMs: row.stored_at_ms
  };
}

async function readReviewPayload(bytes: ArrayBuffer | number[]) {
  let payload: unknown;
  try {
    payload = await gunzipJson(new Uint8Array(bytes));
  } catch {
    logError('review.payload_failure', { reason: 'parse_failed' });
    throw apiError('internal_error', 'Stored review is unreadable');
  }
  const parsed = PublicReviewPayload.safeParse(payload);
  if (!parsed.success) {
    logError('review.payload_failure', { reason: 'schema_invalid' });
    throw apiError('internal_error', 'Stored review is unreadable');
  }
  return parsed.data;
}

function newShareId(): string {
  const alphabet =
    '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz';
  let id = '';
  for (;;) {
    for (const byte of crypto.getRandomValues(new Uint8Array(16))) {
      if (byte >= 248) continue;
      id += alphabet[byte % 62];
      if (id.length === 10) return id;
    }
  }
}

export async function mintReviewShare(
  db: D1Database,
  ownerId: string,
  record: {
    run_id: string;
    hero: string | null;
    victories: number | null;
    losses: number | null;
    prestige: number | null;
    days: number | null;
  }
): Promise<{ shareId: string; expiresAtMs: number } | null> {
  const now = Date.now();
  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      // The transaction rotates expired or transferred IDs and returns the winning ID on concurrent mints.
      // oxlint-disable-next-line no-await-in-loop -- retry only a random ID collision.
      const [, , share] = await db.batch<{
        shareId: string;
        expiresAtMs: number;
      }>([
        db
          .prepare(
            'DELETE FROM review_shares WHERE run_id = ?1 AND (expires_at_ms <= ?2 OR owner_account_id <> ?3)'
          )
          .bind(record.run_id, now, ownerId),
        db
          .prepare(`INSERT INTO review_shares
          (share_id, run_id, owner_account_id, hero, wins, losses, prestige, days, created_at_ms, expires_at_ms)
          SELECT ?1, run_id, ?3, COALESCE(?4, hero), ?5, ?6, ?7, ?8, ?9, ?10
          FROM run_choice_reviews WHERE run_id = ?2
          ON CONFLICT(run_id) DO NOTHING`)
          .bind(
            newShareId(),
            record.run_id,
            ownerId,
            record.hero,
            record.victories,
            record.losses,
            record.prestige,
            record.days,
            now,
            now + REVIEW_SHARE_TTL_MS
          ),
        db
          .prepare(`SELECT share_id AS shareId, expires_at_ms AS expiresAtMs FROM review_shares
          WHERE run_id = ?1 AND owner_account_id = ?2`)
          .bind(record.run_id, ownerId)
      ]);
      return share.results[0] ?? null;
    } catch (error) {
      if (!(
        error instanceof Error &&
        error.message.includes(
          'UNIQUE constraint failed: review_shares.share_id'
        )
      ))
        break;
    }
  }
  throw apiError('storage_unavailable', 'Review sharing is unavailable');
}

const ACHIEVEMENTS_QUERY_CHUNK_SIZE = 80;

async function creditReviewChunk(
  db: D1Database,
  accountId: string,
  runIds: readonly string[]
): Promise<void> {
  const { results } = await db
    .prepare(`SELECT run_id FROM account_review_achievement_runs
      WHERE account_id = ? AND run_id IN (${runIds.map(() => '?').join(',')})`)
    .bind(accountId, ...runIds)
    .all<{ run_id: string }>();
  const credited = new Set(results.map(({ run_id }) => run_id));
  const pending = runIds.filter((id) => !credited.has(id));
  if (pending.length === 0) return;

  const placeholders = pending.map(() => '?').join(',');
  // Recheck the markers inside the transaction. Counts and markers commit together.
  await db.batch([
    db
      .prepare(`WITH reviews AS (
        SELECT run_id, title, badges_json, stored_at_ms FROM run_choice_reviews r
        WHERE r.run_id IN (${placeholders}) AND NOT EXISTS (
          SELECT 1 FROM account_review_achievement_runs m
          WHERE m.account_id = ? AND m.run_id = r.run_id
        )
      ), awards AS (
        SELECT run_id, 'title' AS kind, title AS achievement_id, stored_at_ms FROM reviews
        WHERE title IS NOT NULL AND title != ''
        UNION
        SELECT run_id, 'badge', badge.value, stored_at_ms FROM reviews,
          json_each(CASE WHEN NOT json_valid(badges_json) THEN NULL
            WHEN json_type(badges_json) = 'array' THEN badges_json END) badge
        WHERE badge.type = 'text' AND badge.value != ''
      )
      INSERT INTO account_review_achievements
        (account_id, kind, achievement_id, count, first_earned_at_ms, last_earned_at_ms)
      SELECT ?, kind, achievement_id, COUNT(*), MIN(stored_at_ms), MAX(stored_at_ms)
      FROM awards GROUP BY kind, achievement_id
      ON CONFLICT(account_id, kind, achievement_id) DO UPDATE SET
        count = count + excluded.count,
        first_earned_at_ms = MIN(first_earned_at_ms, excluded.first_earned_at_ms),
        last_earned_at_ms = MAX(last_earned_at_ms, excluded.last_earned_at_ms)`)
      .bind(...pending, accountId, accountId),
    db
      .prepare(`INSERT OR IGNORE INTO account_review_achievement_runs (account_id, run_id, counted_at_ms)
      SELECT ?, run_id, ? FROM run_choice_reviews WHERE run_id IN (${placeholders})`)
      .bind(accountId, Date.now(), ...pending)
  ]);
}

export async function syncAccountReviewAchievements(
  db: D1Database,
  accountId: string,
  eligibleRunIds: readonly string[]
): Promise<void> {
  for (
    let i = 0;
    i < eligibleRunIds.length;
    i += ACHIEVEMENTS_QUERY_CHUNK_SIZE
  ) {
    const chunk = eligibleRunIds.slice(i, i + ACHIEVEMENTS_QUERY_CHUNK_SIZE);
    await creditReviewChunk(db, accountId, chunk);
  }
}

export async function readAccountReviewAchievements(
  db: D1Database,
  accountId: string,
  eligibleRunIds: readonly string[]
): Promise<ReviewAchievementsResponse> {
  try {
    await syncAccountReviewAchievements(db, accountId, eligibleRunIds);
    const [runs, achievements] = (await db.batch([
      db
        .prepare(
          'SELECT COUNT(*) AS n FROM account_review_achievement_runs WHERE account_id = ?'
        )
        .bind(accountId),
      db
        .prepare(
          'SELECT kind, achievement_id, count FROM account_review_achievements WHERE account_id = ?'
        )
        .bind(accountId)
    ])) as [
      D1Result<{ n: number }>,
      D1Result<{
        kind: 'title' | 'badge';
        achievement_id: string;
        count: number;
      }>
    ];
    const titles = new Map<string, number>();
    const badges = new Map<string, number>();
    for (const { kind, achievement_id, count } of achievements.results) {
      (kind === 'title' ? titles : badges).set(achievement_id, count);
    }
    return {
      totalReviewed: runs.results[0].n,
      titles: Object.fromEntries(titles),
      badges: Object.fromEntries(badges)
    };
  } catch {
    throw apiError('storage_unavailable', 'Review storage is unavailable');
  }
}

export async function loadSharedReview(db: D1Database, shareId: string) {
  let row: {
    hero: string;
    wins: number | null;
    losses: number | null;
    prestige: number | null;
    days: number | null;
    storedAtMs: number;
    expiresAtMs: number;
    payload_gz: ArrayBuffer | number[];
  } | null;
  try {
    row = await db
      .prepare(`SELECT s.hero, s.wins, s.losses, s.prestige, s.days, r.stored_at_ms AS storedAtMs,
      s.expires_at_ms AS expiresAtMs, r.payload_gz
      FROM review_shares s JOIN run_choice_reviews r ON r.run_id = s.run_id
      WHERE s.share_id = ?1 AND s.expires_at_ms > ?2`)
      .bind(shareId, Date.now())
      .first();
  } catch {
    throw apiError('storage_unavailable', 'Review storage is unavailable');
  }
  if (row === null) return null;
  const { payload_gz, ...summary } = row;
  return { ...(await readReviewPayload(payload_gz)), shareId, ...summary };
}
