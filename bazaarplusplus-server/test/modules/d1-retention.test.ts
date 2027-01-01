import { createScheduledController, env } from 'cloudflare:test';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';

import worker from '../../src/index';
import {
  D1_RETENTION_BATCH_SIZE,
  D1_RETENTION_MAX_BATCHES,
  D1_RETENTION_MS
} from '../../src/limits';
import {
  pruneExpiredAuthState,
  pruneExpiredBundles,
  pruneExpiredPushState
} from '../../src/modules/d1-retention';
import { PUSH_DISPATCH_CRON } from '../../src/scheduled';
import { seedBundleBacklog } from '../fixtures/backlog';
import { recordD1 } from '../fixtures/d1';

const NOW = 1_785_628_800_000;
const CUTOFF = NOW - D1_RETENTION_MS;
const id = (index: number) => `01J9${String(index).padStart(22, '0')}`;

beforeEach(async () => {
  await env.DB.batch([
    env.DB.prepare('DELETE FROM bundles'),
    env.DB.prepare('DELETE FROM ghost_poll_grants')
  ]);
});
afterEach(() => vi.restoreAllMocks());

test('scheduled retention uses stored time, cascades children and preserves uploaders', async () => {
  await seedBundleBacklog(env.DB, 3, CUTOFF - 1);
  await env.DB.batch([
    env.DB.prepare(
      'UPDATE bundles SET stored_at_ms = ?1 WHERE bundle_id = ?2'
    ).bind(CUTOFF, id(1)),
    env.DB.prepare(
      'UPDATE bundles SET stored_at_ms = ?1 WHERE bundle_id = ?2'
    ).bind(CUTOFF + 1, id(2)),
    env.DB.prepare(
      'UPDATE bundles SET client_created_at_ms = ?1 WHERE bundle_id = ?2'
    ).bind(NOW, id(0)),
    env.DB.prepare(`INSERT INTO bundle_uploaders (player_account_id)
      VALUES ('retained-uploader')`),
    env.DB.prepare(`INSERT INTO ghost_battle_summaries (
      uploader_account_id, battle_id, bundle_id, opponent_account_id, recorded_at_ms, day, hour, result, winner_combatant_id, player_display_name, object_key
    ) SELECT 'retained-uploader', run_id, bundle_id, 'retained-uploader', stored_at_ms, 1, 1, 'win', 'Player', 'Uploader', object_key
      FROM bundles`)
  ]);

  const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
  await worker.scheduled(createScheduledController({ scheduledTime: NOW }), {
    DB: env.DB,
    REVIEWS_DB: env.REVIEWS_DB
  } as Cloudflare.Env);
  for (const table of ['bundles', 'ghost_battle_summaries']) {
    const rows = await env.DB.prepare(
      `SELECT bundle_id FROM ${table} ORDER BY bundle_id`
    ).all();
    expect(rows.results).toEqual([{ bundle_id: id(1) }, { bundle_id: id(2) }]);
  }
  expect(
    await env.DB.prepare(
      'SELECT player_account_id FROM bundle_uploaders WHERE player_account_id = ?1'
    )
      .bind('retained-uploader')
      .first()
  ).toEqual({ player_account_id: 'retained-uploader' });
  expect(log).toHaveBeenCalledWith(
    expect.stringContaining('"deleted_bundles":1')
  );
  expect(await pruneExpiredBundles(env.DB, NOW)).toEqual({
    deleted: 0,
    hasMore: false
  });
  expect(await pruneExpiredBundles(env.DB, NOW + 1)).toEqual({
    deleted: 1,
    hasMore: false
  });
});

test('retention has bounded indexed batches and resumes the remaining backlog', async () => {
  const budget = D1_RETENTION_BATCH_SIZE * D1_RETENTION_MAX_BATCHES;
  await seedBundleBacklog(env.DB, budget + 3, CUTOFF - 1);
  const queries = recordD1(env.DB);
  expect(await pruneExpiredBundles(env.DB, NOW)).toEqual({
    deleted: budget,
    hasMore: true
  });
  expect(queries).toHaveLength(D1_RETENTION_MAX_BATCHES);
  for (const query of queries) {
    expect(query.result.results).toHaveLength(D1_RETENTION_BATCH_SIZE);
    expect(query.result.meta.rows_read).toBeLessThan(
      D1_RETENTION_BATCH_SIZE * 20
    );
  }
  expect(await pruneExpiredBundles(env.DB, NOW)).toEqual({
    deleted: 3,
    hasMore: false
  });
});

test('a failed batch preserves earlier progress and fails the scheduled invocation', async () => {
  await seedBundleBacklog(env.DB, D1_RETENTION_BATCH_SIZE + 1, CUTOFF - 1);
  await env.DB.prepare(`CREATE TRIGGER reject_retention_probe BEFORE DELETE ON bundles
    WHEN OLD.bundle_id = '${id(D1_RETENTION_BATCH_SIZE)}'
    BEGIN SELECT RAISE(ABORT, 'injected retention failure'); END`).run();
  await env.DB.prepare(
    `INSERT INTO bpp_email_challenges(challenge_id,purpose,email,code_hmac,created_at_ms,expires_at_ms) VALUES ('expired','reset','test@example.org','x',1,2)`
  ).run();
  const progress = vi.spyOn(console, 'log');
  const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  try {
    await expect(
      worker.scheduled(createScheduledController({ scheduledTime: NOW }), {
        DB: env.DB,
        REVIEWS_DB: env.REVIEWS_DB
      } as Cloudflare.Env)
    ).rejects.toThrow('injected retention failure');
    expect(
      await env.DB.prepare(
        "SELECT 1 FROM bpp_email_challenges WHERE challenge_id='expired'"
      ).first()
    ).toBeNull();
    for (const event of ['d1.push_retention', 'd1.review_retention'])
      expect(progress).toHaveBeenCalledWith(
        expect.stringContaining(`"event":"${event}"`)
      );
    expect(log).toHaveBeenCalledWith(
      expect.stringContaining('"event":"d1.retention.failed"')
    );
    expect(
      await env.DB.prepare('SELECT COUNT(*) AS count FROM bundles').first()
    ).toEqual({
      count: 1
    });
  } finally {
    await env.DB.prepare('DROP TRIGGER reject_retention_probe').run();
  }
  expect(await pruneExpiredBundles(env.DB, NOW)).toEqual({
    deleted: 1,
    hasMore: false
  });
});

test('scheduled retention prunes expired sessions and Bind Codes and day-old email challenges, never accounts or tokens', async () => {
  const DAY_MS = 24 * 60 * 60 * 1000;
  const hash = (fill: string) => fill.repeat(64);
  await env.DB.batch([
    env.DB.prepare(`INSERT INTO bpp_accounts (
      account_id, email, password_hash, game_account_id, created_at_ms, updated_at_ms
    ) VALUES ('acct-a', 'a@example.com', 'x', 'game-a', 1, 1),
             ('acct-b', 'b@example.com', 'x', NULL, 1, 1)`),
    env.DB.prepare(`INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
      VALUES (?1, 'acct-a', 1, ?3), (?2, 'acct-a', 1, ?4)`).bind(
      hash('1'),
      hash('2'),
      NOW - 1,
      NOW + 1
    ),
    env.DB.prepare(`INSERT INTO bpp_bind_codes (code_hash, account_id, created_at_ms, expires_at_ms)
      VALUES (?1, 'acct-a', 1, ?3), (?2, 'acct-b', 1, ?4)`).bind(
      hash('3'),
      hash('4'),
      NOW - 1,
      NOW + 1
    ),
    env.DB.prepare(`INSERT INTO bpp_email_challenges (
      challenge_id, purpose, email, code_hmac, created_at_ms, expires_at_ms
    ) VALUES ('old', 'register', 'a@example.com', 'h', 1, ?1),
             ('recent', 'reset', 'a@example.com', 'h', 1, ?2)`).bind(
      NOW - DAY_MS - 1,
      NOW - DAY_MS + 1
    )
  ]);

  vi.spyOn(console, 'log').mockImplementation(() => undefined);
  await worker.scheduled(createScheduledController({ scheduledTime: NOW }), {
    DB: env.DB,
    REVIEWS_DB: env.REVIEWS_DB
  } as Cloudflare.Env);

  const keys = async (sql: string) =>
    (await env.DB.prepare(sql).all<{ key: string }>()).results.map(
      ({ key }) => key
    );
  expect(
    await keys('SELECT session_hash AS key FROM bpp_web_sessions')
  ).toEqual([hash('2')]);
  expect(await keys('SELECT code_hash AS key FROM bpp_bind_codes')).toEqual([
    hash('4')
  ]);
  expect(
    await keys('SELECT challenge_id AS key FROM bpp_email_challenges')
  ).toEqual(['recent']);
  expect(
    await keys('SELECT account_id AS key FROM bpp_accounts ORDER BY account_id')
  ).toEqual(['acct-a', 'acct-b']);
});

test('push retention deletes expired inbox rows and only past-day expired push grants in bounded batches', async () => {
  const DAY_MS = 24 * 60 * 60 * 1000;
  const today = new Date(NOW).toISOString().slice(0, 10);
  const yesterday = new Date(NOW - DAY_MS).toISOString().slice(0, 10);

  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO ghost_inbox (
         locator, receiver_account_id, grant_generation,
         uploader_account_id, battle_id, bundle_id,
         source, event_key, created_at_ms, expires_at_ms,
         delivery_state, due_at_ms
       ) VALUES
         ('loc_expired_0000000001', 'acct-1', NULL, 'up-1', 'b-1', '01J00000000000000000000001', 'test', 'ev-1', 1, ?1, 'none', NULL),
         ('loc_active_00000000002', 'acct-1', NULL, 'up-1', 'b-2', '01J00000000000000000000002', 'test', 'ev-2', 1, ?2, 'none', NULL)`
    ).bind(NOW, NOW + 1),
    env.DB.prepare(
      `INSERT INTO push_grants (
         account_id, installation_id, token_hmac, token_cipher,
         registration_version, registered_at_ms, generation, expires_at_ms,
         revoke_hash, quota_day, quota_used, last_sent_at_ms
       ) VALUES
         ('grant-old-day', NULL, NULL, NULL, 1, 1, 'gen_old_00000000000001', ?1, NULL, ?3, 3, 10),
         ('grant-same-day', NULL, NULL, NULL, 1, 1, 'gen_same_0000000000002', ?1, NULL, ?4, 3, 10),
         ('grant-active', 'inst-active-000001', 'h1', 'c1', 1, 1, 'gen_act_00000000000003', ?2, NULL, ?3, 1, 10)`
    ).bind(NOW, NOW + 1, yesterday, today),
    env.DB.prepare(
      `INSERT INTO ghost_poll_grants (
         account_id, installation_id, token_hash,
         registration_version, registered_at_ms, generation, expires_at_ms, revoke_hash
       ) VALUES
         ('poll-expired', 'inst-poll-exp-000001', ?3, 1, 1, 'gen_pexp_0000000000001', ?1, ?4),
         ('poll-active', 'inst-poll-act-000002', ?5, 1, 1, 'gen_pact_0000000000002', ?2, ?4)`
    ).bind(NOW, NOW + 1, 'a'.repeat(64), 'b'.repeat(64), 'c'.repeat(64))
  ]);

  vi.spyOn(console, 'log').mockImplementation(() => undefined);
  const result = await pruneExpiredPushState(env.DB, NOW);
  expect(result).toEqual({
    deletedInbox: 1,
    deletedGrants: 1,
    deletedPollGrants: 1
  });

  const remainingPollGrants = await env.DB.prepare(
    `SELECT account_id FROM ghost_poll_grants ORDER BY account_id`
  ).all<{ account_id: string }>();
  expect(remainingPollGrants.results).toEqual([{ account_id: 'poll-active' }]);

  const remainingInbox = await env.DB.prepare(
    `SELECT locator FROM ghost_inbox ORDER BY seq`
  ).all<{ locator: string }>();
  expect(remainingInbox.results).toEqual([
    { locator: 'loc_active_00000000002' }
  ]);

  const remainingGrants = await env.DB.prepare(
    `SELECT account_id FROM push_grants ORDER BY account_id`
  ).all<{ account_id: string }>();
  expect(remainingGrants.results).toEqual([
    { account_id: 'grant-active' },
    { account_id: 'grant-same-day' }
  ]);
});

test.each([
  { expired: 'android', live: 'desktop' },
  { expired: 'desktop', live: 'android' }
])(
  'push retention deletes expired $expired but preserves live $live on the same account',
  async ({ expired, live }) => {
    await env.DB.prepare(
      `INSERT INTO ghost_poll_grants (
         account_id, slot, installation_id, token_hash, registration_version,
         registered_at_ms, generation, expires_at_ms, revoke_hash
       ) VALUES
         ('shared', ?1, 'expired-installation', ?2, 3, 101, 'expired-generation', ?3, ?4),
         ('shared', ?5, 'live-installation', ?6, 7, 203, 'live-generation', ?7, ?8)`
    )
      .bind(
        expired,
        'a'.repeat(64),
        NOW - 17,
        'b'.repeat(64),
        live,
        'c'.repeat(64),
        NOW + 53,
        'd'.repeat(64)
      )
      .run();

    const result = await pruneExpiredPushState(env.DB, NOW);
    expect(result.deletedPollGrants).toBe(1);
    const remaining = await env.DB.prepare(
      `SELECT * FROM ghost_poll_grants WHERE account_id = 'shared'`
    ).all();
    expect(remaining.results).toEqual([
      {
        account_id: 'shared',
        slot: live,
        installation_id: 'live-installation',
        token_hash: 'c'.repeat(64),
        registration_version: 7,
        registered_at_ms: 203,
        generation: 'live-generation',
        expires_at_ms: NOW + 53,
        revoke_hash: 'd'.repeat(64)
      }
    ]);
  }
);

test('the minute push cron never runs D1 retention', async () => {
  await seedBundleBacklog(env.DB, 1, CUTOFF - 1);
  vi.spyOn(console, 'log').mockImplementation(() => undefined);
  await worker.scheduled(
    createScheduledController({ cron: PUSH_DISPATCH_CRON, scheduledTime: NOW }),
    {
      DB: env.DB,
      REVIEWS_DB: env.REVIEWS_DB,
      APNS_PUSH_ENABLED: 'false'
    } as Cloudflare.Env
  );
  const count = await env.DB.prepare(
    `SELECT COUNT(*) AS count FROM bundles`
  ).first<{ count: number }>();
  expect(count?.count).toBe(1);
});

test('auth pruning leaves overflow for the next scheduled run', async () => {
  await env.DB.prepare(`WITH RECURSIVE ids(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM ids WHERE n < 1007)
    INSERT INTO bpp_email_challenges(challenge_id,purpose,email,code_hmac,created_at_ms,expires_at_ms)
    SELECT 'overflow-'||n,'register','batch@example.com','abc',1,2 FROM ids`).run();
  const remaining = () =>
    env.DB.prepare(
      "SELECT COUNT(*) AS n FROM bpp_email_challenges WHERE challenge_id LIKE 'overflow-%'"
    ).first('n');
  await pruneExpiredAuthState(env.DB, NOW);
  expect(await remaining()).toBe(7);
  await pruneExpiredAuthState(env.DB, NOW);
  expect(await remaining()).toBe(0);
});
