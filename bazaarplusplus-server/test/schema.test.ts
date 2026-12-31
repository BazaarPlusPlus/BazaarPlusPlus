import { env } from 'cloudflare:test';
import { describe, expect, test } from 'vitest';

import { commitBundle } from '../src/modules/bundle-commit';
import { bundleData } from './fixtures/bundle';

async function tableNames(db: D1Database) {
  const result = await db
    .prepare(
      `
      SELECT name
      FROM sqlite_master
      WHERE type = 'table'
        AND name NOT LIKE '_cf_%'
        AND name NOT LIKE 'sqlite_%'
        AND name <> 'd1_migrations'
      ORDER BY name
    `
    )
    .all<{ name: string }>();

  return result.results.map(({ name }) => name);
}

test('the completed migrations isolate reviews from the primary domain tables', async () => {
  expect(await tableNames(env.REVIEWS_DB)).toEqual([
    'account_review_achievement_runs',
    'account_review_achievements',
    'review_shares',
    'run_choice_reviews'
  ]);
  expect(await tableNames(env.DB)).toEqual([
    'attest_challenges',
    'bpp_account_game_identities',
    'bpp_accounts',
    'bpp_bind_codes',
    'bpp_email_challenges',
    'bpp_web_sessions',
    'bundle_uploaders',
    'bundles',
    'ghost_battle_summaries',
    'ghost_inbox',
    'ghost_poll_grants',
    'ghost_poll_revocations',
    'ios_app_attest_keys',
    'push_grants'
  ]);
});

describe('relational constraints', () => {
  const validBundleSql = `INSERT INTO bundles (
    bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
    object_bytes, client_created_at_ms, stored_at_ms, available_at_ms, has_screenshot
  ) VALUES (?1, ?2, 'schema-uploader', ?3, ?4, 100, 1, 1, 1, ?5)`;

  test('legacy inserts default to unverified and invalid flags leave the row unchanged', async () => {
    const id = '01J00000000000000000000512';
    await env.DB.prepare(validBundleSql)
      .bind(
        id,
        'schema-legacy',
        `bundles/2026-08-02/${id}.bundle`,
        'd'.repeat(64),
        1
      )
      .run();
    const flag = () =>
      env.DB.prepare(
        'SELECT uploader_verified FROM bundles WHERE bundle_id = ?'
      )
        .bind(id)
        .first('uploader_verified');
    expect(await flag()).toBe(0);
    for (const invalid of [2, null]) {
      await expect(
        env.DB.prepare(
          'UPDATE bundles SET uploader_verified = ? WHERE bundle_id = ?'
        )
          .bind(invalid, id)
          .run()
      ).rejects.toThrow();
      expect(await flag()).toBe(0);
    }
  });

  test('integrity constraints reject invalid updates without changing the row', async () => {
    const id = '01J00000000000000000000513';
    await env.DB.prepare(validBundleSql)
      .bind(
        id,
        'schema-integrity',
        `bundles/2026-08-02/${id}.bundle`,
        'a'.repeat(64),
        0
      )
      .run();
    const reasons = 'x'.repeat(2048);
    await env.DB.prepare(
      "UPDATE bundles SET integrity_verdict = 'dirty', integrity_reasons = ?, integrity_minisign = 1 WHERE bundle_id = ?"
    )
      .bind(reasons, id)
      .run();
    for (const [column, value] of [
      ['integrity_verdict', 'unknown'],
      ['integrity_minisign', 2],
      ['integrity_reasons', reasons + 'x']
    ] as const) {
      await expect(
        env.DB.prepare(`UPDATE bundles SET ${column} = ? WHERE bundle_id = ?`)
          .bind(value, id)
          .run()
      ).rejects.toThrow(/CHECK constraint failed/i);
      expect(
        await env.DB.prepare(
          'SELECT integrity_verdict, integrity_reasons, integrity_minisign FROM bundles WHERE bundle_id = ?'
        )
          .bind(id)
          .first()
      ).toEqual({
        integrity_verdict: 'dirty',
        integrity_reasons: reasons,
        integrity_minisign: 1
      });
    }
  });

  test('foreign keys are enabled and reject a Ghost row without its Bundle', async () => {
    const foreignKeys = await env.DB.prepare(`PRAGMA foreign_keys`).first<{
      foreign_keys: number;
    }>();
    expect(foreignKeys?.foreign_keys).toBe(1);
    const missingBundleId = '01J00000000000000000000500';
    await expect(
      env.DB.prepare(
        `INSERT INTO ghost_battle_summaries (
          uploader_account_id, battle_id, bundle_id, opponent_account_id,
          recorded_at_ms, day, hour, result, winner_combatant_id, player_display_name, object_key
        ) VALUES ('a', 'b', ?1, 'c', 1, 1, 1, 'win', 'Player', 'Uploader', ?2)`
      )
        .bind(missingBundleId, `bundles/2026-08-02/${missingBundleId}.bundle`)
        .run()
    ).rejects.toThrow();
  });

  test.each([null, 2])('has_screenshot rejects %s', async (hasScreenshot) => {
    await expect(
      env.DB.prepare(validBundleSql)
        .bind(
          '01J00000000000000000000501',
          'schema-run-screenshot-flag',
          'bundles/2026-08-02/01J00000000000000000000501.bundle',
          'a'.repeat(64),
          hasScreenshot
        )
        .run()
    ).rejects.toThrow();
  });

  test('commitBundle exposes D1 batch rollback through its public interface', async () => {
    const times = { availableAtMs: 20, storedAtMs: 19 };
    const seed = await bundleData({
      bundleId: '01J00000000000000000000504',
      runId: 'schema-commit-seed-run',
      uploaderAccountId: 'schema-commit-seed-uploader',
      battles: []
    });
    const target = await bundleData({
      bundleId: '01J00000000000000000000505',
      runId: 'schema-commit-target-run',
      uploaderAccountId: 'schema-commit-target-uploader',
      battles: []
    });
    await commitBundle(env.DB, seed.descriptor, seed.digest, times);
    const collidingDescriptor = {
      ...target.descriptor,
      objectKey: seed.descriptor.objectKey
    };

    await expect(
      commitBundle(env.DB, collidingDescriptor, target.digest, times)
    ).rejects.toMatchObject({
      status: 503,
      code: 'storage_unavailable',
      message: 'Bundle index commit failed'
    });
    expect(
      await env.DB.prepare(`SELECT bundle_id FROM bundles WHERE bundle_id = ?1`)
        .bind(target.descriptor.bundleId)
        .first()
    ).toBeNull();
    expect(
      await env.DB.prepare(
        `SELECT player_account_id FROM bundle_uploaders WHERE player_account_id = ?1`
      )
        .bind(target.descriptor.uploaderAccountId)
        .first()
    ).toBeNull();
  });
});

test('inbox cooldown index covers the pair and descending creation time', async () => {
  const index = await env.DB.prepare(
    'PRAGMA index_xinfo(idx_ghost_inbox_pair_created)'
  ).all<{ name: string; desc: number; key: number }>();
  expect(
    index.results.filter((row) => row.key).map((row) => [row.name, row.desc])
  ).toEqual([
    ['receiver_account_id', 0],
    ['uploader_account_id', 0],
    ['created_at_ms', 1]
  ]);
});
