import { createScheduledController, env } from 'cloudflare:test';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

import type { Env } from '../../src/env';
import { PublicReviewPayload } from '../../src/http/schemas';
import worker from '../../src/index';
import {
  D1_RETENTION_MS,
  R2_RETENTION_MS,
  REVIEW_BATCH_MAX_ITEMS,
  REVIEW_JSON_MAX_BYTES,
  REVIEW_SHARE_TTL_MS,
  REVIEW_PAYLOAD_MAX_BYTES
} from '../../src/limits';
import { hashPassword, sha256Hex } from '../../src/modules/account-crypto';
import { handleWebApiRequest } from '../../src/modules/web-account-api';

import { seedBundleBacklog } from '../fixtures/backlog';

const MOD_ORIGIN = 'https://mod-api-v6.bazaarplusplus.com';
const SITE_ORIGIN = 'https://bazaarplusplus.com';
const RUN_ID = '00000000-0000-4000-8000-000000000002';
const STORED_AT_MS = Date.UTC(2026, 10, 20, 13, 0);

const PAYLOAD = {
  v: 1,
  rev: '1',
  s: 83,
  title: 'god_hand_master',
  badges: ['comeback_king', 'safe_hunter'],
  n: 70,
  t1: 52,
  t2: 11,
  hl: [0],
  c: [
    {
      d: 1,
      h: 0,
      k: 's',
      ok: 1,
      p: 0,
      r: 0,
      o: [
        ['template-0', 'top', null, 1],
        ['template-1', 'alt', null, 2],
        ['template-2', 'bold', null, null]
      ],
      tag: 'brilliant'
    }
  ]
};

beforeEach(async () => {
  await env.REVIEWS_DB.batch(
    [
      'account_review_achievement_runs',
      'account_review_achievements',
      'run_choice_reviews'
    ].map((table) => env.REVIEWS_DB.prepare(`DELETE FROM ${table}`))
  );
  await env.DB.batch(
    ['bpp_web_sessions', 'bpp_accounts', 'bundles'].map((table) =>
      env.DB.prepare(`DELETE FROM ${table}`)
    )
  );
});
afterEach(() => vi.restoreAllMocks());

async function gzip(bytes: Uint8Array): Promise<Uint8Array> {
  const stream = new Response(bytes).body!.pipeThrough(
    new CompressionStream('gzip')
  );
  return new Uint8Array(await new Response(stream).arrayBuffer());
}

function base64(bytes: Uint8Array): string {
  let binary = '';
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary);
}

async function review(
  overrides: Record<string, unknown> = {},
  payload: unknown = PAYLOAD
): Promise<Record<string, unknown>> {
  const bytes = await gzip(new TextEncoder().encode(JSON.stringify(payload)));
  return {
    run_id: RUN_ID,
    hero: 'Jules',
    rev: '1',
    title: 'god_hand_master',
    badges_json: '["comeback_king","safe_hunter"]',
    stored_at_ms: STORED_AT_MS,
    payload_gz_b64: base64(bytes),
    ...overrides
  };
}

function push(
  body: unknown,
  token: string | null = env.REVIEW_INGEST_TOKEN ?? null,
  bindings: Env = env
): Promise<Response> {
  return worker.fetch(
    new Request(`${MOD_ORIGIN}/internal/reviews/batch`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        ...(token === null ? {} : { Authorization: `Bearer ${token}` })
      },
      body: typeof body === 'string' ? body : JSON.stringify(body)
    }),
    bindings
  );
}

async function storedReviews() {
  return (
    await env.REVIEWS_DB.prepare(
      `SELECT run_id, hero, rev, title, badges_json, stored_at_ms
       FROM run_choice_reviews ORDER BY run_id`
    ).all()
  ).results;
}

async function errorOf(response: Response) {
  return (
    await response.json<{
      error: { code: string; details?: Record<string, unknown> };
    }>()
  ).error;
}

describe('POST /internal/reviews/batch authentication', () => {
  test.each([
    ['no token', null, 401, 'unauthorized'],
    ['an unknown token', 'E'.repeat(43), 401, 'unauthorized'],
    ['another scope', env.BUNDLE_SYNC_TOKEN, 403, 'insufficient_scope']
  ])('%s is refused and stores nothing', async (_, token, status, code) => {
    const response = await push({ reviews: [await review()] }, token);
    expect(response.status).toBe(status);
    expect((await errorOf(response)).code).toBe(code);
    expect(await storedReviews()).toEqual([]);
  });

  async function serviceGet(
    path: string,
    token: string | undefined,
    bindings: Env
  ) {
    return worker.fetch(
      new Request(MOD_ORIGIN + path, {
        headers: { Authorization: `Bearer ${token}` }
      }),
      bindings
    );
  }

  test.each([undefined, '', 'malformed'])(
    'isolates an unconfigured or malformed review secret (%s)',
    async (secret) => {
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const bindings = { ...env, REVIEW_INGEST_TOKEN: secret };
      const response = await push(
        { reviews: [await review()] },
        env.REVIEW_INGEST_TOKEN,
        bindings
      );
      expect(response.status).toBe(500);
      expect((await errorOf(response)).code).toBe('internal_error');
      expect(await storedReviews()).toEqual([]);
      const window = `?available_from_ms=${Date.now() - 120_000}`;
      expect(
        (await serviceGet('/bundles' + window, env.BUNDLE_SYNC_TOKEN, bindings))
          .status
      ).toBe(200);
      expect(
        (
          await serviceGet(
            '/bazaardb/bundles' + window,
            env.BAZAARDB_DELIVERY_TOKEN,
            bindings
          )
        ).status
      ).toBe(200);
      expect(
        (
          await serviceGet(
            '/bot/players?name=absent',
            env.BOT_STATS_TOKEN,
            bindings
          )
        ).status
      ).toBe(200);
    }
  );

  test('a duplicate review credential closes both affected scopes', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const bindings = { ...env, REVIEW_INGEST_TOKEN: env.BUNDLE_SYNC_TOKEN };
    expect(
      (
        await push(
          { reviews: [await review()] },
          env.BUNDLE_SYNC_TOKEN,
          bindings
        )
      ).status
    ).toBe(500);
    expect(
      (await serviceGet('/bundles', env.BUNDLE_SYNC_TOKEN, bindings)).status
    ).toBe(500);
    expect(
      (
        await serviceGet(
          '/bot/players?name=absent',
          env.BOT_STATS_TOKEN,
          bindings
        )
      ).status
    ).toBe(200);
  });
});

describe('POST /internal/reviews/batch validation', () => {
  const gzipMagic = (length: number) => {
    const bytes = new Uint8Array(length);
    bytes.set([0x1f, 0x8b]);
    return bytes;
  };

  test.each<[string, () => unknown, string | undefined]>([
    ['a body that is not JSON', () => '{', undefined],
    [
      'an extra envelope field',
      async () => ({ reviews: [await review()], extra: true }),
      'extra'
    ],
    [
      'an extra review field',
      async () => ({ reviews: [await review({ extra: true })] }),
      'extra'
    ],
    ['an empty batch', () => ({ reviews: [] }), 'reviews'],
    [
      'more than the batch limit',
      async () => ({
        reviews: Array<unknown>(REVIEW_BATCH_MAX_ITEMS + 1).fill(await review())
      }),
      'reviews'
    ],
    [
      'bad base64',
      async () => ({ reviews: [await review({ payload_gz_b64: '!!!!' })] }),
      'payload_gz_b64'
    ],
    [
      'bytes that are not gzip',
      async () => ({
        reviews: [await review({ payload_gz_b64: btoa('plain') })]
      }),
      'payload_gz_b64'
    ],
    [
      'an oversized payload',
      async () => ({
        reviews: [
          await review({
            payload_gz_b64: base64(gzipMagic(REVIEW_PAYLOAD_MAX_BYTES + 1))
          })
        ]
      }),
      'payload_gz_b64'
    ],
    [
      'a removed metadata field',
      async () => ({ reviews: [await review({ tier: 'S' })] }),
      'tier'
    ],
    [
      'badges that are not a JSON array of strings',
      async () => ({ reviews: [await review({ badges_json: '{"a":1}' })] }),
      'badges_json'
    ],
    [
      'an empty run id',
      async () => ({ reviews: [await review({ run_id: '' })] }),
      'run_id'
    ]
  ])('%s returns 400 and stores nothing', async (_, body, field) => {
    const response = await push(await body());
    expect(response.status).toBe(400);
    const error = await errorOf(response);
    expect(error.code).toBe('invalid_body');
    expect(error.details?.field).toBe(field);
    expect(await storedReviews()).toEqual([]);
  });

  test('cancels oversized review batches before parsing or writing', async () => {
    const cancel = vi.fn();
    const body = new ReadableStream<Uint8Array>(
      {
        start(controller) {
          controller.enqueue(new Uint8Array(18 * 1024 * 1024));
          controller.enqueue(new Uint8Array([1]));
        },
        pull(controller) {
          controller.close();
        },
        cancel
      },
      { highWaterMark: 0 }
    );
    const response = await worker.fetch(
      new Request(MOD_ORIGIN + '/internal/reviews/batch', {
        method: 'POST',
        headers: {
          Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}`,
          'Content-Type': 'application/json'
        },
        body
      }),
      env
    );
    expect(response.status).toBe(400);
    expect(cancel).toHaveBeenCalled();
    expect(await storedReviews()).toEqual([]);
  });

  test('one invalid item rejects the whole batch', async () => {
    const response = await push({
      reviews: [await review(), await review({ run_id: 'run-b', hero: '' })]
    });
    expect(response.status).toBe(400);
    expect((await errorOf(response)).details).toEqual({
      index: 1,
      field: 'hero'
    });
    expect(await storedReviews()).toEqual([]);
  });

  test('a payload at the size limit and a null title are accepted', async () => {
    const response = await push({
      reviews: [
        await review({
          title: null,
          badges_json: '[]',
          payload_gz_b64: base64(gzipMagic(REVIEW_PAYLOAD_MAX_BYTES))
        })
      ]
    });
    expect(response.status).toBe(200);
    expect(await storedReviews()).toMatchObject([
      { title: null, badges_json: '[]' }
    ]);
  });
});

describe('review storage', () => {
  test('a batch is stored and a later revision replaces the Run row', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(1000);
    const first = await push({
      reviews: [await review(), await review({ run_id: 'run-b', hero: 'Mak' })]
    });
    expect(first.status).toBe(200);
    expect(await first.json()).toEqual({ ok: true, upserted: 2 });
    expect(await storedReviews()).toMatchObject([
      { run_id: RUN_ID, hero: 'Jules', rev: '1', title: 'god_hand_master' },
      { run_id: 'run-b', hero: 'Mak', rev: '1' }
    ]);

    vi.spyOn(Date, 'now').mockReturnValue(2000);
    const bumped = await review(
      { rev: '2', title: 'grand_calculator' },
      { ...PAYLOAD, rev: '2', s: 91.5 }
    );
    const second = await push({ reviews: [bumped] });
    expect(await second.json()).toEqual({ ok: true, upserted: 1 });
    expect(await storedReviews()).toMatchObject([
      {
        run_id: RUN_ID,
        rev: '2',
        title: 'grand_calculator'
      },
      { run_id: 'run-b', rev: '1' }
    ]);
    expect(
      (
        await env.REVIEWS_DB.prepare(
          'SELECT run_id, updated_at_ms FROM run_choice_reviews ORDER BY run_id'
        ).all()
      ).results
    ).toEqual([
      { run_id: RUN_ID, updated_at_ms: 2000 },
      { run_id: 'run-b', updated_at_ms: 1000 }
    ]);
  });

  test('ingest stores reviews exclusively in the dedicated database', async () => {
    const response = await push({ reviews: [await review()] });
    expect(response.status).toBe(200);
    expect(await storedReviews()).toHaveLength(1);
    expect(
      await env.DB.prepare(
        "SELECT name FROM sqlite_schema WHERE name = 'run_choice_reviews'"
      ).first()
    ).toBeNull();
  });

  test('a storage failure is retryable', async () => {
    const response = await push(
      { reviews: [await review()] },
      env.REVIEW_INGEST_TOKEN,
      {
        ...env,
        REVIEWS_DB: {
          prepare: () => ({ bind: () => ({}) }),
          batch: async () => {
            throw new Error('unavailable');
          }
        } as unknown as D1Database
      }
    );
    expect(response.status).toBe(503);
    expect((await errorOf(response)).code).toBe('storage_unavailable');
  });
});

describe('owner reviews and public Share IDs', () => {
  const OWNER = 'A'.repeat(43);
  const STRANGER = 'B'.repeat(43);

  async function seedRecord(): Promise<void> {
    const now = Date.now();
    const bundleId = '01J00000000000000000000801';
    await env.DB.batch([
      env.DB.prepare(
        `INSERT INTO bpp_accounts (
           account_id, email, password_hash, game_account_id, linked_at_ms,
           created_at_ms, updated_at_ms
         ) VALUES ('review-owner', 'owner@example.com', 'x', 'game-owner', 1, 1, 1),
                  ('review-stranger', 'stranger@example.com', 'x', 'game-stranger', 1, 1, 1)`
      ),
      env.DB.prepare(
        `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
         VALUES (?1, 'review-owner', 1, ?3), (?2, 'review-stranger', 1, ?3)`
      ).bind(await sha256Hex(OWNER), await sha256Hex(STRANGER), now + 60_000),
      env.DB.prepare(
        `INSERT INTO bundles (
           bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
           object_bytes, client_created_at_ms, stored_at_ms, available_at_ms,
           has_screenshot, ended_at_ms, hero, victories, losses, prestige
         ) VALUES (?1, ?2, 'game-owner', ?3, ?4, 100, ?5, ?5, ?5, 0, ?5, 'Mak', 10, 2, 20)`
      ).bind(
        bundleId,
        RUN_ID,
        `bundles/2026-12-01/${bundleId}.bundle`,
        'a'.repeat(64),
        now
      )
    ]);
  }

  function ownerBindings(): Env {
    const allow = { limit: async () => ({ success: true }) };
    return {
      ...env,
      ACCOUNT_RATE_LIMITER: allow,
      WEB_READ_RATE_LIMITER: allow,
      LOGIN_EMAIL_RATE_LIMITER: allow
    };
  }

  function accountGet(
    path: string,
    session?: string,
    bindings: Env = ownerBindings()
  ): Promise<Response> {
    return handleWebApiRequest(
      new Request(`${SITE_ORIGIN}${path}`, {
        headers:
          session === undefined
            ? {}
            : { Cookie: `__Host-bpp_session=${session}` }
      }),
      bindings
    );
  }

  function get(runId: string, session?: string) {
    return accountGet(`/api/runs/${runId}/review`, session);
  }

  function mint(session?: string, origin = SITE_ORIGIN) {
    return handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/runs/${RUN_ID}/review/share`, {
        method: 'POST',
        headers: {
          Origin: origin,
          ...(session && { Cookie: `__Host-bpp_session=${session}` })
        }
      }),
      ownerBindings()
    );
  }

  function shared(shareId: string) {
    return handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/reviews/shared/${shareId}`),
      env
    );
  }

  test('limits public shares by client before querying reviews', async () => {
    const limit = vi.fn(async () => ({ success: false }));
    const prepare = vi.spyOn(env.REVIEWS_DB, 'prepare');
    const response = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/reviews/shared/abcd1234`, {
        headers: { 'CF-Connecting-IP': '192.0.2.1' }
      }),
      { ...env, SHARED_REVIEW_RATE_LIMITER: { limit } }
    );
    expect(limit).toHaveBeenCalledWith({ key: '192.0.2.1' });
    expect(prepare).not.toHaveBeenCalled();
    expect(response.status).toBe(429);
    expect(response.headers.get('Retry-After')).toBe('60');
    expect(await response.json()).toMatchObject({
      error: { code: 'rate_limited' }
    });
  });

  describe('GET /api/reviews/achievements', () => {
    const path = '/api/reviews/achievements';
    const empty = { totalReviewed: 0, titles: {}, badges: {} };

    const earned = {
      totalReviewed: 1,
      titles: { god_hand_master: 1 },
      badges: { comeback_king: 1, safe_hunter: 1 }
    };

    test('requires a session and disables caching', async () => {
      const response = await accountGet(path);
      expect(response.status).toBe(401);
      expect(response.headers.get('Cache-Control')).toBe('no-store');
      expect((await errorOf(response)).code).toBe('unauthorized');
    });

    test('an unlinked owner and a different account with no credits both see an empty ledger', async () => {
      await seedRecord();
      await push({ reviews: [await review()] });
      expect(await (await accountGet(path, OWNER)).json()).toEqual(earned);
      await env.DB.prepare(
        "UPDATE bpp_accounts SET game_account_id = NULL WHERE account_id = 'review-owner'"
      ).run();
      for (const session of [OWNER, STRANGER]) {
        const response = await accountGet(path, session);
        expect(response.status).toBe(200);
        expect(response.headers.get('Cache-Control')).toBe('no-store');
        expect(await response.json()).toEqual(empty);
      }
    });

    test('rate limits achievements before authentication', async () => {
      const response = await accountGet(path, undefined, {
        ...env,
        ACCOUNT_RATE_LIMITER: { limit: async () => ({ success: false }) }
      });
      expect(response.status).toBe(429);
      expect(response.headers.get('Retry-After')).toBe('60');
    });

    test('credits only the newest 1000 records with bundle ID breaking ties', async () => {
      await seedRecord();
      const now = Date.now();
      await seedBundleBacklog(env.DB, 1002, now);
      await env.DB.prepare(`UPDATE bundles SET uploader_account_id='game-owner', ended_at_ms=?1,
        stored_at_ms=CASE run_id WHEN 'backlog-0' THEN ?1+1 WHEN 'backlog-1001' THEN ?1-1 ELSE ?1 END
        WHERE uploader_account_id='backlog-uploader'`)
        .bind(now)
        .run();
      const item = await review();
      const reviews = Array.from([0, 1, 2, 1001], (n) => ({
        ...item,
        run_id: 'backlog-' + n,
        stored_at_ms: now - n
      }));
      expect((await push({ reviews })).status).toBe(200);
      expect(await (await accountGet(path, OWNER)).json()).toMatchObject({
        totalReviewed: 2
      });
      expect(
        (
          await env.REVIEWS_DB.prepare(
            'SELECT run_id FROM account_review_achievement_runs ORDER BY run_id'
          ).all()
        ).results
      ).toEqual([{ run_id: 'backlog-0' }, { run_id: 'backlog-2' }]);
    });

    test('counts matching metadata across chunks, skipping ineligible runs and unreadable badges', async () => {
      await seedRecord();
      const now = Date.now();
      await seedBundleBacklog(env.DB, 120, now);
      await env.DB.prepare(`UPDATE bundles SET
        uploader_account_id = CASE run_id WHEN 'backlog-0' THEN 'game-stranger' ELSE 'game-owner' END,
        stored_at_ms = CASE run_id WHEN 'backlog-1' THEN ?1 ELSE stored_at_ms END,
        ended_at_ms = CASE run_id WHEN 'backlog-2' THEN NULL ELSE ?2 END
        WHERE uploader_account_id = 'backlog-uploader'`)
        .bind(now - R2_RETENTION_MS - 1, now)
        .run();
      const item = await review();
      // The original Record has no review. All 120 backlog Runs do.
      const reviews = Array.from({ length: 120 }, (_, n) => ({
        ...item,
        run_id: `backlog-${n}`,
        stored_at_ms: now - n
      }));
      expect((await push({ reviews })).status).toBe(200);
      await env.REVIEWS_DB.prepare(`UPDATE run_choice_reviews SET payload_gz = X'00',
        title = CASE run_id WHEN 'backlog-3' THEN NULL WHEN 'backlog-4' THEN '' WHEN 'backlog-5' THEN 'collector' ELSE title END,
        badges_json = CASE run_id WHEN 'backlog-3' THEN 'broken' WHEN 'backlog-4' THEN '{}'
          WHEN 'backlog-5' THEN '[42,"collector","collector",""]' ELSE badges_json END`).run();
      const response = await accountGet(path, OWNER);
      expect(response.status).toBe(200);
      expect(await response.json()).toEqual({
        totalReviewed: 117,
        titles: { god_hand_master: 114, collector: 1 },
        badges: { comeback_king: 114, safe_hunter: 114, collector: 1 }
      });
      expect(await (await accountGet(path, STRANGER)).json()).toEqual(earned);
      expect(
        await env.REVIEWS_DB.prepare(`SELECT first_earned_at_ms, last_earned_at_ms
        FROM account_review_achievements WHERE account_id = ? AND kind = 'title' AND achievement_id = ?`)
          .bind('review-owner', 'god_hand_master')
          .first()
      ).toEqual({
        first_earned_at_ms: now - 119,
        last_earned_at_ms: now - 6
      });
    });

    test('concurrent reads, repeat reads and a revised review credit each Run only once', async () => {
      await seedRecord();
      expect(await (await accountGet(path, OWNER)).json()).toEqual(empty);
      expect((await push({ reviews: [await review()] })).status).toBe(200);
      const responses = await Promise.all([
        accountGet(path, OWNER),
        accountGet(path, OWNER)
      ]);
      for (const response of responses)
        expect(await response.json()).toEqual(earned);
      expect(
        (
          await push({
            reviews: [
              await review({ rev: '2', title: 'collector', badges_json: '[]' })
            ]
          })
        ).status
      ).toBe(200);
      expect(await (await accountGet(path, OWNER)).json()).toEqual(earned);
    });

    test('a single owner review read preserves achievements through the Record window and scheduled pruning', async () => {
      const now = Date.now();
      const clock = vi.spyOn(Date, 'now').mockReturnValue(now);
      await seedRecord();
      await env.DB.prepare('UPDATE bpp_web_sessions SET expires_at_ms = ?')
        .bind(now + D1_RETENTION_MS + 60_000)
        .run();
      expect(
        (await push({ reviews: [await review({ stored_at_ms: now })] })).status
      ).toBe(200);
      expect((await get(RUN_ID, OWNER)).status).toBe(200);
      clock.mockReturnValue(now + R2_RETENTION_MS + 1);
      expect((await get(RUN_ID, OWNER)).status).toBe(404);
      expect(await (await accountGet(path, OWNER)).json()).toEqual(earned);
      clock.mockReturnValue(now + D1_RETENTION_MS + 1);
      await worker.scheduled(
        createScheduledController({ scheduledTime: Date.now() }),
        env
      );
      expect(
        await env.DB.prepare('SELECT run_id FROM bundles WHERE run_id = ?')
          .bind(RUN_ID)
          .first()
      ).toBeNull();
      expect(await storedReviews()).toHaveLength(0);
      expect(await (await accountGet(path, OWNER)).json()).toEqual(earned);
      expect(await (await accountGet(path, STRANGER)).json()).toEqual(empty);
    });

    test('a failed ledger transaction rolls back and leaves the owner review readable', async () => {
      await seedRecord();
      expect((await push({ reviews: [await review()] })).status).toBe(200);
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      await env.REVIEWS_DB.prepare(`CREATE TRIGGER fail_marker BEFORE INSERT ON account_review_achievement_runs
        BEGIN SELECT RAISE(ABORT, 'marker unavailable'); END`).run();
      try {
        expect(await (await get(RUN_ID, OWNER)).json()).toMatchObject({
          runId: RUN_ID
        });
        expect((await accountGet(path, OWNER)).status).toBe(503);
        expect(
          await env.REVIEWS_DB.prepare(
            'SELECT count FROM account_review_achievements'
          ).first()
        ).toBeNull();
      } finally {
        await env.REVIEWS_DB.prepare('DROP TRIGGER fail_marker').run();
      }
      expect(await (await accountGet(path, OWNER)).json()).toEqual(earned);
    });

    test('review storage failure returns a retryable 503', async () => {
      await seedRecord();
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const response = await accountGet(path, OWNER, {
        ...env,
        REVIEWS_DB: env.DB
      });
      expect(response.status).toBe(503);
      expect(await errorOf(response)).toMatchObject({
        code: 'storage_unavailable',
        retryable: true
      });
    });
  });

  test('owner and shared reviews preserve optional hourly 10-win chances and changes', async () => {
    await seedRecord();
    const choice = PAYLOAD.c[0];
    const c = [
      choice,
      { ...choice, wr: 0, dw: -100 },
      { ...choice, wr: 100, dw: 100 },
      { ...choice, dw: 0 },
      { ...choice, wr: 58 }
    ];
    expect(
      (await push({ reviews: [await review({}, { ...PAYLOAD, c })] })).status
    ).toBe(200);
    expect(await (await get(RUN_ID, OWNER)).json()).toMatchObject({ c });
    const { shareId } = await (await mint(OWNER)).json<{ shareId: string }>();
    expect(await (await shared(shareId)).json()).toMatchObject({ c });
  });

  test.each([
    ['wr', -1],
    ['wr', 101],
    ['wr', 1.5],
    ['dw', -101],
    ['dw', 101],
    ['dw', -1.5],
    ['o', [['template-0', 'top', null]]],
    ['o', [['template-0', 'top', null, 3]]]
  ])('public reviews reject %s = %j', (field, value) => {
    expect(
      PublicReviewPayload.safeParse({
        ...PAYLOAD,
        c: [{ ...PAYLOAD.c[0], [field]: value }]
      }).success
    ).toBe(false);
  });

  test.each(['t1', 't2'])('public reviews require %s', (field) => {
    const { [field as 't1' | 't2']: _, ...payload } = PAYLOAD;
    expect(PublicReviewPayload.safeParse(payload).success).toBe(false);
  });

  test.each(['payload', 'review'])(
    'limits private %s reads by account',
    async (suffix) => {
      await seedRecord();
      const limit = vi.fn(async () => ({ success: false }));
      const response = await accountGet(
        `/api/runs/${RUN_ID}/${suffix}`,
        OWNER,
        { ...env, WEB_READ_RATE_LIMITER: { limit } }
      );
      expect(response.status).toBe(429);
      expect(limit).toHaveBeenCalledWith({ key: 'review-owner' });
    }
  );

  function ownerPost(path: string, body: Record<string, string>) {
    return handleWebApiRequest(
      new Request(SITE_ORIGIN + path, {
        method: 'POST',
        headers: {
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${OWNER}`,
          'Content-Type': 'application/json'
        },
        body: JSON.stringify(body)
      }),
      ownerBindings()
    );
  }

  test('unlink and verified re-link rotate a share for the next owner', async () => {
    await seedRecord();
    await push({ reviews: [await review()] });
    const first = await (await mint(OWNER)).json<{ shareId: string }>();
    expect((await ownerPost('/api/unlink', {})).status).toBe(200);
    await env.DB.prepare(
      "UPDATE bpp_accounts SET game_account_id='game-owner',linked_at_ms=42 WHERE account_id='review-stranger'"
    ).run();
    const second = await (await mint(STRANGER)).json<{ shareId: string }>();
    expect(second.shareId).not.toEqual(first.shareId);
    expect((await shared(first.shareId)).status).toBe(404);
    expect((await shared(second.shareId)).status).toBe(200);
    expect(await (await mint(STRANGER)).json()).toEqual(second);
  });

  test('account deletion revokes the public URL and removes both achievement tables’ owner rows', async () => {
    await seedRecord();
    const password = 'deletion password';
    await env.DB.prepare(
      "UPDATE bpp_accounts SET password_hash=?1 WHERE account_id='review-owner'"
    )
      .bind(await hashPassword(password))
      .run();
    await push({ reviews: [await review()] });
    expect((await get(RUN_ID, OWNER)).status).toBe(200);
    const { shareId } = await (await mint(OWNER)).json<{ shareId: string }>();
    expect((await shared(shareId)).status).toBe(200);
    const counts = () =>
      Promise.all(
        ['account_review_achievements', 'account_review_achievement_runs'].map(
          (table) =>
            env.REVIEWS_DB.prepare(
              `SELECT COUNT(*) AS n FROM ${table} WHERE account_id='review-owner'`
            ).first('n')
        )
      );
    expect(await counts()).toEqual([3, 1]);
    expect((await ownerPost('/api/account/delete', { password })).status).toBe(
      200
    );
    expect(await counts()).toEqual([0, 0]);
    expect((await shared(shareId)).status).toBe(404);
  });

  test('sharing requires a same-origin request, a signed-in owner and an existing review', async () => {
    await seedRecord();
    expect((await mint()).status).toBe(401);
    expect((await mint(OWNER, 'https://another.example')).status).toBe(403);
    expect((await mint(OWNER)).status).toBe(404);
    await push({ reviews: [await review()] });
    expect((await mint(STRANGER)).status).toBe(404);
    expect((await shared(RUN_ID)).status).toBe(404);
    expect(
      await env.REVIEWS_DB.prepare('SELECT share_id FROM review_shares').first()
    ).toBeNull();
  });

  test('concurrent mints reuse one ID and a public reader receives only gameplay data', async () => {
    const now = Date.now();
    vi.spyOn(Date, 'now').mockReturnValue(now);
    await seedRecord();
    await env.DB.prepare(`INSERT INTO ghost_battle_summaries
      (uploader_account_id, battle_id, bundle_id, opponent_account_id, recorded_at_ms,
       is_final_battle, day, hour, result, winner_combatant_id, player_display_name, object_key)
      SELECT uploader_account_id, 'final', bundle_id, 'opponent', 1, 1, 12, 5, 'win', 'p1', 'owner', object_key
      FROM bundles WHERE run_id = ?1`)
      .bind(RUN_ID)
      .run();
    await push({
      reviews: [
        await review(
          {},
          {
            ...PAYLOAD,
            runId: RUN_ID,
            run_id: RUN_ID,
            owner_account_id: 'review-owner',
            email: 'owner@example.com',
            c: [{ ...PAYLOAD.c[0], playerAccountId: 'game-owner' }]
          }
        )
      ]
    });
    const [first, second] = await Promise.all([mint(OWNER), mint(OWNER)]);
    expect(first.status).toBe(200);
    expect(first.headers.get('Cache-Control')).toBe('no-store');
    const share = await first.json<{ shareId: string; expiresAtMs: number }>();
    expect(share).toEqual({
      shareId: expect.stringMatching(/^[0-9A-Za-z]{10}$/),
      expiresAtMs: now + REVIEW_SHARE_TTL_MS
    });
    expect(await second.json()).toEqual(share);
    expect(await (await mint(OWNER)).json()).toEqual(share);
    await env.DB.prepare('DELETE FROM bundles').run();
    const response = await shared(share.shareId);
    expect(response.status).toBe(200);
    expect(response.headers.get('Cache-Control')).toBe('public, max-age=300');
    expect(await response.json()).toEqual({
      ...PAYLOAD,
      ...share,
      hero: 'Mak',
      wins: 10,
      losses: 2,
      prestige: 20,
      days: 12,
      storedAtMs: STORED_AT_MS
    });
    expect((await get(RUN_ID, OWNER)).status).toBe(404);
  });

  test('shares ranked monster offers and PvE outcomes', async () => {
    await seedRecord();
    const choice = {
      ...PAYLOAD.c[0],
      k: 'm',
      rk: 1,
      pw: 0,
      o: [
        ['monster-1', 'top', 80, 1],
        ['monster-2', 'alt', 70, 2],
        ['monster-3', 'bold', null, null]
      ]
    };
    const c = [...PAYLOAD.c, choice];
    await push({ reviews: [await review({}, { ...PAYLOAD, c })] });
    const { shareId } = await (await mint(OWNER)).json<{ shareId: string }>();
    expect(await (await shared(shareId)).json()).toMatchObject({ c });
  });

  test('a random ID collision retries without changing the colliding share', async () => {
    await seedRecord();
    await push({
      reviews: [await review(), await review({ run_id: 'another-run' })]
    });
    await env.REVIEWS_DB.prepare(`INSERT INTO review_shares
      (share_id, run_id, owner_account_id, hero, created_at_ms, expires_at_ms)
      VALUES ('0000000000', 'another-run', 'another-owner', 'Jules', 1, ?1)`)
      .bind(Date.now() + REVIEW_SHARE_TTL_MS)
      .run();
    vi.spyOn(crypto, 'getRandomValues').mockImplementationOnce((bytes) => {
      (bytes as Uint8Array).fill(0);
      return bytes;
    });
    const response = await mint(OWNER);
    expect(response.status).toBe(200);
    expect((await response.json<{ shareId: string }>()).shareId).not.toBe(
      '0000000000'
    );
    expect(
      await env.REVIEWS_DB.prepare(
        "SELECT run_id FROM review_shares WHERE share_id = '0000000000'"
      ).first('run_id')
    ).toBe('another-run');
  });

  test('expiry rotates the ID and caps cached responses at the deadline', async () => {
    const now = Date.now();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(now);
    await seedRecord();
    await push({ reviews: [await review()] });
    const { shareId } = await (await mint(OWNER)).json<{ shareId: string }>();
    await env.REVIEWS_DB.prepare('UPDATE review_shares SET expires_at_ms = ?1')
      .bind(now + 4000)
      .run();
    const nearExpiry = await shared(shareId);
    expect(nearExpiry.headers.get('Cache-Control')).toBe('public, max-age=4');
    expect(await nearExpiry.json()).toMatchObject({ days: null });
    clock.mockReturnValue(now + 4000);
    expect((await shared(shareId)).status).toBe(404);
    const fresh = await (
      await mint(OWNER)
    ).json<{ shareId: string; expiresAtMs: number }>();
    expect(fresh.shareId).not.toBe(shareId);
    expect(fresh.expiresAtMs).toBe(now + 4000 + REVIEW_SHARE_TTL_MS);
    expect((await shared(shareId)).status).toBe(404);
    expect((await shared(fresh.shareId)).status).toBe(200);
  });

  test.each(['Unknown123', 'short', 'bad-id123', 'x'.repeat(17)])(
    'missing or malformed Share ID %s returns 404',
    async (id) => {
      const response = await shared(id);
      expect(response.status).toBe(404);
      expect(response.headers.get('Cache-Control')).toBe('no-store');
    }
  );

  test('retention preserves the shared review until the deadline and prunes both at expiry', async () => {
    const now = Date.now();
    vi.spyOn(Date, 'now').mockReturnValue(now);
    await seedRecord();
    await push({ reviews: [await review({ stored_at_ms: now })] });
    const share = await (
      await mint(OWNER)
    ).json<{ shareId: string; expiresAtMs: number }>();
    await worker.scheduled(
      createScheduledController({ scheduledTime: share.expiresAtMs - 1 }),
      env
    );
    expect(await storedReviews()).toHaveLength(1);
    expect((await shared(share.shareId)).status).toBe(200);
    await worker.scheduled(
      createScheduledController({ scheduledTime: share.expiresAtMs }),
      env
    );
    expect(await storedReviews()).toHaveLength(0);
    expect(
      await env.REVIEWS_DB.prepare('SELECT share_id FROM review_shares').first()
    ).toBeNull();
  });

  test('retention removes an expired ID even if its review is still fresh', async () => {
    const now = Date.now();
    await seedRecord();
    await push({ reviews: [await review({ stored_at_ms: now })] });
    expect((await mint(OWNER)).status).toBe(200);
    await env.REVIEWS_DB.prepare('UPDATE review_shares SET expires_at_ms = ?1')
      .bind(now)
      .run();
    await worker.scheduled(
      createScheduledController({ scheduledTime: now }),
      env
    );
    expect(await storedReviews()).toHaveLength(1);
    expect(
      await env.REVIEWS_DB.prepare('SELECT share_id FROM review_shares').first()
    ).toBeNull();
  });

  test('a record without a review returns 404 in the error envelope', async () => {
    await seedRecord();
    const response = await get(RUN_ID, OWNER);
    expect(response.status).toBe(404);
    expect(await errorOf(response)).toMatchObject({
      code: 'not_found',
      retryable: false
    });
  });

  test('the owner reads the decompressed review', async () => {
    await seedRecord();
    expect((await push({ reviews: [await review()] })).status).toBe(200);
    const response = await get(RUN_ID, OWNER);
    expect(response.status).toBe(200);
    expect(response.headers.get('Content-Type')).toBe(
      'application/json; charset=utf-8'
    );
    expect(response.headers.get('Cache-Control')).toBe('no-store');
    expect(await response.json()).toEqual({
      ...PAYLOAD,
      runId: RUN_ID,
      hero: 'Jules',
      storedAtMs: STORED_AT_MS
    });
  });

  test('the owner read serves only the allowlisted gameplay fields', async () => {
    await seedRecord();
    await push({
      reviews: [
        await review(
          {},
          {
            ...PAYLOAD,
            owner_account_id: 'review-owner',
            c: [{ ...PAYLOAD.c[0], playerAccountId: 'game-owner' }]
          }
        )
      ]
    });
    expect(await (await get(RUN_ID, OWNER)).json()).toEqual({
      ...PAYLOAD,
      runId: RUN_ID,
      hero: 'Jules',
      storedAtMs: STORED_AT_MS
    });
  });

  test('an owner read of a payload outside the allowlist is a server error', async () => {
    await seedRecord();
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { t1: _, ...withoutT1 } = PAYLOAD;
    await push({ reviews: [await review({}, withoutT1)] });
    const response = await get(RUN_ID, OWNER);
    expect(response.status).toBe(500);
    expect((await errorOf(response)).code).toBe('internal_error');
  });

  test('only the signed-in owner of the record reads its review', async () => {
    await seedRecord();
    await push({
      reviews: [await review(), await review({ run_id: 'run-unowned' })]
    });
    expect((await get(RUN_ID)).status).toBe(401);
    expect((await get(RUN_ID, STRANGER)).status).toBe(404);
    expect((await get('run-unowned', OWNER)).status).toBe(404);
    const wrongMethod = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/runs/${RUN_ID}/review`, {
        method: 'POST',
        headers: { Origin: SITE_ORIGIN }
      }),
      env
    );
    expect(wrongMethod.status).toBe(405);
  });

  test.each([
    ['expired', 'stored_at_ms', Date.now() - R2_RETENTION_MS - 1],
    ['unfinished', 'ended_at_ms', null]
  ] as const)(
    'an %s Bundle conceals its stored review',
    async (_, column, value) => {
      await seedRecord();
      await push({ reviews: [await review()] });
      await env.DB.prepare(
        `UPDATE bundles SET ${column} = ?1 WHERE run_id = ?2`
      )
        .bind(value, RUN_ID)
        .run();
      expect((await get(RUN_ID, OWNER)).status).toBe(404);
      expect((await mint(OWNER)).status).toBe(404);
    }
  );

  test('rejects a compressed review that expands past the JSON limit', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    await seedRecord();
    expect(
      (
        await push({
          reviews: [
            await review({}, { value: 'x'.repeat(REVIEW_JSON_MAX_BYTES) })
          ]
        })
      ).status
    ).toBe(200);
    const response = await get(RUN_ID, OWNER);
    expect(response.status).toBe(500);
    expect((await errorOf(response)).code).toBe('internal_error');
  });

  test('an unreadable stored review is a server error, never a partial body', async () => {
    await seedRecord();
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    await push({
      reviews: [
        await review({
          payload_gz_b64: base64(new Uint8Array([0x1f, 0x8b, 0, 0]))
        })
      ]
    });
    const response = await get(RUN_ID, OWNER);
    expect(response.status).toBe(500);
    expect((await errorOf(response)).code).toBe('internal_error');
  });
});

test('scheduled retention prunes reviews past 15 days and keeps fresh ones', async () => {
  const NOW = 1_785_628_800_000;
  const CUTOFF = NOW - D1_RETENTION_MS;
  await push({
    reviews: [
      await review({ run_id: 'run-expired', stored_at_ms: CUTOFF - 1 }),
      await review({ run_id: 'run-boundary', stored_at_ms: CUTOFF }),
      await review({ run_id: 'run-fresh', stored_at_ms: NOW })
    ]
  });
  const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
  await worker.scheduled(
    createScheduledController({ scheduledTime: NOW }),
    env
  );
  expect((await storedReviews()).map(({ run_id }) => run_id)).toEqual([
    'run-boundary',
    'run-fresh'
  ]);
  expect(log).toHaveBeenCalledWith(
    expect.stringContaining('"deleted_reviews":1')
  );
});

test('a review prune failure is logged after primary cleanup commits', async () => {
  const now = Date.now();
  await seedBundleBacklog(env.DB, 1, now - D1_RETENTION_MS - 1);
  const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  const unavailable = {
    prepare() {
      throw new Error('reviews unavailable');
    }
  } as unknown as D1Database;
  await expect(
    worker.scheduled(createScheduledController({ scheduledTime: now }), {
      ...env,
      REVIEWS_DB: unavailable
    })
  ).rejects.toThrow('reviews unavailable');
  expect(log).toHaveBeenCalledWith(
    JSON.stringify({
      event: 'd1.review_retention.failed',
      scheduled_at_ms: now,
      cutoff_ms: now - D1_RETENTION_MS,
      deleted_reviews: 0
    })
  );
  expect(await env.DB.prepare('SELECT run_id FROM bundles').first()).toBeNull();
});

describe('GET /internal/reviews/pending', () => {
  const NOW = 1_785_628_800_000;
  const LINKED = 'game-linked';
  const OTHER_LINKED = 'game-linked-2';

  interface PendingBody {
    reviews: {
      bundle_id: string;
      run_id: string;
      stored_at_ms: number;
      hero: string | null;
      download_url: string;
      download_url_expires_at_ms: number;
    }[];
    next_cursor: { after_stored_at_ms: number; after_run_id: string } | null;
    has_more: boolean;
  }

  beforeEach(async () => {
    vi.spyOn(Date, 'now').mockReturnValue(NOW);
    await env.DB.prepare(
      `INSERT INTO bpp_accounts (
         account_id, email, password_hash, game_account_id, linked_at_ms,
         created_at_ms, updated_at_ms
       ) VALUES ('acct-1', 'one@example.com', 'x', ?1, 1, 1, 1),
                ('acct-2', 'two@example.com', 'x', ?2, 1, 1, 1),
                ('acct-3', 'three@example.com', 'x', NULL, NULL, 1, 1)`
    )
      .bind(LINKED, OTHER_LINKED)
      .run();
  });

  const bundleId = (n: number) => `01J8${String(n).padStart(22, '0')}`;
  const runId = (n: number) => `run-${String(n).padStart(4, '0')}`;
  const objectKey = (n: number) => `bundles/2026-08-01/${bundleId(n)}.bundle`;

  async function seed(
    rows: {
      n: number;
      storedAtMs: number;
      uploader?: string;
      ended?: boolean;
      hero?: string | null;
    }[]
  ): Promise<void> {
    await env.DB.batch(
      rows.map(({ n, storedAtMs, uploader = LINKED, ended = true, hero }) =>
        env.DB.prepare(
          `INSERT INTO bundles (
             bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
             object_bytes, client_created_at_ms, stored_at_ms, available_at_ms,
             has_screenshot, ended_at_ms, hero
           ) VALUES (?1, ?2, ?3, ?4, ?5, 100, ?6, ?6, ?6, 0, ?7, ?8)`
        ).bind(
          bundleId(n),
          runId(n),
          uploader,
          objectKey(n),
          'a'.repeat(64),
          storedAtMs,
          ended ? storedAtMs : null,
          hero === undefined ? 'Vanessa' : hero
        )
      )
    );
  }

  async function markReviewed(rev: string, ...ns: number[]): Promise<void> {
    await env.REVIEWS_DB.batch(
      ns.map((n) =>
        env.REVIEWS_DB.prepare(
          `INSERT INTO run_choice_reviews (
             run_id, hero, rev, badges_json, stored_at_ms, payload_gz, updated_at_ms
           ) VALUES (?1, 'Vanessa', ?2, '[]', ?3, x'00', ?3)`
        ).bind(runId(n), rev, NOW)
      )
    );
  }

  function pending(
    query: string,
    token: string | null = env.REVIEW_INGEST_TOKEN ?? null,
    bindings: Env = env
  ): Promise<Response> {
    return worker.fetch(
      new Request(`${MOD_ORIGIN}/internal/reviews/pending?${query}`, {
        headers: token === null ? {} : { Authorization: `Bearer ${token}` }
      }),
      bindings
    );
  }

  async function page(query: string): Promise<PendingBody> {
    const response = await pending(query);
    expect(response.status).toBe(200);
    return response.json<PendingBody>();
  }

  const cursorQuery = (cursor: PendingBody['next_cursor']) =>
    cursor === null
      ? ''
      : `&after_stored_at_ms=${cursor.after_stored_at_ms}&after_run_id=${cursor.after_run_id}`;

  test.each([
    ['no token', null, 401, 'unauthorized'],
    ['the Bundle sync token', env.BUNDLE_SYNC_TOKEN, 403, 'insufficient_scope']
  ])('%s is refused', async (_, token, status, code) => {
    await seed([{ n: 1, storedAtMs: NOW - 1_000 }]);
    const response = await pending('rev=1', token);
    expect(response.status).toBe(status);
    expect((await errorOf(response)).code).toBe(code);
  });

  test('returns only finished, retained Bundles of linked accounts and signs their objects', async () => {
    const floor = NOW - R2_RETENTION_MS;
    await seed([
      { n: 1, storedAtMs: NOW - 1_000 },
      { n: 2, storedAtMs: NOW - 2_000, uploader: OTHER_LINKED, hero: null },
      { n: 3, storedAtMs: floor },
      { n: 4, storedAtMs: NOW - 3_000, uploader: 'game-unregistered' },
      { n: 5, storedAtMs: NOW - 4_000, ended: false },
      { n: 6, storedAtMs: floor - 1 }
    ]);
    const response = await pending('rev=1');
    expect(response.status).toBe(200);
    expect(response.headers.get('Cache-Control')).toBe('no-store');
    const body = await response.json<PendingBody>();
    expect(body.has_more).toBe(false);
    expect(body.next_cursor).toBeNull();
    expect(
      body.reviews.map(({ download_url, ...rest }) => ({
        ...rest,
        path: new URL(download_url).pathname
      }))
    ).toEqual([
      {
        bundle_id: bundleId(1),
        run_id: runId(1),
        stored_at_ms: NOW - 1_000,
        hero: 'Vanessa',
        download_url_expires_at_ms: NOW + 604_800_000,
        path: `/${objectKey(1)}`
      },
      {
        bundle_id: bundleId(2),
        run_id: runId(2),
        stored_at_ms: NOW - 2_000,
        hero: null,
        download_url_expires_at_ms: NOW + 604_800_000,
        path: `/${objectKey(2)}`
      },
      {
        bundle_id: bundleId(3),
        run_id: runId(3),
        stored_at_ms: floor,
        hero: 'Vanessa',
        download_url_expires_at_ms: NOW + 604_800_000,
        path: `/${objectKey(3)}`
      }
    ]);
    const signed = new URL(body.reviews[0].download_url);
    expect(signed.hostname).toBe(
      'bazaarplusplus-bundle-v6.test-account-id.r2.cloudflarestorage.com'
    );
    expect(signed.searchParams.get('X-Amz-Expires')).toBe('604800');
  });

  test('skips Runs reviewed at the requested rev and returns them for a newer rev', async () => {
    await seed([
      { n: 1, storedAtMs: NOW - 1_000 },
      { n: 2, storedAtMs: NOW - 2_000 },
      { n: 3, storedAtMs: NOW - 3_000 }
    ]);
    await markReviewed('1', 2);
    expect((await page('rev=1')).reviews.map((r) => r.run_id)).toEqual([
      runId(1),
      runId(3)
    ]);
    expect((await page('rev=2')).reviews.map((r) => r.run_id)).toEqual([
      runId(1),
      runId(2),
      runId(3)
    ]);
  });

  test('pages newest first with a run_id tie-break and no repeat or gap', async () => {
    await seed([
      { n: 1, storedAtMs: NOW - 5_000 },
      { n: 2, storedAtMs: NOW - 2_000 },
      { n: 3, storedAtMs: NOW - 2_000 },
      { n: 4, storedAtMs: NOW - 1_000 },
      { n: 5, storedAtMs: NOW - 4_000 },
      { n: 6, storedAtMs: NOW - 3_000 }
    ]);
    await markReviewed('1', 6);
    const first = await page('rev=1&limit=2');
    expect(first.reviews.map((r) => r.run_id)).toEqual([runId(4), runId(3)]);
    expect(first.has_more).toBe(true);
    expect(first.next_cursor).toEqual({
      after_stored_at_ms: NOW - 2_000,
      after_run_id: runId(3)
    });
    const second = await page(`rev=1&limit=2${cursorQuery(first.next_cursor)}`);
    expect(second.reviews.map((r) => r.run_id)).toEqual([runId(2), runId(5)]);
    expect(second.has_more).toBe(true);
    const third = await page(`rev=1&limit=2${cursorQuery(second.next_cursor)}`);
    expect(third.reviews.map((r) => r.run_id)).toEqual([runId(1)]);
    expect(third.has_more).toBe(false);
    expect(third.next_cursor).toBeNull();

    const exact = await page('rev=1&limit=5');
    expect(exact.reviews).toHaveLength(5);
    expect(exact.has_more).toBe(false);
    expect(exact.next_cursor).toBeNull();
  });

  test('reports has_more false on an exact limit page followed only by older unlinked Bundles', async () => {
    const base = NOW - 3_600_000;
    await env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 299)
       INSERT INTO bundles (
         bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
         object_bytes, client_created_at_ms, stored_at_ms, available_at_ms,
         has_screenshot, ended_at_ms
       )
       SELECT '01J7' || printf('%022d', n), 'run-bound-' || printf('%04d', n),
         CASE WHEN n >= 250 THEN ?1 ELSE 'game-unlinked' END,
         'bundles/2026-08-01/01J7' || printf('%022d', n) || '.bundle',
         printf('%064d', 0), 100, ?2 + n, ?2 + n, ?2 + n, 0, ?2 + n
       FROM seq`
    )
      .bind(LINKED, base)
      .run();

    const exact = await page('rev=1&limit=50');
    expect(exact.reviews).toHaveLength(50);
    expect(exact.has_more).toBe(false);
    expect(exact.next_cursor).toBeNull();
  });

  test('since_ms bounds the scan and is raised to the retention floor', async () => {
    const floor = NOW - R2_RETENTION_MS;
    await seed([
      { n: 1, storedAtMs: NOW - 1_000 },
      { n: 2, storedAtMs: NOW - 10_000 },
      { n: 3, storedAtMs: floor - 1 }
    ]);
    expect(
      (await page(`rev=1&since_ms=${NOW - 5_000}`)).reviews.map((r) => r.run_id)
    ).toEqual([runId(1)]);
    expect(
      (await page('rev=1&since_ms=0')).reviews.map((r) => r.run_id)
    ).toEqual([runId(1), runId(2)]);
  });

  test('stops after 2,000 candidates with a cursor that resumes the scan', async () => {
    const base = NOW - 3_600_000;
    await env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 2049)
       INSERT INTO bundles (
         bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
         object_bytes, client_created_at_ms, stored_at_ms, available_at_ms,
         has_screenshot, ended_at_ms
       )
       SELECT '01J8' || printf('%022d', n), 'run-' || printf('%04d', n), ?1,
         'bundles/2026-08-01/01J8' || printf('%022d', n) || '.bundle',
         printf('%064d', 0), 100, ?2 + n, ?2 + n, ?2 + n, 0, ?2 + n
       FROM seq`
    )
      .bind(LINKED, base)
      .run();
    await env.REVIEWS_DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(3) UNION ALL SELECT n + 1 FROM seq WHERE n < 2049)
       INSERT INTO run_choice_reviews (
         run_id, hero, rev, badges_json, stored_at_ms, payload_gz, updated_at_ms
       )
       SELECT 'run-' || printf('%04d', n), 'Vanessa', '1', '[]', ?1, x'00', ?1
       FROM seq`
    )
      .bind(NOW)
      .run();

    const first = await page('rev=1');
    expect(first.reviews).toEqual([]);
    expect(first.has_more).toBe(true);
    expect(first.next_cursor).toEqual({
      after_stored_at_ms: base + 50,
      after_run_id: runId(50)
    });
    const second = await page(`rev=1${cursorQuery(first.next_cursor)}`);
    expect(second.reviews.map((r) => r.run_id)).toEqual([
      runId(2),
      runId(1),
      runId(0)
    ]);
    expect(second.has_more).toBe(false);
    expect(second.next_cursor).toBeNull();
  });

  test.each([
    ['a missing rev', ''],
    ['an empty rev', 'rev='],
    ['a zero limit', 'rev=1&limit=0'],
    ['a limit above 100', 'rev=1&limit=101'],
    ['a non-integer since_ms', 'rev=1&since_ms=-1'],
    ['an unknown parameter', 'rev=1&cursor=x'],
    ['a repeated parameter', 'rev=1&rev=2'],
    ['a cursor time without a Run ID', `rev=1&after_stored_at_ms=${NOW}`],
    ['a cursor Run ID without a time', 'rev=1&after_run_id=run-0001']
  ])('rejects %s', async (_, query) => {
    const response = await pending(query);
    expect(response.status).toBe(400);
    expect((await errorOf(response)).code).toBe('invalid_query');
  });

  test.each([
    [
      'the Bundle index',
      {
        DB: {
          prepare() {
            throw new Error('unavailable');
          }
        }
      }
    ],
    [
      'the review database',
      {
        REVIEWS_DB: {
          prepare: () => ({ bind: () => ({}) }),
          batch: async () => {
            throw new Error('unavailable');
          }
        }
      }
    ]
  ])('a failure of %s is retryable', async (_, override) => {
    await seed([{ n: 1, storedAtMs: NOW - 1_000 }]);
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const response = await pending('rev=1', env.REVIEW_INGEST_TOKEN ?? null, {
      ...env,
      ...(override as unknown as Partial<Env>)
    });
    expect(response.status).toBe(503);
    const error = await errorOf(response);
    expect(error.code).toBe('storage_unavailable');
  });
});
