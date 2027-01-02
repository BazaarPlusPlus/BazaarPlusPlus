import { legacy, linkBotIdentities } from './fixtures/bot-identity';
import { env } from 'cloudflare:test';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

import { commitBundle } from '../src/modules/bundle-commit';
import worker from '../src/index';
import { sha256Hex } from '../src/modules/account-crypto';
import { dispatchDueGhostNotifications } from '../src/modules/apns-dispatcher';
import { pruneExpiredPushState } from '../src/modules/d1-retention';
import { enqueueApprovedBundleNotifications } from '../src/modules/ghost-push-gate';
import { bundleData } from './fixtures/bundle';
import { ghostHeaders } from './fixtures/ghost';
import { signGhostSessionToken } from '../src/modules/ghost-session';
import { handleWebApiRequest } from '../src/modules/web-account-api';
import { seedBundleBacklog } from './fixtures/backlog';
import { type RecordedD1Query, recordD1 } from './fixtures/d1';

const NOW = 1_785_628_800_000;
const AVAILABLE = NOW - 120_000;
const BUNDLE_ID = '01J00000000000000000000001';

function query(queries: RecordedD1Query[], pattern: RegExp): RecordedD1Query {
  const found = queries.filter(({ sql }) =>
    pattern.test(sql.replace(/\s+/g, ' ').trim())
  );
  expect(found, `Executed D1 query matching ${pattern}`).toHaveLength(1);
  return found[0];
}

async function plan({
  sql,
  bindings
}: Pick<RecordedD1Query, 'sql' | 'bindings'>): Promise<string> {
  const result = await env.DB.prepare(`EXPLAIN QUERY PLAN ${sql}`)
    .bind(...bindings)
    .all<{ detail: string }>();
  return result.results.map(({ detail }) => detail).join('\n');
}

function collectionRequest(
  afterId?: string,
  path = '/bundles',
  token?: string
): Request {
  const url = new URL(`https://worker.test${path}`);
  url.searchParams.set('available_from_ms', String(AVAILABLE));
  url.searchParams.set('limit', '50');
  if (afterId !== undefined) {
    url.searchParams.set('after_available_at_ms', String(AVAILABLE));
    url.searchParams.set('after_bundle_id', afterId);
  }
  return new Request(url, {
    headers: { Authorization: `Bearer ${token ?? env.BUNDLE_SYNC_TOKEN}` }
  });
}

beforeEach(() => {
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
});
afterEach(() => vi.restoreAllMocks());

describe('schema query plans', () => {
  test('inbox insertion checks cooldown through the pair index', async () => {
    const { descriptor, digest } = await bundleData({
      opponentAccountId: 'receiver-23',
      battleId: 'battle-77'
    });
    await env.DB.prepare(
      "INSERT INTO bundle_uploaders (player_account_id) VALUES ('receiver-23')"
    ).run();
    await commitBundle(env.DB, descriptor, digest, {
      storedAtMs: NOW,
      availableAtMs: NOW
    });
    const queries = recordD1(env.DB, { includeFirst: true });
    await enqueueApprovedBundleNotifications(
      env.DB,
      descriptor,
      ['battle-77'],
      NOW
    );
    const insert = query(queries, /INSERT INTO ghost_inbox/);
    const detail = await plan(insert);
    expect(detail).toContain(
      'SEARCH ghost_inbox USING COVERING INDEX idx_ghost_inbox_pair_created'
    );
    expect(detail).not.toContain('SCAN ghost_inbox');
  });

  test('Bundle deletion looks up Ghost children through their foreign-key index', async () => {
    const detail = await plan({
      sql: 'DELETE FROM bundles WHERE bundle_id = ?1',
      bindings: [BUNDLE_ID]
    });
    expect(detail).toContain('idx_ghost_summaries_bundle');
    expect(detail).not.toContain('SCAN ghost_battle_summaries');
  });
});

test('keyset, BazaarDB, and Ghost reads stay bounded with a large live backlog', async () => {
  await seedBundleBacklog(env.DB, 2000, AVAILABLE);

  const queries = recordD1(env.DB);
  const response = await worker.fetch(
    collectionRequest(`01J9${String(1948).padStart(22, '0')}`),
    env
  );
  const page = await response.json<{
    items: unknown[];
    next_after: { available_at_ms: number; bundle_id: string } | null;
  }>();
  expect(page.items).toHaveLength(50);
  expect(page.next_after).toEqual({
    available_at_ms: AVAILABLE,
    bundle_id: `01J9${String(1998).padStart(22, '0')}`
  });
  const collection = query(queries, /^SELECT .* FROM bundles /).result;
  expect(collection.results).toHaveLength(51);
  expect(collection.meta.rows_read).toBeLessThan(100);

  const feedResponse = await worker.fetch(
    collectionRequest(
      `01J9${String(1798).padStart(22, '0')}`,
      '/bazaardb/bundles',
      env.BAZAARDB_DELIVERY_TOKEN
    ),
    env
  );
  const feedPage = await feedResponse.json<{
    items: Array<{ bundle_id: string }>;
    next_after: { available_at_ms: number; bundle_id: string } | null;
  }>();
  expect(feedPage.items).toHaveLength(50);
  expect(feedPage.items[0].bundle_id).toBe(
    `01J9${String(1800).padStart(22, '0')}`
  );
  expect(feedPage.next_after).toEqual({
    available_at_ms: AVAILABLE,
    bundle_id: `01J9${String(1898).padStart(22, '0')}`
  });
  const feed = query(queries, /^SELECT .* AND has_screenshot = 1 /).result;
  expect(feed.results).toHaveLength(51);
  expect(feed.meta.rows_read).toBeLessThan(150);

  await env.DB.prepare(
    `
    INSERT INTO ghost_battle_summaries (
      uploader_account_id, battle_id, bundle_id, opponent_account_id,
      recorded_at_ms, is_final_battle, day, hour, result, winner_combatant_id, player_display_name,
      object_key
    )
    SELECT 'backlog-uploader', 'battle-' || bundle_id, bundle_id,
      CASE WHEN bundle_id < '01J9' || printf('%022d', 20) THEN 'plan-opponent' ELSE 'bystander' END,
      available_at_ms, 0, 1, 1, 'win', 'Player', 'Uploader', object_key
    FROM bundles WHERE uploader_account_id = 'backlog-uploader'
  `
  ).run();
  const ghosts = await worker.fetch(
    new Request(
      'https://worker.test/ghost-battles?player_account_id=plan-opponent',
      { headers: await ghostHeaders('plan-opponent') }
    ),
    {
      ...env,
      GHOST_BATTLE_RATE_LIMITER: { limit: async () => ({ success: true }) }
    }
  );
  expect((await ghosts.json<{ battles: unknown[] }>()).battles).toHaveLength(
    20
  );
  const ghost = query(
    queries,
    /^SELECT .* FROM ghost_battle_summaries /
  ).result;
  expect(ghost.meta.rows_read).toBeLessThan(20 + 10);
});

test('a linked account reads its records by a seek on its uploader index', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await seedBundleBacklog(env.DB, 500, NOW - 60_000);
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = 'someone-else'
     WHERE bundle_id < '01J9' || printf('%022d', 200)`
  ).run();
  await env.DB.prepare(
    `UPDATE bundles SET ended_at_ms = stored_at_ms,
       stored_at_ms = CASE WHEN bundle_id < '01J9' || printf('%022d', 400)
         THEN ?1 ELSE stored_at_ms END`
  )
    .bind(NOW - 10 * 24 * 60 * 60 * 1000)
    .run();
  const session = 'A'.repeat(43);
  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO bpp_accounts (account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms)
       VALUES ('plan-account', 'plan@example.com', 'x', 'backlog-uploader', 1, 1, 1)`
    ),
    env.DB.prepare(
      `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
       VALUES (?1, 'plan-account', 1, ?2)`
    ).bind(await sha256Hex(session), NOW + 60_000)
  ]);

  const queries = recordD1(env.DB);
  const response = await handleWebApiRequest(
    new Request('https://bazaarplusplus.com/api/runs', {
      headers: { Cookie: `__Host-bpp_session=${session}` }
    }),
    env
  );
  expect((await response.json<{ runs: unknown[] }>()).runs).toHaveLength(100);
  const records = query(
    queries,
    /FROM bundles INDEXED BY idx_bundles_uploader_stored/
  );
  expect(records.result.meta.rows_read).toBeLessThan(110);
  expect(await plan(records)).toContain(
    'idx_bundles_uploader_stored (uploader_account_id=? AND stored_at_ms>?)'
  );
});

test('an upgraded dual-identity account reads its records by index seeks on its uploader index', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await env.DB.prepare(`DELETE FROM bpp_web_sessions`).run();
  await env.DB.prepare(`DELETE FROM bpp_accounts`).run();
  await seedBundleBacklog(env.DB, 1000, NOW - 60_000);
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = 'someone-else'
     WHERE bundle_id < '01J9' || printf('%022d', 900)`
  ).run();
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = '11111111-2222-3333-4444-555555555555'
     WHERE bundle_id >= '01J9' || printf('%022d', 900)
       AND bundle_id < '01J9' || printf('%022d', 950)`
  ).run();
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = '9007199254740993'
     WHERE bundle_id >= '01J9' || printf('%022d', 950)`
  ).run();
  await env.DB.prepare(`UPDATE bundles SET ended_at_ms = stored_at_ms`).run();

  const session = 'B'.repeat(43);
  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO bpp_accounts (account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms)
       VALUES ('plan-dual', 'dual@example.com', 'x', '9007199254740993', 1, 1, 1)`
    ),
    env.DB.prepare(
      `INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
       VALUES ('11111111-2222-3333-4444-555555555555', 'plan-dual', 1)`
    ),
    env.DB.prepare(
      `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
       VALUES (?1, 'plan-dual', 1, ?2)`
    ).bind(await sha256Hex(session), NOW + 60_000)
  ]);

  const queries = recordD1(env.DB);
  const response = await handleWebApiRequest(
    new Request('https://bazaarplusplus.com/api/runs', {
      headers: { Cookie: `__Host-bpp_session=${session}` }
    }),
    env
  );
  expect((await response.json<{ runs: unknown[] }>()).runs).toHaveLength(100);
  const records = query(
    queries,
    /FROM bundles INDEXED BY idx_bundles_uploader_stored/
  );
  // 100 index+row reads + 100 temp B-tree merge reads for ORDER BY across 2 IDs;
  // the 900 unrelated rows from other uploaders are never scanned.
  expect(records.result.meta.rows_read).toBeLessThan(250);

  // Account identities are joined onto the session query: only 2 D1 queries total
  // (session+identities and bundles), with no separate bpp_account_game_identities round-trip.
  expect(queries).toHaveLength(2);
  const sessionQuery = query(
    queries,
    /FROM bpp_web_sessions AS s .* LEFT JOIN bpp_account_game_identities AS i/
  );
  expect(await plan(sessionQuery)).toContain(
    'idx_bpp_account_game_identities_account'
  );
});

test('run payload lookup resolves dual-identity session and bundle in two D1 queries without a separate identity round-trip', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await env.DB.prepare(`DELETE FROM bpp_web_sessions`).run();
  await env.DB.prepare(`DELETE FROM bpp_accounts`).run();
  await seedBundleBacklog(env.DB, 10, NOW - 60_000);
  await env.DB.prepare(
    `UPDATE bundles
     SET uploader_account_id = '11111111-2222-3333-4444-555555555555',
         ended_at_ms = stored_at_ms,
         run_offset = 0,
         run_length = 4
     WHERE run_id = 'backlog-0'`
  ).run();
  const payloadKey = `bundles/2026-08-02/01J9${String(0).padStart(22, '0')}.bundle`;
  await env.BUNDLE_BUCKET.put(payloadKey, new Uint8Array([1, 2, 3, 4]));

  const session = 'C'.repeat(43);
  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO bpp_accounts (account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms)
       VALUES ('plan-payload', 'payload@example.com', 'x', '9007199254740994', 1, 1, 1)`
    ),
    env.DB.prepare(
      `INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
       VALUES ('11111111-2222-3333-4444-555555555555', 'plan-payload', 1)`
    ),
    env.DB.prepare(
      `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
       VALUES (?1, 'plan-payload', 1, ?2)`
    ).bind(await sha256Hex(session), NOW + 60_000)
  ]);

  const preparedSql: string[] = [];
  const origPrepare = env.DB.prepare.bind(env.DB);
  vi.spyOn(env.DB, 'prepare').mockImplementation((sql: string) => {
    preparedSql.push(sql.replace(/\s+/g, ' ').trim());
    return origPrepare(sql);
  });

  const payloadResponse = await handleWebApiRequest(
    new Request('https://bazaarplusplus.com/api/runs/backlog-0/payload', {
      headers: { Cookie: `__Host-bpp_session=${session}` }
    }),
    env
  );
  expect(payloadResponse.status).toBe(200);
  expect(new Uint8Array(await payloadResponse.arrayBuffer())).toEqual(
    new Uint8Array([1, 2, 3, 4])
  );
  expect(preparedSql).toHaveLength(2);
  expect(preparedSql[0]).toMatch(
    /FROM bpp_web_sessions AS s .* LEFT JOIN bpp_account_game_identities AS i/
  );
  expect(preparedSql[1]).toMatch(/FROM bundles WHERE run_id = /);
});

test('pending review discovery stays bounded on sparse linked identities over a large backlog', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await env.DB.prepare(`DELETE FROM bpp_web_sessions`).run();
  await env.DB.prepare(`DELETE FROM bpp_accounts`).run();
  await seedBundleBacklog(env.DB, 2000, NOW - 60_000);
  // Spread timestamps across the backlog so newest rows are unlinked and the
  // 10 eligible bundles sit at the oldest end of the 2,000-row window.
  await env.DB.prepare(
    `UPDATE bundles
     SET uploader_account_id = 'unlinked-player',
         stored_at_ms = ?1 + CAST(substr(bundle_id, 5) AS INTEGER),
         ended_at_ms = ?1 + CAST(substr(bundle_id, 5) AS INTEGER)`
  )
    .bind(NOW - 60_000)
    .run();
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = '33333333-4444-5555-6666-777777777777'
     WHERE bundle_id < '01J9' || printf('%022d', 5)`
  ).run();
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = '9007199254740999'
     WHERE bundle_id >= '01J9' || printf('%022d', 5)
       AND bundle_id < '01J9' || printf('%022d', 10)`
  ).run();
  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO bpp_accounts (account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms)
       VALUES ('plan-pending', 'pending@example.com', 'x', '9007199254740999', 1, 1, 1)`
    ),
    env.DB.prepare(
      `INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
       VALUES ('33333333-4444-5555-6666-777777777777', 'plan-pending', 1)`
    )
  ]);

  const queries = recordD1(env.DB);
  const response = await worker.fetch(
    new Request(
      'https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50',
      { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
    ),
    env
  );
  expect(response.status).toBe(200);
  const body = await response.json<{ reviews: Array<{ run_id: string }> }>();
  expect(body.reviews).toHaveLength(10);
  expect(new Set(body.reviews.map((r) => r.run_id)).size).toBe(10);

  const totalRowsRead = queries.reduce(
    (sum, item) => sum + (item.result.meta.rows_read ?? 0),
    0
  );
  // Bounded probe (~300 raw rows) + identity fallback (~10 eligible rows);
  // never scans the 1,990 unlinked rows.
  expect(totalRowsRead).toBeLessThan(800);
});

test('pending review discovery stays bounded across multi-page scans on a dense eligible backlog', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await env.DB.prepare(`DELETE FROM bpp_web_sessions`).run();
  await env.DB.prepare(`DELETE FROM bpp_accounts`).run();
  await env.REVIEWS_DB.prepare(`DELETE FROM run_choice_reviews`).run();

  const base = NOW - 3_600_000;
  // Seed 500 linked accounts (each with a primary SDK ID + preserved legacy UUID)
  // and 5,000 eligible Bundles spread across both identities, with all but the oldest 3 reviewed.
  await env.DB.batch([
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 499)
       INSERT INTO bpp_accounts (
         account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms
       )
       SELECT 'dense-' || n, 'dense-' || n || '@example.com', 'x', CAST(100000 + n AS TEXT), 1, 1, 1
       FROM seq`
    ),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 499)
       INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
       SELECT '00000000-0000-0000-0000-' || printf('%012d', n), 'dense-' || n, 1
       FROM seq`
    ),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 4999)
       INSERT INTO bundles (
         bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
         object_bytes, client_created_at_ms, stored_at_ms, available_at_ms,
         has_screenshot, ended_at_ms
       )
       SELECT '01J8' || printf('%022d', n),
              'dense-run-' || printf('%04d', n),
              CASE WHEN (n % 2) = 0
                THEN CAST(100000 + (n % 500) AS TEXT)
                ELSE '00000000-0000-0000-0000-' || printf('%012d', n % 500)
              END,
              'bundles/2026-08-01/01J8' || printf('%022d', n) || '.bundle',
              printf('%064d', 0), 100, ?1 + n, ?1 + n, ?1 + n, 0, ?1 + n
       FROM seq`
    ).bind(base)
  ]);
  await env.REVIEWS_DB.prepare(
    `WITH RECURSIVE seq(n) AS (VALUES(3) UNION ALL SELECT n + 1 FROM seq WHERE n < 4999)
     INSERT INTO run_choice_reviews (
       run_id, hero, rev, badges_json, stored_at_ms, payload_gz, updated_at_ms
     )
     SELECT 'dense-run-' || printf('%04d', n), 'Vanessa', '1', '[]', ?1, x'00', ?1
     FROM seq`
  )
    .bind(NOW)
    .run();

  const queries = recordD1(env.DB);
  const firstResp = await worker.fetch(
    new Request(
      'https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50',
      { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
    ),
    env
  );
  expect(firstResp.status).toBe(200);
  const first = await firstResp.json<{
    reviews: Array<{ run_id: string }>;
    has_more: boolean;
    next_cursor: { after_stored_at_ms: number; after_run_id: string } | null;
  }>();
  expect(first.reviews).toEqual([]);
  expect(first.has_more).toBe(true);
  expect(first.next_cursor).toEqual({
    after_stored_at_ms: base + 3000,
    after_run_id: 'dense-run-3000'
  });

  const totalRowsRead = queries.reduce(
    (sum, item) => sum + (item.result.meta.rows_read ?? 0),
    0
  );
  // Bounded flat time-order windows scan ~2,100 raw rows + identity probes across
  // the 2,000-candidate budget, never sorting the 5,000-row eligible backlog per page.
  expect(totalRowsRead).toBeLessThan(8_000);

  // Resume through the remaining pages and verify the oldest 3 unreviewed runs are reached cleanly.
  const secondResp = await worker.fetch(
    new Request(
      `https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50&after_stored_at_ms=${first.next_cursor!.after_stored_at_ms}&after_run_id=${first.next_cursor!.after_run_id}`,
      { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
    ),
    env
  );
  expect(secondResp.status).toBe(200);
  const second = await secondResp.json<{
    reviews: Array<{ run_id: string }>;
    has_more: boolean;
    next_cursor: { after_stored_at_ms: number; after_run_id: string } | null;
  }>();
  expect(second.reviews).toEqual([]);
  expect(second.has_more).toBe(true);
  expect(second.next_cursor).toEqual({
    after_stored_at_ms: base + 1000,
    after_run_id: 'dense-run-1000'
  });

  const thirdResp = await worker.fetch(
    new Request(
      `https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50&after_stored_at_ms=${second.next_cursor!.after_stored_at_ms}&after_run_id=${second.next_cursor!.after_run_id}`,
      { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
    ),
    env
  );
  expect(thirdResp.status).toBe(200);
  const third = await thirdResp.json<{
    reviews: Array<{ run_id: string }>;
    has_more: boolean;
    next_cursor: unknown;
  }>();
  expect(third.reviews.map((r) => r.run_id)).toEqual([
    'dense-run-0002',
    'dense-run-0001',
    'dense-run-0000'
  ]);
  expect(third.has_more).toBe(false);
  expect(third.next_cursor).toBeNull();
});

test('pending review discovery re-enters bounded time scanning after crossing multiple unlinked gaps', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await env.DB.prepare(`DELETE FROM bpp_web_sessions`).run();
  await env.DB.prepare(`DELETE FROM bpp_accounts`).run();
  await env.REVIEWS_DB.prepare(`DELETE FROM run_choice_reviews`).run();

  const base = NOW - 3_600_000;
  // 500 dual-identity accounts, 5,000 older dense eligible bundles (n=0..4999)
  // preceded by three groups of 100 eligible + 300 unlinked bursts (n=5000..6199).
  await env.DB.batch([
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 499)
       INSERT INTO bpp_accounts (
         account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms
       )
       SELECT 'mix-' || n, 'mix-' || n || '@example.com', 'x', CAST(200000 + n AS TEXT), 1, 1, 1
       FROM seq`
    ),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 499)
       INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
       SELECT '11111111-0000-0000-0000-' || printf('%012d', n), 'mix-' || n, 1
       FROM seq`
    ),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 6199)
       INSERT INTO bundles (
         bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
         object_bytes, client_created_at_ms, stored_at_ms, available_at_ms,
         has_screenshot, ended_at_ms
       )
       SELECT '01J6' || printf('%022d', n),
              'mix-run-' || printf('%04d', n),
              CASE
                WHEN n >= 5000 AND ((n - 5000) % 400) >= 100 THEN 'unlinked-burst'
                WHEN (n % 2) = 0 THEN CAST(200000 + (n % 500) AS TEXT)
                ELSE '11111111-0000-0000-0000-' || printf('%012d', n % 500)
              END,
              'bundles/2026-08-01/01J6' || printf('%022d', n) || '.bundle',
              printf('%064d', 0), 100, ?1 + n, ?1 + n, ?1 + n, 0, ?1 + n
       FROM seq`
    ).bind(base)
  ]);
  await env.REVIEWS_DB.prepare(
    `WITH RECURSIVE seq(n) AS (VALUES(3) UNION ALL SELECT n + 1 FROM seq WHERE n < 6199)
     INSERT INTO run_choice_reviews (
       run_id, hero, rev, badges_json, stored_at_ms, payload_gz, updated_at_ms
     )
     SELECT 'mix-run-' || printf('%04d', n), 'Vanessa', '1', '[]', ?1, x'00', ?1
     FROM seq`
  )
    .bind(NOW)
    .run();

  const queries = recordD1(env.DB);
  const firstResp = await worker.fetch(
    new Request(
      'https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50',
      { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
    ),
    env
  );
  expect(firstResp.status).toBe(200);
  const first = await firstResp.json<{
    reviews: Array<{ run_id: string }>;
    has_more: boolean;
    next_cursor: { after_stored_at_ms: number; after_run_id: string } | null;
  }>();
  expect(first.reviews).toEqual([]);
  expect(first.has_more).toBe(true);
  // 300 eligible in the 3 leading groups + 1,700 from the dense 5,000-row tail -> stops at n = 3300.
  expect(first.next_cursor).toEqual({
    after_stored_at_ms: base + 3300,
    after_run_id: 'mix-run-3300'
  });

  const totalRowsRead = queries.reduce(
    (sum, item) => sum + (item.result.meta.rows_read ?? 0),
    0
  );
  // Three identity jumps over the leading gaps + bounded time windows across the 5,000-row dense tail
  // (never 20 repeated global sorts over all 5,300 eligible rows, which would exceed 110,000 rows_read).
  expect(totalRowsRead).toBeLessThan(65_000);
});

test('pending review discovery enforces its raw time-window budget at threshold density and resumes cleanly', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await env.DB.prepare(`DELETE FROM bpp_web_sessions`).run();
  await env.DB.prepare(`DELETE FROM bpp_accounts`).run();
  await env.REVIEWS_DB.prepare(`DELETE FROM run_choice_reviews`).run();

  const base = NOW - 3_600_000;
  // 20 eligible reviewed rows per 299 distinct timestamps across 9,000 rows (~600 eligible total),
  // with the oldest 2 eligible rows unreviewed (n=0, n=1).
  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO bpp_accounts (
         account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms
       ) VALUES ('thresh-acc', 'thresh@example.com', 'x', '300001', 1, 1, 1)`
    ),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 8999)
       INSERT INTO bundles (
         bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
         object_bytes, client_created_at_ms, stored_at_ms, available_at_ms,
         has_screenshot, ended_at_ms
       )
       SELECT '01J5' || printf('%022d', n),
              'thresh-run-' || printf('%04d', n),
              CASE WHEN (n % 299) < 20 THEN '300001' ELSE 'unlinked-filler' END,
              'bundles/2026-08-01/01J5' || printf('%022d', n) || '.bundle',
              printf('%064d', 0), 100, ?1 + n, ?1 + n, ?1 + n, 0, ?1 + n
       FROM seq`
    ).bind(base)
  ]);
  await env.REVIEWS_DB.prepare(
    `WITH RECURSIVE seq(n) AS (VALUES(2) UNION ALL SELECT n + 1 FROM seq WHERE n < 8999)
     INSERT INTO run_choice_reviews (
       run_id, hero, rev, badges_json, stored_at_ms, payload_gz, updated_at_ms
     )
     SELECT 'thresh-run-' || printf('%04d', n), 'Vanessa', '1', '[]', ?1, x'00', ?1
     FROM seq
     WHERE (n % 299) < 20`
  )
    .bind(NOW)
    .run();

  const queries = recordD1(env.DB);
  const firstResp = await worker.fetch(
    new Request(
      'https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50',
      { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
    ),
    env
  );
  expect(firstResp.status).toBe(200);
  const first = await firstResp.json<{
    reviews: Array<{ run_id: string }>;
    has_more: boolean;
    next_cursor: { after_stored_at_ms: number; after_run_id: string } | null;
  }>();
  expect(first.reviews).toEqual([]);
  expect(first.has_more).toBe(true);
  expect(first.next_cursor).not.toBeNull();
  // Capped at 20 time windows (6,000 raw rows) instead of scanning all 9,000+ raw rows.
  const timeWindowQueries = queries.filter(({ sql }) =>
    sql.includes('idx_bundles_stored_retention')
  );
  expect(timeWindowQueries.length).toBeLessThanOrEqual(20);
  const totalRowsRead = queries.reduce(
    (sum, item) => sum + (item.result.meta.rows_read ?? 0),
    0
  );
  expect(totalRowsRead).toBeLessThan(12_000);

  // Resuming from next_cursor reaches the oldest 2 unreviewed runs with no gap.
  const secondResp = await worker.fetch(
    new Request(
      `https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50&after_stored_at_ms=${first.next_cursor!.after_stored_at_ms}&after_run_id=${first.next_cursor!.after_run_id}`,
      { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
    ),
    env
  );
  expect(secondResp.status).toBe(200);
  const second = await secondResp.json<{
    reviews: Array<{ run_id: string }>;
    has_more: boolean;
    next_cursor: unknown;
  }>();
  expect(second.reviews.map((r) => r.run_id)).toEqual([
    'thresh-run-0001',
    'thresh-run-0000'
  ]);
  expect(second.has_more).toBe(false);
  expect(second.next_cursor).toBeNull();
});

test('pending review discovery stops at the raw time-window budget even when the final window falls below the sparse threshold', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await env.DB.prepare(`DELETE FROM bpp_web_sessions`).run();
  await env.DB.prepare(`DELETE FROM bpp_accounts`).run();
  await env.REVIEWS_DB.prepare(`DELETE FROM run_choice_reviews`).run();

  const base = NOW - 3_600_000;
  // 500 dual-identity accounts, 5,000 dense eligible bundles at the tail (n=0..4999)
  // preceded by 19 time windows of 20 eligible rows per 299 distinct timestamps and a
  // 20th window with 19 eligible rows (n=5000..10979). All rows except n=0..2 are reviewed.
  await env.DB.batch([
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 499)
       INSERT INTO bpp_accounts (
         account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms
       )
       SELECT 'edge-' || n, 'edge-' || n || '@example.com', 'x', CAST(400000 + n AS TEXT), 1, 1, 1
       FROM seq`
    ),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 499)
       INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
       SELECT '22222222-0000-0000-0000-' || printf('%012d', n), 'edge-' || n, 1
       FROM seq`
    ),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 10979)
       INSERT INTO bundles (
         bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
         object_bytes, client_created_at_ms, stored_at_ms, available_at_ms,
         has_screenshot, ended_at_ms
       )
       SELECT '01J4' || printf('%022d', n),
              'edge-run-' || printf('%05d', n),
              CASE
                WHEN n < 5000 THEN
                  CASE WHEN (n % 2) = 0
                    THEN CAST(400000 + (n % 500) AS TEXT)
                    ELSE '22222222-0000-0000-0000-' || printf('%012d', n % 500)
                  END
                WHEN (10979 - n) < 19 * 299 AND ((10979 - n) % 299) < 20 THEN
                  CAST(400000 + (n % 500) AS TEXT)
                WHEN (10979 - n) >= 19 * 299 AND ((10979 - n) % 299) < 19 THEN
                  CAST(400000 + (n % 500) AS TEXT)
                ELSE 'unlinked-filler'
              END,
              'bundles/2026-08-01/01J4' || printf('%022d', n) || '.bundle',
              printf('%064d', 0), 100, ?1 + n, ?1 + n, ?1 + n, 0, ?1 + n
       FROM seq`
    ).bind(base)
  ]);
  await env.REVIEWS_DB.prepare(
    `WITH RECURSIVE seq(n) AS (VALUES(3) UNION ALL SELECT n + 1 FROM seq WHERE n < 10979)
     INSERT INTO run_choice_reviews (
       run_id, hero, rev, badges_json, stored_at_ms, payload_gz, updated_at_ms
     )
     SELECT 'edge-run-' || printf('%05d', n), 'Vanessa', '1', '[]', ?1, x'00', ?1
     FROM seq
     WHERE n < 5000
        OR ((10979 - n) < 19 * 299 AND ((10979 - n) % 299) < 20)
        OR ((10979 - n) >= 19 * 299 AND ((10979 - n) % 299) < 19)`
  )
    .bind(NOW)
    .run();

  const queries = recordD1(env.DB);
  const firstResp = await worker.fetch(
    new Request(
      'https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50',
      { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
    ),
    env
  );
  expect(firstResp.status).toBe(200);
  const first = await firstResp.json<{
    reviews: Array<{ run_id: string }>;
    has_more: boolean;
    next_cursor: { after_stored_at_ms: number; after_run_id: string } | null;
  }>();
  expect(first.reviews).toEqual([]);
  expect(first.has_more).toBe(true);
  expect(first.next_cursor).toEqual({
    after_stored_at_ms: base + 5280,
    after_run_id: 'edge-run-05280'
  });

  // Must stop right at the 20-window / 6,000 raw-row budget without entering
  // repeated identity-driven global sorts across the 5,000-row dense tail.
  const timeWindowQueries = queries.filter(({ sql }) =>
    sql.includes('idx_bundles_stored_retention')
  );
  const identitySortQueries = queries.filter(({ sql }) =>
    sql.includes('WITH linked_identities(')
  );
  expect(timeWindowQueries.length).toBeLessThanOrEqual(20);
  expect(identitySortQueries).toHaveLength(0);
  const totalRowsRead = queries.reduce(
    (sum, item) => sum + (item.result.meta.rows_read ?? 0),
    0
  );
  expect(totalRowsRead).toBeLessThan(12_000);

  // Resuming from next_cursor walks the dense 5,000-row tail cleanly to n=0..2.
  let cursor = first.next_cursor;
  let unreviewed: string[] = [];
  for (let page = 0; page < 4 && cursor !== null; page++) {
    const resp = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/internal/reviews/pending?rev=1&limit=50&after_stored_at_ms=${cursor.after_stored_at_ms}&after_run_id=${cursor.after_run_id}`,
        { headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` } }
      ),
      env
    );
    expect(resp.status).toBe(200);
    const body = await resp.json<{
      reviews: Array<{ run_id: string }>;
      has_more: boolean;
      next_cursor: { after_stored_at_ms: number; after_run_id: string } | null;
    }>();
    unreviewed = unreviewed.concat(body.reviews.map((r) => r.run_id));
    cursor = body.has_more ? body.next_cursor : null;
  }
  expect(cursor).toBeNull();
  expect(unreviewed).toEqual([
    'edge-run-00002',
    'edge-run-00001',
    'edge-run-00000'
  ]);
});

test('Bot identity, name and upload queries use indexed lookups', async () => {
  await linkBotIdentities(env.DB);
  const queries = recordD1(env.DB);
  for (const path of [
    'players?name=Uploader',
    `players?account_id=${legacy}`,
    `bundles?account_id=${legacy}`,
    'bundles?account_id=123'
  ]) {
    const response = await worker.fetch(
      new Request(`https://worker.test/bot/${path}`, {
        headers: { Authorization: `Bearer ${env.BOT_STATS_TOKEN}` }
      }),
      env
    );
    expect(response.status).toBe(200);
  }
  vi.restoreAllMocks();
  expect(
    await plan(
      query(
        queries,
        /FROM ghost_battle_summaries g INDEXED BY idx_ghost_player_name/
      )
    )
  ).toContain('idx_ghost_player_name');
  expect(
    await plan(queries.find((q) => q.sql.includes('AS canonical'))!)
  ).toContain('idx_bpp_account_game_identities_account');
  for (const q of queries) {
    const detail = await plan(q);
    expect(detail).not.toMatch(/SCAN (?!CONSTANT ROW)/);
    if (q.sql.includes('FROM bundles'))
      expect(detail).toContain('idx_bundles_uploader_stored');
  }
});

test('Ghost inbox and resolve queries use indexed seeks over a large backlog', async () => {
  await env.DB.prepare(`DELETE FROM ghost_inbox`).run();
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await seedBundleBacklog(env.DB, 5, NOW - 60_000);

  await env.DB.batch([
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 499)
       INSERT INTO ghost_inbox (
         locator, receiver_account_id, grant_generation,
         uploader_account_id, battle_id, bundle_id,
         source, event_key, created_at_ms, expires_at_ms,
         delivery_state, due_at_ms
       )
       SELECT 'loc_bystander_' || printf('%08d', n),
              'bystander-' || (n % 50),
              NULL,
              'backlog-uploader',
              'bystander-battle-' || n,
              '01J9' || printf('%022d', 0),
              'test',
              'ev-bystander-' || n,
              ?1,
              ?2,
              'none',
              NULL
       FROM seq`
    ).bind(NOW - 30_000, NOW + 60_000),
    env.DB.prepare(
      `INSERT INTO ghost_battle_summaries (
         uploader_account_id, battle_id, bundle_id, opponent_account_id,
         recorded_at_ms, is_final_battle, day, hour, result, winner_combatant_id,
         player_display_name, object_key
       )
       SELECT 'backlog-uploader', 'plan-inbox-battle-' || bundle_id, bundle_id,
              'plan-inbox-owner', ?1, 0, 1, 1, 'win', 'Player', 'Uploader', object_key
       FROM bundles`
    ).bind(NOW - 30_000),
    env.DB.prepare(
      `INSERT INTO ghost_inbox (
         locator, receiver_account_id, grant_generation,
         uploader_account_id, battle_id, bundle_id,
         source, event_key, created_at_ms, expires_at_ms,
         delivery_state, due_at_ms
       )
       SELECT 'loc_owner_' || substr(bundle_id, 15, 12),
              'plan-inbox-owner',
              NULL,
              'backlog-uploader',
              'plan-inbox-battle-' || bundle_id,
              bundle_id,
              'test',
              'ev-owner-' || bundle_id,
              ?1,
              ?2,
              'none',
              NULL
       FROM bundles`
    ).bind(NOW - 30_000, NOW + 60_000)
  ]);

  const { sessionToken } = await signGhostSessionToken(
    env.ACCOUNT_CODE_SECRET!,
    'plan-inbox-owner',
    NOW
  );
  const queries = recordD1(env.DB, { includeFirst: true });
  const inboxRes = await worker.fetch(
    new Request('https://worker.test/ghost-battles/inbox?limit=10', {
      headers: { Authorization: `Bearer ${sessionToken}` }
    }),
    {
      ...env,
      GHOST_INBOX_RATE_LIMITER: { limit: async () => ({ success: true }) }
    }
  );
  expect(inboxRes.status).toBe(200);
  const inboxBody = await inboxRes.json<{ items: Array<{ id: string }> }>();
  expect(inboxBody.items).toHaveLength(5);

  const inboxQuery = query(
    queries,
    /FROM ghost_inbox INDEXED BY idx_ghost_inbox_receiver_seq/
  );
  expect(inboxQuery.result.meta.rows_read).toBeLessThan(20);

  const resolveRes = await worker.fetch(
    new Request('https://worker.test/ghost-battles/resolve', {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${sessionToken}`,
        'Content-Type': 'application/json'
      },
      body: JSON.stringify({ id: inboxBody.items[0].id })
    }),
    {
      ...env,
      GHOST_INBOX_RATE_LIMITER: { limit: async () => ({ success: true }) }
    }
  );
  expect(resolveRes.status).toBe(200);

  const locatorQuery = query(queries, /FROM ghost_inbox WHERE locator = \?1/);
  const summaryQuery = query(
    queries,
    /FROM ghost_battle_summaries AS g JOIN bundles AS b/
  );

  vi.restoreAllMocks();
  expect(await plan(inboxQuery)).toContain('idx_ghost_inbox_receiver_seq');
  expect(await plan(locatorQuery)).toContain('sqlite_autoindex_ghost_inbox');
  const summaryPlan = await plan(summaryQuery);
  expect(summaryPlan).toContain(
    'SEARCH g USING PRIMARY KEY (uploader_account_id=? AND battle_id=?)'
  );
  expect(summaryPlan).toContain('SEARCH b USING PRIMARY KEY (bundle_id=?)');
  for (const q of queries) {
    expect(await plan(q)).not.toMatch(/SCAN /);
  }
});

test('APNs due queue scan and push retention use indexed seeks over a large backlog', async () => {
  await env.DB.prepare(`DELETE FROM ghost_inbox`).run();
  await env.DB.prepare(`DELETE FROM push_grants`).run();

  // Seed 400 non-due inbox rows and 3 due expired/pending rows, plus 100 grants.
  await env.DB.batch([
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 399)
       INSERT INTO ghost_inbox (
         locator, receiver_account_id, grant_generation,
         uploader_account_id, battle_id, bundle_id,
         source, event_key, created_at_ms, expires_at_ms,
         delivery_state, due_at_ms
       )
       SELECT 'loc_nodue_' || printf('%012d', n),
              'bystander-' || (n % 40),
              NULL,
              'backlog-uploader',
              'nodue-battle-' || n,
              '01J9' || printf('%022d', 0),
              'test',
              'ev-nodue-' || n,
              ?1,
              ?2,
              'none',
              NULL
       FROM seq`
    ).bind(NOW - 30_000, NOW + 60_000),
    env.DB.prepare(
      `INSERT INTO ghost_inbox (
         locator, receiver_account_id, grant_generation,
         uploader_account_id, battle_id, bundle_id,
         source, event_key, created_at_ms, expires_at_ms,
         delivery_state, due_at_ms
       ) VALUES
         ('loc_due_plan_000000001', 'due-acct-1', 'gen_missing_0000000001', 'up-1', 'b-due-1', '01J90000000000000000000000', 'test', 'ev-due-1', ?1, ?2, 'pending', ?3),
         ('loc_exp_plan_000000002', 'exp-acct-1', NULL, 'up-1', 'b-exp-1', '01J90000000000000000000000', 'test', 'ev-exp-1', ?1, ?4, 'none', NULL)`
    ).bind(NOW - 30_000, NOW + 60_000, NOW - 1, NOW - 10),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 99)
       INSERT INTO push_grants (
         account_id, installation_id, token_hmac, token_cipher,
         registration_version, registered_at_ms, generation, expires_at_ms,
         quota_day, quota_used, last_sent_at_ms
       )
       SELECT 'plan-grant-' || n, NULL, NULL, NULL, 1, 1, 'gen_pg_' || printf('%015d', n),
              CASE WHEN n < 2 THEN ?1 ELSE ?2 END,
              '2020-01-01', 0, 0
       FROM seq`
    ).bind(NOW - 10, NOW + 60_000),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 99)
       INSERT INTO ghost_poll_grants (
         account_id, installation_id, token_hash,
         registration_version, registered_at_ms, generation, expires_at_ms, revoke_hash
       )
       SELECT 'plan-poll-' || n,
              'inst-plan-poll-' || printf('%06d', n),
              printf('%064x', n + 1),
              1, 1, 'gen_pl_' || printf('%015d', n),
              CASE WHEN n < 3 THEN ?1 ELSE ?2 END,
              printf('%064x', n + 1000)
       FROM seq`
    ).bind(NOW - 10, NOW + 60_000)
  ]);

  const queries = recordD1(env.DB, { includeFirst: true });
  vi.spyOn(console, 'log').mockImplementation(() => undefined);
  await dispatchDueGhostNotifications(
    {
      ...env,
      APNS_PUSH_ENABLED: 'true',
      APNS_TEAM_ID: 'TESTTEAM01',
      APNS_KEY_ID: 'KEY1234567',
      APNS_PRIVATE_KEY_P8: 'unused-when-skipped'
    },
    NOW
  );
  const dueQuery = query(
    queries,
    /FROM ghost_inbox INDEXED BY idx_ghost_inbox_due/
  );
  expect(dueQuery.result.meta.rows_read).toBeLessThan(10);

  const retention = await pruneExpiredPushState(env.DB, NOW);
  expect(retention).toEqual({
    deletedInbox: 1,
    deletedGrants: 2,
    deletedPollGrants: 3
  });

  const pruneInboxQuery = query(
    queries,
    /DELETE FROM ghost_inbox WHERE seq IN \( SELECT seq FROM ghost_inbox INDEXED BY idx_ghost_inbox_expires/
  );
  const pruneGrantQuery = query(
    queries,
    /DELETE FROM push_grants WHERE account_id IN \( SELECT account_id FROM push_grants INDEXED BY idx_push_grants_expires/
  );
  const prunePollGrantQuery = query(
    queries,
    /DELETE FROM ghost_poll_grants WHERE \(account_id, slot\) IN \( SELECT account_id, slot FROM ghost_poll_grants INDEXED BY idx_ghost_poll_grants_expires/
  );

  vi.restoreAllMocks();
  expect(await plan(dueQuery)).toContain('idx_ghost_inbox_due');
  expect(await plan(pruneInboxQuery)).toContain('idx_ghost_inbox_expires');
  const grantPlan = await plan(pruneGrantQuery);
  expect(grantPlan).toContain('idx_push_grants_expires');
  expect(grantPlan).not.toMatch(/USE TEMP B-TREE/);
  const pollGrantPlan = await plan(prunePollGrantQuery);
  expect(pollGrantPlan).toContain('idx_ghost_poll_grants_expires');
  expect(pollGrantPlan).not.toMatch(/USE TEMP B-TREE/);
  for (const q of [
    dueQuery,
    pruneInboxQuery,
    pruneGrantQuery,
    prunePollGrantQuery
  ]) {
    expect(await plan(q)).not.toMatch(/SCAN /);
  }
});

test('poll inbox uses bounded indexed scans even over a large expired backlog', async () => {
  await env.DB.prepare(`DELETE FROM ghost_inbox`).run();
  await env.DB.prepare(`DELETE FROM ghost_poll_grants`).run();

  const pollToken = `bppp1.${'A'.repeat(43)}`;
  const hashBytes = new Uint8Array(
    await crypto.subtle.digest('SHA-256', new TextEncoder().encode(pollToken))
  );
  const tokenHash = [...hashBytes]
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('');
  const generation = 'gen_poll_plan_00000001';
  const accountId = 'plan-poll-owner';
  const { encodePollCursor } = await import('../src/modules/ghost-poll');
  const cursorZero = await encodePollCursor(
    env.ACCOUNT_CODE_SECRET!,
    accountId,
    generation,
    0
  );

  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO ghost_poll_grants (
         account_id, installation_id, token_hash,
         registration_version, registered_at_ms, generation, expires_at_ms, revoke_hash
       ) VALUES (?1, 'inst-plan-poll-owner1', ?2, 1, ?3, ?4, ?5, ?6)`
    ).bind(
      accountId,
      tokenHash,
      NOW - 1000,
      generation,
      NOW + 60_000,
      'f'.repeat(64)
    ),
    env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 499)
       INSERT INTO ghost_inbox (
         locator, receiver_account_id, grant_generation,
         uploader_account_id, battle_id, bundle_id,
         source, event_key, created_at_ms, expires_at_ms,
         delivery_state, due_at_ms
       )
       SELECT 'loc_pexp_' || printf('%013d', n),
              ?1,
              NULL,
              'backlog-uploader',
              'pexp-battle-' || n,
              '01J9' || printf('%022d', 0),
              'test',
              'ev-pexp-' || n,
              ?2,
              CASE WHEN n < 495 THEN ?3 ELSE ?4 END,
              'none',
              NULL
       FROM seq`
    ).bind(accountId, NOW - 10_000, NOW - 1, NOW + 60_000)
  ]);

  const queries = recordD1(env.DB, { includeFirst: true });
  const res = await worker.fetch(
    new Request(
      `https://worker.test/ghost-battles/inbox/poll?after=${encodeURIComponent(cursorZero)}`,
      {
        headers: { Authorization: `Bearer ${pollToken}` }
      }
    ),
    {
      ...env,
      GHOST_INBOX_RATE_LIMITER: { limit: async () => ({ success: true }) }
    }
  );
  expect(res.status).toBe(200);
  const body = await res.json<{
    latest: unknown;
    next_cursor: string;
    has_more: boolean;
  }>();
  expect(body.latest).toBeNull();
  expect(body.has_more).toBe(true);
  expect(body.next_cursor).not.toBe(cursorZero);

  const pollAuthQuery = query(
    queries,
    /SELECT account_id, slot, generation, registration_version, expires_at_ms FROM ghost_poll_grants WHERE token_hash = \?1/
  );
  const pollReverifyQuery = query(
    queries,
    /SELECT 1 AS active FROM ghost_poll_grants WHERE token_hash = \?1/
  );
  const pollInboxQuery = query(
    queries,
    /FROM ghost_inbox INDEXED BY idx_ghost_inbox_receiver_seq/
  );
  // Bounded raw-row window must read ~101 rows, never scanning all 500 expired rows.
  expect(pollInboxQuery.result.meta.rows_read).toBeLessThan(120);

  vi.restoreAllMocks();
  expect(await plan(pollAuthQuery)).toContain(
    'sqlite_autoindex_ghost_poll_grants'
  );
  expect(await plan(pollReverifyQuery)).toContain(
    'SEARCH ghost_poll_grants USING PRIMARY KEY (account_id=? AND slot=?)'
  );
  expect(await plan(pollInboxQuery)).toContain('idx_ghost_inbox_receiver_seq');
  for (const q of queries) {
    expect(await plan(q)).not.toMatch(/SCAN /);
  }

  const delNoGen = await worker.fetch(
    new Request('https://worker.test/push/poll/register', {
      method: 'DELETE',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        installation_id: 'iQueryPlanPoll00000001',
        revoke_secret: 'r'.repeat(40)
      })
    }),
    {
      ...env,
      PUSH_RATE_LIMITER: { limit: async () => ({ success: true }) }
    }
  );
  expect(delNoGen.status).toBe(204);
  const delNoGenPlan = await plan({
    sql: `DELETE FROM ghost_poll_grants
          WHERE installation_id = ?1
            AND revoke_hash = ?2`,
    bindings: ['iQueryPlanPoll00000001', 'r'.repeat(64)]
  });
  expect(delNoGenPlan).toContain('sqlite_autoindex_ghost_poll_grants');
  expect(delNoGenPlan).not.toMatch(/SCAN /);

  const tombstoneCleanupOnInsertPlan = await plan({
    sql: `DELETE FROM ghost_poll_grants
          WHERE account_id = ?1
            AND slot = ?2
            AND installation_id = ?3
            AND revoke_hash = ?4
            AND EXISTS (
              SELECT 1 FROM ghost_poll_revocations
              WHERE installation_id = ?3
                AND revoke_hash = ?4
                AND expires_at_ms > ?5
            )`,
    bindings: [
      'acct-plan',
      'desktop',
      'iQueryPlanPoll00000001',
      'r'.repeat(64),
      1000
    ]
  });
  expect(tombstoneCleanupOnInsertPlan).not.toMatch(/SCAN /);

  const pollGrantPrunePlan = await plan({
    sql: `DELETE FROM ghost_poll_grants
          WHERE (account_id, slot) IN (
            SELECT account_id, slot
            FROM ghost_poll_grants INDEXED BY idx_ghost_poll_grants_expires
            WHERE expires_at_ms <= ?1
            ORDER BY expires_at_ms ASC, account_id ASC, slot ASC
            LIMIT ?2
          )
          RETURNING account_id`,
    bindings: [1000, 100]
  });
  expect(pollGrantPrunePlan).toContain('idx_ghost_poll_grants_expires');
  expect(pollGrantPrunePlan).not.toMatch(/SCAN /);

  const tombstonePrunePlan = await plan({
    sql: `DELETE FROM ghost_poll_revocations
          WHERE (installation_id, revoke_hash) IN (
            SELECT installation_id, revoke_hash
            FROM ghost_poll_revocations INDEXED BY idx_ghost_poll_revocations_expires
            WHERE expires_at_ms <= ?1
            ORDER BY expires_at_ms ASC, installation_id ASC, revoke_hash ASC
            LIMIT ?2
          )`,
    bindings: [1000, 100]
  });
  expect(tombstonePrunePlan).toContain('idx_ghost_poll_revocations_expires');
  expect(tombstonePrunePlan).not.toMatch(/SCAN /);
});
