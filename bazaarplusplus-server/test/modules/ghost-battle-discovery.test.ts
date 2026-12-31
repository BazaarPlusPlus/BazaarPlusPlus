import { env } from 'cloudflare:test';
import { afterEach, describe, expect, test, vi } from 'vitest';

import worker from '../../src/index';
import {
  signGhostSessionToken,
  verifyGhostSessionToken
} from '../../src/modules/ghost-session';
import { makeBundleFixture, uploadRequest } from '../fixtures/bundle';

const allowAllLimiters = {
  GHOST_BATTLE_RATE_LIMITER: { limit: async () => ({ success: true }) },
  GHOST_UNAUTH_RATE_LIMITER: { limit: async () => ({ success: true }) },
  ACCOUNT_RATE_LIMITER: { limit: async () => ({ success: true }) }
};

function testEnv(overrides: Partial<Cloudflare.Env> = {}): Cloudflare.Env {
  return {
    ...env,
    ...allowAllLimiters,
    ...overrides
  };
}

afterEach(() => vi.restoreAllMocks());

describe('GET /ghost-battles', () => {
  test('excludes far-future rows before limiting and signs eligible rows at one request time', async () => {
    const clock = { ms: Date.now() };
    vi.spyOn(Date, 'now').mockReturnValue(clock.ms);
    const account = 'ghost-injected-opponent';
    const bundleId = '01J00000000000000000000240';
    const objectKey = `bundles/2026-08-02/${bundleId}.bundle`;
    await env.DB.prepare(
      `INSERT INTO bundles (
        bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
        object_bytes, client_created_at_ms, stored_at_ms, available_at_ms, has_screenshot
      ) VALUES (?1, 'ghost-injected-run', 'ghost-injected-uploader', ?2, ?3,
                100, ?4, ?4, ?4, 0)`
    )
      .bind(bundleId, objectKey, 'd'.repeat(64), clock.ms)
      .run();
    await env.DB.batch(
      [1, 2, 3].map((index) =>
        env.DB.prepare(
          `INSERT INTO ghost_battle_summaries (
            uploader_account_id, battle_id, bundle_id, opponent_account_id,
            recorded_at_ms, is_final_battle, day, hour, result, winner_combatant_id, player_display_name, object_key
          ) VALUES ('ghost-injected-uploader', ?1, ?2, ?3, ?4, 0, 1, 1, 'win', 'Player', 'Uploader', ?5)`
        ).bind(
          `ghost-injected-${index}`,
          bundleId,
          account,
          index === 3 ? Number.MAX_SAFE_INTEGER : clock.ms - index,
          objectKey
        )
      )
    );

    const response = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${account}&limit=2`
      ),
      testEnv()
    );
    const { battles } = await response.json<{
      battles: Array<{
        download_url: string;
        download_expires_at_ms: number;
        opponent: Record<string, unknown>;
      }>;
    }>();

    expect(battles).toMatchObject([
      { battle_id: 'ghost-injected-1' },
      { battle_id: 'ghost-injected-2' }
    ]);
    expect(battles).toHaveLength(2);
    expect(battles[0].opponent).toMatchObject({
      level: null,
      prestige: null,
      victories: null
    });
    expect(
      battles.map(({ download_expires_at_ms }) => download_expires_at_ms)
    ).toEqual([clock.ms + 900_000, clock.ms + 900_000]);
    expect(battles[1].download_url).toBe(battles[0].download_url);
    expect(new URL(battles[0].download_url).pathname).toBe(`/${objectKey}`);
  });

  test('applies uploader eligibility without backfilling filtered history', async () => {
    const now = Date.now();
    const accountA = 'ghost-uploader-a';
    const accountB = 'ghost-opponent-b';
    const old = await makeBundleFixture({
      bundleId: '01J00000000000000000000201',
      runId: 'ghost-run-a-old',
      uploaderAccountId: accountA,
      opponentAccountId: accountB,
      createdAtMs: now - 30_000,
      battles: undefined
    });
    const bSelf = await makeBundleFixture({
      bundleId: '01J00000000000000000000202',
      runId: 'ghost-run-b-self',
      uploaderAccountId: accountB,
      opponentAccountId: accountB,
      createdAtMs: now - 20_000
    });
    const fresh = await makeBundleFixture({
      bundleId: '01J00000000000000000000203',
      runId: 'ghost-run-a-fresh',
      uploaderAccountId: accountA,
      opponentAccountId: accountB,
      createdAtMs: now - 10_000,
      battles: [
        {
          battle_id: 'battle-a-fresh',
          recorded_at_ms: now - 10_001,
          day: 11,
          hour: 3,
          encounter_id: null,
          combat_kind: 'pvp',
          result: 'loss',
          winner_combatant_id: 'combatant-b',
          loser_combatant_id: 'combatant-a',
          is_final_battle: false,
          player: {
            account_id: accountA,
            display_name: 'A',
            hero_id: null,
            hero_name: 'Vanessa',
            rank: null,
            rating: null,
            level: 9,
            prestige: 1,
            victories: 5
          },
          opponent: {
            account_id: accountB,
            display_name: 'B',
            hero_id: null,
            hero_name: 'Pygmalien',
            rank: null,
            rating: null,
            level: 9,
            prestige: 1,
            victories: 6
          }
        }
      ]
    });

    for (const fixture of [old, bSelf, fresh]) {
      const uploaded = await worker.fetch(
        uploadRequest(fixture.body, fixture.headers),
        env
      );
      expect(uploaded.status).toBe(201);
    }
    expect(
      await env.DB.prepare(
        `SELECT g.object_key, g.object_key = b.object_key AS matches
         FROM ghost_battle_summaries AS g JOIN bundles AS b USING (bundle_id)
         WHERE g.battle_id = 'battle-a-fresh'`
      ).first()
    ).toEqual({
      object_key: expect.stringMatching(
        /^bundles\/\d{4}-\d{2}-\d{2}\/01J00000000000000000000203\.bundle$/
      ),
      matches: 1
    });

    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const response = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${accountB}`,
        { headers: { 'CF-Connecting-IP': '203.0.113.9' } }
      ),
      testEnv()
    );
    expect(response.status).toBe(200);
    const body = await response.json<{
      battles: Array<Record<string, unknown>>;
    }>();
    expect(body.battles.map(({ battle_id }) => battle_id)).toEqual([
      'battle-a-fresh',
      'battle-001'
    ]);
    expect(body.battles[0]).toMatchObject({
      bundle_id: '01J00000000000000000000203',
      opponent: { account_id: accountB },
      player: { account_id: accountA },
      is_final_battle: false
    });
    expect(
      new URL(body.battles[0].download_url as string).searchParams.get(
        'X-Amz-Expires'
      )
    ).toBe('900');
    const event = log.mock.calls
      .map(([line]) => JSON.parse(String(line)) as Record<string, unknown>)
      .find(({ event }) => event === 'ghost.discovery');
    expect(event).toMatchObject({
      auth: 'none',
      row_count: 2,
      limited: false,
      rate_limit_ms: expect.any(Number),
      query_ms: expect.any(Number),
      total_ms: expect.any(Number)
    });
  });

  test('rate limits before parsing the query or touching D1', async () => {
    let key = '';
    let databaseTouched = false;
    const blockedEnv = {
      ...env,
      GHOST_BATTLE_RATE_LIMITER: {
        async limit(options: { key: string }) {
          key = options.key;
          return { success: false };
        }
      },
      DB: {
        prepare() {
          databaseTouched = true;
          throw new Error('D1 must not be touched');
        }
      }
    } as unknown as Cloudflare.Env;
    const response = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles?bad=query',
        {
          headers: { 'CF-Connecting-IP': '198.51.100.7' }
        }
      ),
      blockedEnv
    );

    expect(response.status).toBe(429);
    expect(response.headers.get('retry-after')).toBe('60');
    expect(key).toBe('198.51.100.7');
    expect(databaseTouched).toBe(false);
  });

  test.each([
    ['198.51.100.7', '198.51.100.7'],
    ['2001:db8:a:b:1:2:3:4', '2001:db8:a:b::/64'],
    ['2001:DB8:0a:00b::1', '2001:db8:a:b::/64'],
    ['2001:db8::1', '2001:db8:0:0::/64'],
    ['::ffff:198.51.100.7', '0:0:0:0::/64'],
    ['1::2:3:4:5:6:7', '1:0:2:3::/64'],
    ['not::an::address', 'not::an::address'],
    [null, 'unknown']
  ])('counts client %s as %s', async (address, expected) => {
    let key = '';
    await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=x',
        { headers: address === null ? {} : { 'CF-Connecting-IP': address } }
      ),
      {
        ...env,
        GHOST_BATTLE_RATE_LIMITER: {
          async limit(options: { key: string }) {
            key = options.key;
            return { success: false };
          }
        }
      }
    );

    expect(key).toBe(expected);
  });

  test('preserves the first cross-Bundle projection for one uploader and battle ID', async () => {
    const account = 'ghost-duplicate-uploader';
    const first = await makeBundleFixture({
      bundleId: '01J00000000000000000000211',
      runId: 'ghost-duplicate-run-1',
      uploaderAccountId: account,
      opponentAccountId: account,
      createdAtMs: Date.now() - 2_000
    });
    const second = await makeBundleFixture({
      bundleId: '01J00000000000000000000212',
      runId: 'ghost-duplicate-run-2',
      uploaderAccountId: account,
      opponentAccountId: account,
      createdAtMs: Date.now() - 1_000
    });
    expect(
      (await worker.fetch(uploadRequest(first.body, first.headers), env)).status
    ).toBe(201);
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    expect(
      (await worker.fetch(uploadRequest(second.body, second.headers), env))
        .status
    ).toBe(201);
    expect(log).toHaveBeenCalledWith(
      JSON.stringify({
        event: 'bundle.projection.duplicate',
        bundle_id: '01J00000000000000000000212',
        dropped: 1
      })
    );

    const response = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${account}`
      ),
      testEnv()
    );
    const body = await response.json<{
      battles: Array<{ bundle_id: string }>;
    }>();
    expect(body.battles).toHaveLength(1);
    expect(body.battles[0].bundle_id).toBe('01J00000000000000000000211');
  });

  test('enforces the 5-day window and 200-row maximum', async () => {
    const account = 'ghost-cap-opponent';
    const bundleId = '01J00000000000000000000220';
    const objectKey = `bundles/2026-08-02/${bundleId}.bundle`;
    const now = Date.now();
    await env.DB.prepare(
      `INSERT INTO bundles (
        bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
        object_bytes, client_created_at_ms, stored_at_ms, available_at_ms, has_screenshot
      ) VALUES (?1, 'ghost-cap-run', 'ghost-cap-uploader', ?2, ?3,
                100, ?4, ?4, ?4, 0)`
    )
      .bind(bundleId, objectKey, 'c'.repeat(64), now)
      .run();
    const statements = Array.from({ length: 202 }, (_, index) =>
      env.DB.prepare(
        `INSERT INTO ghost_battle_summaries (
          uploader_account_id, battle_id, bundle_id, opponent_account_id,
          recorded_at_ms, is_final_battle, day, hour, result, winner_combatant_id, player_display_name, object_key
        ) VALUES ('ghost-cap-uploader', ?1, ?2, ?3, ?4, 0, 1, 1, 'win', 'Player', ?5, ?6)`
      ).bind(
        `ghost-cap-${String(index).padStart(3, '0')}`,
        bundleId,
        account,
        index === 201 ? now - 6 * 86_400_000 : now - index,
        'Uploader',
        objectKey
      )
    );
    for (let offset = 0; offset < statements.length; offset += 50) {
      await env.DB.batch(statements.slice(offset, offset + 50));
    }

    const response = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${account}`
      ),
      testEnv()
    );
    const body = await response.json<{
      battles: Array<{ battle_id: string }>;
    }>();
    expect(body.battles).toHaveLength(200);
    expect(body.battles[0].battle_id).toBe('ghost-cap-000');
    expect(body.battles.at(-1)?.battle_id).toBe('ghost-cap-199');
    expect(
      body.battles.some(({ battle_id }) => battle_id === 'ghost-cap-201')
    ).toBe(false);
  });

  test('keeps both uploader directions when both players upload the same Battle', async () => {
    const accountA = 'ghost-direction-a';
    const accountB = 'ghost-direction-b';
    // Older than the Ghost lookback, still inside upload retention.
    const seedCreatedAtMs = Date.now() - 6 * 86_400_000;
    const fixtures = [
      await makeBundleFixture({
        bundleId: '01J00000000000000000000231',
        runId: 'ghost-direction-seed-a',
        uploaderAccountId: accountA,
        battleId: 'ghost-direction-seed-a',
        createdAtMs: seedCreatedAtMs
      }),
      await makeBundleFixture({
        bundleId: '01J00000000000000000000232',
        runId: 'ghost-direction-seed-b',
        uploaderAccountId: accountB,
        battleId: 'ghost-direction-seed-b',
        createdAtMs: seedCreatedAtMs
      }),
      await makeBundleFixture({
        bundleId: '01J00000000000000000000233',
        runId: 'ghost-direction-run-a',
        uploaderAccountId: accountA,
        opponentAccountId: accountB,
        createdAtMs: Date.now() - 2_000
      }),
      await makeBundleFixture({
        bundleId: '01J00000000000000000000234',
        runId: 'ghost-direction-run-b',
        uploaderAccountId: accountB,
        opponentAccountId: accountA,
        createdAtMs: Date.now() - 1_000
      })
    ];
    for (const fixture of fixtures) {
      expect(
        (await worker.fetch(uploadRequest(fixture.body, fixture.headers), env))
          .status
      ).toBe(201);
    }

    const [forA, forB] = await Promise.all(
      [accountA, accountB].map(async (account) => {
        const response = await worker.fetch(
          new Request(
            `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${account}`
          ),
          testEnv()
        );
        return response.json<{
          battles: Array<{ battle_id: string; player: { account_id: string } }>;
        }>();
      })
    );
    expect(forA.battles).toMatchObject([
      { battle_id: 'battle-001', player: { account_id: accountB } }
    ]);
    expect(forB.battles).toMatchObject([
      { battle_id: 'battle-001', player: { account_id: accountA } }
    ]);
  });

  test('returns storage_unavailable when the Ghost query fails', async () => {
    const failingEnv = testEnv({
      DB: {
        prepare() {
          throw new Error('injected D1 query failure');
        }
      } as unknown as D1Database
    });

    const response = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=ghost-query-failure'
      ),
      failingEnv
    );
    expect(response.status).toBe(503);
    const body = await response.json<{
      error: { code: string; retryable: boolean; request_id: string };
    }>();
    expect(body.error).toMatchObject({
      code: 'storage_unavailable',
      retryable: true
    });
    expect(body.error.request_id).toBeTruthy();
  });

  test('returns storage_unavailable when download signing fails', async () => {
    const account = 'ghost-signing-failure-opponent';
    const bundleId = '01J00000000000000000000241';
    const objectKey = `bundles/2026-08-02/${bundleId}.bundle`;
    await env.DB.prepare(
      `INSERT INTO bundles (
        bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
        object_bytes, client_created_at_ms, stored_at_ms, available_at_ms, has_screenshot
      ) VALUES (?1, 'ghost-signing-failure-run', 'ghost-signing-failure-uploader', ?2, ?3,
                100, ?4, ?4, ?4, 0)`
    )
      .bind(bundleId, objectKey, 'e'.repeat(64), Date.now())
      .run();
    await env.DB.prepare(
      `INSERT INTO ghost_battle_summaries (
        uploader_account_id, battle_id, bundle_id, opponent_account_id,
        recorded_at_ms, is_final_battle, day, hour, result, winner_combatant_id, player_display_name, object_key
      ) VALUES ('ghost-signing-failure-uploader', 'ghost-signing-failure-battle', ?1, ?2, ?3, 0, 1, 1, 'win', 'Player', 'Uploader', ?4)`
    )
      .bind(bundleId, account, Date.now(), objectKey)
      .run();

    vi.spyOn(crypto.subtle, 'sign').mockRejectedValue(
      new Error('signing failure')
    );
    const response = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${account}`
      ),
      testEnv()
    );
    expect(response.status).toBe(503);
    expect(await response.json()).toMatchObject({
      error: {
        code: 'storage_unavailable',
        message: 'Ghost Battle URL signing failed',
        retryable: true
      }
    });
  });

  test('enforces the stricter unauthenticated limiter only on legacy requests in optional mode', async () => {
    let unauthCalls = 0;
    const account = 'ghost-unauth-limit-account';
    const { sessionToken } = await signGhostSessionToken(
      env.ACCOUNT_CODE_SECRET!,
      account
    );
    const limitedEnv = testEnv({
      GHOST_AUTH_MODE: 'optional',
      GHOST_UNAUTH_RATE_LIMITER: {
        async limit() {
          unauthCalls += 1;
          return { success: false };
        }
      }
    });

    const unauthRes = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${account}`,
        { headers: { 'CF-Connecting-IP': '198.51.100.44' } }
      ),
      limitedEnv
    );
    expect(unauthRes.status).toBe(429);
    expect(unauthRes.headers.get('retry-after')).toBe('60');
    expect(unauthCalls).toBe(1);

    const authRes = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${account}`,
        {
          headers: {
            'CF-Connecting-IP': '198.51.100.44',
            Authorization: `Bearer ${sessionToken}`
          }
        }
      ),
      limitedEnv
    );
    expect(authRes.status).toBe(200);
    expect(unauthCalls).toBe(1);
  });

  test('authenticated session scopes discovery to the verified account and allows omitting player_account_id', async () => {
    const now = Date.now();
    const account = 'ghost-auth-owner';
    const otherAccount = 'ghost-auth-other';
    const fixture = await makeBundleFixture({
      bundleId: '01J00000000000000000000251',
      runId: 'ghost-auth-run-1',
      uploaderAccountId: account,
      opponentAccountId: account,
      createdAtMs: now - 5_000
    });
    expect(
      (await worker.fetch(uploadRequest(fixture.body, fixture.headers), env))
        .status
    ).toBe(201);

    const { sessionToken } = await signGhostSessionToken(
      env.ACCOUNT_CODE_SECRET!,
      account,
      now
    );
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);

    const omittedQuery = await worker.fetch(
      new Request('https://mod-api-v6.bazaarplusplus.com/ghost-battles', {
        headers: { Authorization: `Bearer ${sessionToken}` }
      }),
      testEnv({ GHOST_AUTH_MODE: 'required' })
    );
    expect(omittedQuery.status).toBe(200);
    const body = await omittedQuery.json<{
      battles: Array<{ opponent: { account_id: string } }>;
    }>();
    expect(body.battles).toHaveLength(1);
    expect(body.battles[0].opponent.account_id).toBe(account);
    const event = log.mock.calls
      .map(([line]) => JSON.parse(String(line)) as Record<string, unknown>)
      .find(({ event }) => event === 'ghost.discovery');
    expect(event).toMatchObject({ auth: 'session', row_count: 1 });

    const mismatch = await worker.fetch(
      new Request(
        `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${otherAccount}`,
        { headers: { Authorization: `Bearer ${sessionToken}` } }
      ),
      testEnv({ GHOST_AUTH_MODE: 'required' })
    );
    expect(mismatch.status).toBe(409);
    expect(await mismatch.json()).toMatchObject({
      error: { code: 'account_mismatch', retryable: false }
    });
  });

  test('rejects invalid, tampered, expired, or wrong-scheme Authorization headers even in optional mode', async () => {
    const now = Date.now();
    const { sessionToken } = await signGhostSessionToken(
      env.ACCOUNT_CODE_SECRET!,
      'ghost-bad-token-acct',
      now
    );
    const parts = sessionToken.split('.');
    const base64UrlAlphabet =
      'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';
    const tampered = `${parts[0]}.${parts[1]}.${parts[2].startsWith('A') ? 'B' : 'A'}${parts[2].slice(1)}`;
    const lastSigIndex = base64UrlAlphabet.indexOf(parts[2].slice(-1));
    expect(lastSigIndex % 4).toBe(0);
    const nonCanonicalSig = `${parts[0]}.${parts[1]}.${parts[2].slice(0, -1)}${base64UrlAlphabet[lastSigIndex + 1]}`;
    const expired = (
      await signGhostSessionToken(
        env.ACCOUNT_CODE_SECRET!,
        'ghost-bad-token-acct',
        now - 13 * 60 * 60 * 1000
      )
    ).sessionToken;

    for (const header of [
      '',
      'Basic dXNlcjpwYXNz',
      'Bearer',
      'Bearer not-a-token',
      `Bearer ${tampered}`,
      `Bearer ${nonCanonicalSig}`,
      `Bearer ${expired}`
    ]) {
      const response = await worker.fetch(
        new Request(
          'https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=ghost-bad-token-acct',
          { headers: { Authorization: header } }
        ),
        testEnv({ GHOST_AUTH_MODE: 'optional' })
      );
      expect(response.status, `header=${header}`).toBe(401);
      expect(await response.json()).toMatchObject({
        error: { code: 'unauthorized', retryable: false }
      });
    }
  });

  test('required auth mode rejects unauthenticated callers before query parsing or D1 access', async () => {
    let dbTouched = false;
    const response = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles?unknown=1'
      ),
      testEnv({
        GHOST_AUTH_MODE: 'required',
        DB: {
          prepare() {
            dbTouched = true;
            throw new Error('DB must not be touched');
          }
        } as unknown as D1Database
      })
    );
    expect(response.status).toBe(401);
    expect(await response.json()).toMatchObject({
      error: { code: 'unauthorized', retryable: false }
    });
    expect(dbTouched).toBe(false);
  });

  test('invalid GHOST_AUTH_MODE fails closed with internal_error', async () => {
    const errorLog = vi
      .spyOn(console, 'error')
      .mockImplementation(() => undefined);
    const response = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=account-local'
      ),
      testEnv({ GHOST_AUTH_MODE: 'requried' })
    );
    expect(response.status).toBe(500);
    expect(await response.json()).toMatchObject({
      error: { code: 'internal_error', retryable: true }
    });
    expect(errorLog).toHaveBeenCalledOnce();
  });
});

describe('POST /ghost-battles/session', () => {
  const sessionRequest = (body: unknown) =>
    new Request('https://mod-api-v6.bazaarplusplus.com/ghost-battles/session', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body)
    });

  test('issues a 12-hour stateless session token for legacy and Bazaar.Sdk game credentials', async () => {
    const now = 1_789_210_000_000;
    vi.spyOn(Date, 'now').mockReturnValue(now);
    const fetchSpy = vi.spyOn(globalThis, 'fetch');

    fetchSpy.mockResolvedValueOnce(
      new Response(
        JSON.stringify({ id: 'legacy-uuid-acct', userName: 'LegacyPlayer' }),
        { status: 200, headers: { 'Content-Type': 'application/json' } }
      )
    );
    const legacyRes = await worker.fetch(
      sessionRequest({
        game_token: 'legacy-tok',
        game_account_id: 'legacy-uuid-acct',
        platform: 'Steam',
        flavor: 'Paid'
      }),
      testEnv()
    );
    expect(legacyRes.status).toBe(200);
    const legacyBody = await legacyRes.json<{
      session_token: string;
      account_id: string;
      expires_at_ms: number;
    }>();
    expect(legacyBody.account_id).toBe('legacy-uuid-acct');
    expect(legacyBody.expires_at_ms).toBe(now + 12 * 60 * 60 * 1000);
    expect(legacyBody.session_token).toMatch(/^bppg1\./);
    expect(
      await verifyGhostSessionToken(
        env.ACCOUNT_CODE_SECRET!,
        legacyBody.session_token,
        now
      )
    ).toEqual({
      gameAccountId: 'legacy-uuid-acct',
      attested: false,
      expiresAtMs: now + 12 * 60 * 60 * 1000
    });

    fetchSpy.mockResolvedValueOnce(
      new Response(
        '{"id":9007199254740993,"player":{"profile":{"username":"SdkPlayer"}}}',
        { status: 200, headers: { 'Content-Type': 'application/json' } }
      )
    );
    const sdkRes = await worker.fetch(
      sessionRequest({
        auth_provider: 'sdk',
        game_token: 'sdk-tok',
        game_account_id: '9007199254740993'
      }),
      testEnv()
    );
    expect(sdkRes.status).toBe(200);
    const sdkBody = await sdkRes.json<{
      session_token: string;
      account_id: string;
      expires_at_ms: number;
    }>();
    expect(sdkBody.account_id).toBe('9007199254740993');
    expect(
      await verifyGhostSessionToken(
        env.ACCOUNT_CODE_SECRET!,
        sdkBody.session_token,
        now
      )
    ).toEqual({
      gameAccountId: '9007199254740993',
      attested: false,
      expiresAtMs: now + 12 * 60 * 60 * 1000
    });
  });

  test('rejects invalid game tokens, account mismatches, and upstream errors', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch');

    fetchSpy.mockResolvedValueOnce(new Response('denied', { status: 401 }));
    const rejected = await worker.fetch(
      sessionRequest({
        game_token: 'bad-tok',
        game_account_id: 'acct-1',
        platform: 'Steam',
        flavor: 'Paid'
      }),
      testEnv()
    );
    expect(rejected.status).toBe(401);
    expect(await rejected.json()).toMatchObject({
      error: { code: 'game_token_rejected', retryable: false }
    });

    fetchSpy.mockResolvedValueOnce(
      new Response(JSON.stringify({ id: 'other-acct', userName: 'Other' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' }
      })
    );
    const mismatch = await worker.fetch(
      sessionRequest({
        game_token: 'valid-tok',
        game_account_id: 'acct-1',
        platform: 'Steam',
        flavor: 'Paid'
      }),
      testEnv()
    );
    expect(mismatch.status).toBe(409);
    expect(await mismatch.json()).toMatchObject({
      error: { code: 'account_mismatch', retryable: false }
    });

    const errorLog = vi
      .spyOn(console, 'error')
      .mockImplementation(() => undefined);
    fetchSpy.mockResolvedValueOnce(
      new Response('upstream down', { status: 503 })
    );
    const unavailable = await worker.fetch(
      sessionRequest({
        game_token: 'valid-tok',
        game_account_id: 'acct-1',
        platform: 'Steam',
        flavor: 'Paid'
      }),
      testEnv()
    );
    expect(unavailable.status).toBe(502);
    expect(await unavailable.json()).toMatchObject({
      error: { code: 'game_api_unavailable', retryable: true }
    });
    expect(errorLog).toHaveBeenCalledOnce();
  });
});
