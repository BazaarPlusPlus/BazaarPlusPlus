import { env } from 'cloudflare:test';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

import worker from '../../src/index';
import { R2_RETENTION_MS } from '../../src/limits';
import {
  contentDigest,
  FIXTURE_CREATED_AT_MS,
  makeBundleFixture,
  uploadRequest
} from '../fixtures/bundle';
import { recordD1 } from '../fixtures/d1';
import { expectGolden } from '../fixtures/golden';

beforeEach(() => {
  vi.spyOn(Date, 'now').mockReturnValue(FIXTURE_CREATED_AT_MS);
});

afterEach(() => vi.restoreAllMocks());

describe('POST /bundles', () => {
  test('stores one Run-only Bundle and returns its receipt', async () => {
    const fixture = await makeBundleFixture();
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      env
    );

    await expectGolden(response, 'ingest-stored');

    const object = await env.BUNDLE_BUCKET.get(
      'bundles/2026-08-02/01J00000000000000000000001.bundle'
    );
    expect(object).not.toBeNull();
    expect(object?.size).toBe(fixture.body.byteLength);
    expect(
      await env.DB.prepare(
        `SELECT u.player_account_id
         FROM bundle_uploaders AS u JOIN bundles AS b ON b.uploader_account_id = u.player_account_id
         WHERE b.bundle_id = '01J00000000000000000000001'`
      ).first()
    ).toEqual({ player_account_id: 'account-uploader' });
  });

  test('stores legacy runs without registering the zero uploader and projects only eligible real opponents', async () => {
    const zero = '00000000-0000-0000-0000-000000000000';
    await env.DB.prepare(
      "INSERT INTO bundle_uploaders (player_account_id) VALUES ('real')"
    ).run();
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000013',
      runId: 'legacy-real',
      uploaderAccountId: zero,
      opponentAccountId: 'real'
    });
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      env
    );
    expect(response.status).toBe(201);
    expect(
      await env.DB.prepare(
        "SELECT uploader_account_id FROM bundles WHERE run_id = 'legacy-real'"
      ).first()
    ).toEqual({ uploader_account_id: zero });
    expect(
      await env.DB.prepare(
        'SELECT player_account_id FROM bundle_uploaders WHERE player_account_id = ?'
      )
        .bind(zero)
        .first()
    ).toBeNull();
    const self = await makeBundleFixture({
      bundleId: '01J00000000000000000000002',
      runId: 'run-002',
      battleId: 'zero-self',
      uploaderAccountId: zero
    });
    expect(
      (await worker.fetch(uploadRequest(self.body, self.headers), env)).status
    ).toBe(201);
    expect(
      await env.DB.prepare(
        'SELECT opponent_account_id FROM ghost_battle_summaries WHERE uploader_account_id = ?'
      )
        .bind(zero)
        .all()
        .then((r) => r.results)
    ).toEqual([{ opponent_account_id: 'real' }]);
    expect(log.mock.calls.flat().join(' ')).not.toContain(
      'bundle.projection.duplicate'
    );
  });

  test('ignores a zero opponent even when previously registered as an uploader', async () => {
    const zero = '00000000-0000-0000-0000-000000000000';
    await env.DB.prepare(
      'INSERT INTO bundle_uploaders (player_account_id) VALUES (?)'
    )
      .bind(zero)
      .run();
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000014',
      runId: 'legacy-opponent',
      opponentAccountId: zero
    });
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      env
    );
    expect(response.status).toBe(201);
    expect(
      await env.DB.prepare(
        'SELECT battle_id FROM ghost_battle_summaries WHERE opponent_account_id = ?'
      )
        .bind(zero)
        .first()
    ).toBeNull();
    expect(log.mock.calls.flat().join(' ')).not.toContain(
      'bundle.projection.duplicate'
    );
  });

  test('logs where a stored upload waited', async () => {
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000008',
      runId: 'run-008',
      screenshotBytes: new Uint8Array([0xff, 0xd8, 8, 0xff, 0xd9])
    });
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      env
    );
    expect(response.status).toBe(201);

    const event = log.mock.calls
      .map(([line]) => JSON.parse(String(line)) as Record<string, unknown>)
      .find(({ event }) => event === 'bundle.ingest');
    expect(event).toMatchObject({
      bundle_id: '01J00000000000000000000008',
      outcome: 'stored',
      has_screenshot: true
    });
    const spans = event as Record<string, number>;
    for (const field of [
      'manifest_ms',
      'inspect_ms',
      'body_ms',
      'store_ms',
      'commit_ms',
      'total_ms'
    ]) {
      expect(spans[field], field).toBeGreaterThanOrEqual(0);
    }
    expect(spans.body_ms).toBeLessThanOrEqual(spans.store_ms);
    expect(spans.total_ms).toBe(
      spans.manifest_ms + spans.inspect_ms + spans.store_ms + spans.commit_ms
    );
  });

  test('rejects a segment mutation even when the whole-body digest is valid', async () => {
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000003',
      runId: 'run-003'
    });
    const body = fixture.body.slice();
    body[body.byteLength - 1] ^= 0xff;
    const headers = new Headers(fixture.headers);
    headers.set('Content-Digest', await contentDigest(body));
    const response = await worker.fetch(uploadRequest(body, headers), env);

    expect(response.status).toBe(422);
    expect(await response.json()).toMatchObject({
      error: { code: 'segment_digest_mismatch', retryable: false }
    });
    expect(
      await env.BUNDLE_BUCKET.head(
        'bundles/2026-08-02/01J00000000000000000000003.bundle'
      )
    ).toBeNull();
  });

  test('rejects a Bundle without a Battle before storage', async () => {
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000007',
      runId: 'run-007',
      uploaderAccountId: 'account-no-battles',
      battles: []
    });
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      env
    );

    expect(response.status).toBe(422);
    expect(await response.json()).toMatchObject({
      error: { code: 'run_without_battles', retryable: false }
    });
    expect(
      await env.BUNDLE_BUCKET.head(
        'bundles/2026-08-02/01J00000000000000000000007.bundle'
      )
    ).toBeNull();
    expect(
      await env.DB.prepare(
        `SELECT
           (SELECT count(*) FROM bundles WHERE bundle_id = '01J00000000000000000000007') AS bundles,
           (SELECT count(*) FROM bundle_uploaders WHERE player_account_id = 'account-no-battles') AS uploaders`
      ).first()
    ).toEqual({ bundles: 0, uploaders: 0 });
  });

  test('rejects a Bundle created outside R2 retention before storage', async () => {
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000009',
      runId: 'run-009',
      uploaderAccountId: 'account-too-old',
      createdAtMs: FIXTURE_CREATED_AT_MS - R2_RETENTION_MS - 1
    });
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      env
    );

    expect(response.status).toBe(422);
    expect(await response.json()).toMatchObject({
      error: { code: 'bundle_too_old', retryable: false }
    });
    expect(
      await env.BUNDLE_BUCKET.head(
        'bundles/2026-07-24/01J00000000000000000000009.bundle'
      )
    ).toBeNull();
    expect(
      await env.DB.prepare(
        `SELECT
           (SELECT count(*) FROM bundles WHERE bundle_id = '01J00000000000000000000009') AS bundles,
           (SELECT count(*) FROM bundle_uploaders WHERE player_account_id = 'account-too-old') AS uploaders`
      ).first()
    ).toEqual({ bundles: 0, uploaders: 0 });
  });

  test('does not use a whole-request buffering helper', async () => {
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000004',
      runId: 'run-004',
      runBytes: new Uint8Array(1_500_000).fill(7)
    });
    const request = uploadRequest(fixture.body, fixture.headers);
    Object.defineProperty(request, 'arrayBuffer', {
      value: () => {
        throw new Error('whole-body buffering is forbidden');
      }
    });

    const response = await worker.fetch(request, env);
    expect(response.status).toBe(201);
  });

  test('two concurrent uploads produce one stored and one duplicate receipt', async () => {
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000005',
      runId: 'run-005'
    });
    const responses = await Promise.all([
      worker.fetch(uploadRequest(fixture.body, fixture.headers), env),
      worker.fetch(uploadRequest(fixture.body, fixture.headers), env)
    ]);

    expect(responses.map(({ status }) => status).sort((a, b) => a - b)).toEqual(
      [200, 201]
    );
  });

  test('reports created then existing for one Screenshot Bundle', async () => {
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000006',
      runId: 'run-006',
      screenshotBytes: new Uint8Array([0xff, 0xd8, 6, 0xff, 0xd9])
    });
    const first = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      env
    );
    const duplicate = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      env
    );

    expect(first.status).toBe(201);
    expect(await first.json()).toEqual({
      bundle_id: '01J00000000000000000000006',
      run_id: 'run-006',
      outcome: 'stored'
    });
    await expectGolden(duplicate, 'ingest-screenshot-duplicate');
  });

  test('parses battle JSON once per commit and logs exact duplicate drop counts for non-self and intra-bundle duplicates', async () => {
    const uploader = 'single-parse-uploader';
    const eligibleOpp = 'single-parse-eligible-opp';
    const ineligibleOpp = 'single-parse-ineligible-opp';
    const battle = (id: string, opponentId: string) => ({
      battle_id: id,
      recorded_at_ms: FIXTURE_CREATED_AT_MS - 1_000,
      day: 3,
      hour: 6,
      encounter_id: null,
      combat_kind: 'pvp',
      result: 'win',
      winner_combatant_id: 'combatant-uploader',
      loser_combatant_id: 'combatant-opponent',
      is_final_battle: false,
      player: {
        account_id: uploader,
        display_name: 'Uploader',
        hero_id: null,
        hero_name: 'Vanessa',
        rank: 'Gold',
        rating: 1200,
        level: 3,
        prestige: 20,
        victories: 2
      },
      opponent: {
        account_id: opponentId,
        display_name: 'Opponent',
        hero_id: null,
        hero_name: 'Dooley',
        rank: 'Gold',
        rating: 1200,
        level: 3,
        prestige: 20,
        victories: 2
      }
    });

    await env.DB.prepare(
      `INSERT INTO bundle_uploaders (player_account_id) VALUES (?1)`
    )
      .bind(eligibleOpp)
      .run();

    // Record D1 once for the test and clear between phases.
    const queries = recordD1(env.DB);

    // First bundle inserts two battles against eligibleOpp.
    const first = await makeBundleFixture({
      bundleId: '01J00000000000000000000010',
      runId: 'run-single-parse-1',
      uploaderAccountId: uploader,
      battles: [
        battle('battle-dup-1', eligibleOpp),
        battle('battle-dup-2', eligibleOpp)
      ]
    });
    expect(
      (await worker.fetch(uploadRequest(first.body, first.headers), env)).status
    ).toBe(201);
    expect(
      queries.filter(({ sql }) => sql.includes('json_each('))
    ).toHaveLength(1);

    // Second bundle has:
    // - 2 cross-bundle duplicates against eligibleOpp ('battle-dup-1', 'battle-dup-2') -> 2 dropped
    // - 1 fresh battle against eligibleOpp ('battle-fresh') -> inserted
    // - 1 ineligible opponent battle ('battle-skip') -> not eligible, not counted as dropped
    // - 1 self-opponent battle ('battle-self') -> inserted
    queries.length = 0;
    const second = await makeBundleFixture({
      bundleId: '01J00000000000000000000011',
      runId: 'run-single-parse-2',
      uploaderAccountId: uploader,
      battles: [
        battle('battle-dup-1', eligibleOpp),
        battle('battle-dup-2', eligibleOpp),
        battle('battle-fresh', eligibleOpp),
        battle('battle-skip', ineligibleOpp),
        battle('battle-self', uploader)
      ]
    });
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    expect(
      (await worker.fetch(uploadRequest(second.body, second.headers), env))
        .status
    ).toBe(201);

    expect(
      queries.filter(({ sql }) => sql.includes('json_each('))
    ).toHaveLength(1);
    expect(log).toHaveBeenCalledWith(
      JSON.stringify({
        event: 'bundle.projection.duplicate',
        bundle_id: '01J00000000000000000000011',
        dropped: 2
      })
    );

    // Self-only bundle skips the bundle_uploaders lookup completely.
    queries.length = 0;
    const selfOnly = await makeBundleFixture({
      bundleId: '01J00000000000000000000012',
      runId: 'run-single-parse-3',
      uploaderAccountId: uploader,
      battles: [battle('battle-self-only', uploader)]
    });
    expect(
      (await worker.fetch(uploadRequest(selfOnly.body, selfOnly.headers), env))
        .status
    ).toBe(201);
    expect(
      queries.filter(({ sql }) => sql.includes('json_each('))
    ).toHaveLength(1);
    expect(
      queries.filter(({ sql }) => sql.includes('SELECT player_account_id'))
    ).toHaveLength(0);
  });
});

describe('POST /bundles rate limit', () => {
  function untouchedStorage(limit: (options: { key: string }) => unknown) {
    return {
      ...env,
      BUNDLE_UPLOAD_RATE_LIMITER: { limit },
      DB: {
        prepare() {
          throw new Error('D1 must not be touched');
        }
      },
      BUNDLE_BUCKET: {
        put() {
          throw new Error('R2 must not be touched');
        }
      }
    } as unknown as Cloudflare.Env;
  }

  test('allows 20 upload attempts per client before throttling', async () => {
    const attempt = (ip: string) =>
      worker.fetch(
        new Request('https://mod-api-v6.bazaarplusplus.com/bundles', {
          method: 'POST',
          headers: { 'CF-Connecting-IP': ip, 'Content-Type': 'text/plain' },
          body: 'invalid'
        }),
        env
      );
    for (let n = 0; n < 20; n++)
      expect((await attempt('192.0.2.45')).status).toBe(415);
    expect((await attempt('192.0.2.45')).status).toBe(429);
    expect((await attempt('192.0.2.46')).status).toBe(415);
  });

  test('limits each client before reading headers, the body, or storage', async () => {
    const keys: string[] = [];
    const response = await worker.fetch(
      new Request('https://mod-api-v6.bazaarplusplus.com/bundles', {
        method: 'POST',
        headers: {
          'CF-Connecting-IP': '2001:db8:a:b:1:2:3:4',
          'Content-Type': 'text/plain'
        },
        body: 'not a Bundle'
      }),
      untouchedStorage(async ({ key }) => {
        keys.push(key);
        return { success: false };
      })
    );

    expect(response.status).toBe(429);
    expect(response.headers.get('retry-after')).toBe('60');
    expect(await response.json()).toMatchObject({
      error: { code: 'rate_limited', retryable: true }
    });
    expect(keys).toEqual(['2001:db8:a:b::/64']);
  });

  test('fails closed with a retryable error when the limiter is unavailable', async () => {
    const fixture = await makeBundleFixture();
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      untouchedStorage(async () => {
        throw new Error('limiter unavailable');
      })
    );

    expect(response.status).toBe(503);
    expect(await response.json()).toMatchObject({
      error: { code: 'storage_unavailable', retryable: true }
    });
  });
});
