import { env } from 'cloudflare:test';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

import worker from '../src/index';
import { sha256Hex } from '../src/modules/account-crypto';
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

  await env.DB.prepare(`
    INSERT INTO ghost_battle_summaries (
      uploader_account_id, battle_id, bundle_id, opponent_account_id,
      recorded_at_ms, is_final_battle, day, hour, result, winner_combatant_id, player_display_name,
      object_key
    )
    SELECT 'backlog-uploader', 'battle-' || bundle_id, bundle_id,
      CASE WHEN bundle_id < '01J9' || printf('%022d', 20) THEN 'plan-opponent' ELSE 'bystander' END,
      available_at_ms, 0, 1, 1, 'win', 'Player', 'Uploader', object_key
    FROM bundles WHERE uploader_account_id = 'backlog-uploader'
  `).run();
  const ghosts = await worker.fetch(
    new Request(
      'https://worker.test/ghost-battles?player_account_id=plan-opponent'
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
  expect(await plan(records)).toContain(
    'idx_bundles_uploader_stored (uploader_account_id=? AND stored_at_ms>?)'
  );
});

test('pending review discovery stays bounded on sparse linked identities over a large backlog', async () => {
  await env.DB.prepare(`DELETE FROM bundles`).run();
  await env.DB.prepare(`DELETE FROM bpp_web_sessions`).run();
  await env.DB.prepare(`DELETE FROM bpp_accounts`).run();
  await seedBundleBacklog(env.DB, 2000, NOW - 60_000);
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = 'unlinked-player', ended_at_ms = stored_at_ms`
  ).run();
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = '33333333-4444-5555-6666-777777777777'
     WHERE bundle_id >= '01J9' || printf('%022d', 1990)
       AND bundle_id < '01J9' || printf('%022d', 1995)`
  ).run();
  await env.DB.prepare(
    `UPDATE bundles SET uploader_account_id = '9007199254740999'
     WHERE bundle_id >= '01J9' || printf('%022d', 1995)`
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

  const pending = query(queries, /FROM linked_identities li/);
  expect(pending.result.meta.rows_read).toBeLessThan(100);
  const queryPlan = await plan(pending);
  expect(queryPlan).toContain('SCAN li');
  expect(queryPlan).toContain(
    'idx_bundles_uploader_stored (uploader_account_id=? AND stored_at_ms>?)'
  );
});
