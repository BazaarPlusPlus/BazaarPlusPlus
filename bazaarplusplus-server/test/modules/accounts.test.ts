import { env } from 'cloudflare:test';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

import * as accountCrypto from '../../src/modules/account-crypto';
import type { Env } from '../../src/env';
import { AccountBindRequest } from '../../src/http/schemas';
import worker, { WebApi } from '../../src/index';
import { pruneExpiredBundles } from '../../src/modules/d1-retention';
import {
  OFFICIAL_ACCOUNT_SUMMARY_URL,
  OFFICIAL_SDK_ACCOUNT_URL
} from '../../src/modules/game-account-verifier';
import { handleWebApiRequest } from '../../src/modules/web-account-api';
import { makeBundleFixture, uploadRequest } from '../fixtures/bundle';

const MOD_ORIGIN = 'https://mod-api-v6.bazaarplusplus.com';
const SITE_ORIGIN = 'https://bazaarplusplus.com';
const PREVIEW_ORIGIN = 'https://bazaarplusplus-site-preview.cauyxy.workers.dev';
const PASSWORD = 'correct horse battery';
const BIND_CODE = /^[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{8}$/;
// Any token passes under the test secret in vitest.config.ts.
const TURNSTILE_TOKEN = 'turnstile-test-token';
// The test siteverify reports the action after the colon (vitest.config.ts).
const tokenFor = (action: 'login' | 'register' | 'reset') =>
  `${TURNSTILE_TOKEN}:${action}`;

interface CapturedEmail {
  to: string;
  subject: string;
  text: string;
  html: string;
}

interface Harness {
  bindings: Env;
  sent: CapturedEmail[];
}

function makeHarness(overrides: Partial<Env> = {}): Harness {
  const sent: CapturedEmail[] = [];
  const bindings: Env = {
    ...env,
    ACCOUNT_RATE_LIMITER: { limit: async () => ({ success: true }) },
    WEB_READ_RATE_LIMITER: { limit: async () => ({ success: true }) },
    LOGIN_EMAIL_RATE_LIMITER: { limit: async () => ({ success: true }) },
    EMAIL: {
      send: async (message: unknown) => {
        const builder = message as CapturedEmail;
        sent.push({
          to: builder.to,
          subject: builder.subject,
          text: builder.text ?? '',
          html: builder.html ?? ''
        });
        return { messageId: `msg-${sent.length}` };
      }
    },
    ...overrides
  };
  return { bindings, sent };
}

function lastCode(sent: CapturedEmail[]): string {
  const match = /验证码：([0-9]{6})/.exec(sent.at(-1)?.text ?? '');
  if (match === null) throw new Error('No verification code was sent');
  return match[1];
}

function webGet(
  harness: Harness,
  path: string,
  cookie?: string
): Promise<Response> {
  return handleWebApiRequest(
    new Request(`${SITE_ORIGIN}${path}`, {
      headers: cookie === undefined ? {} : { Cookie: cookie }
    }),
    harness.bindings
  );
}

// The routes that need a Turnstile token, with the widget action each expects;
// webPost adds a token unless the body already names `turnstile_token` (even
// as undefined, which drops it).
const TURNSTILE_PATHS = new Map<string, 'login' | 'register' | 'reset'>([
  ['/api/register/start', 'register'],
  ['/api/login', 'login'],
  ['/api/password/reset/start', 'reset']
]);

function webPost(
  harness: Harness,
  path: string,
  body: Record<string, unknown> = {},
  cookie?: string,
  origin = SITE_ORIGIN
): Promise<Response> {
  const headers: Record<string, string> = {
    'Content-Type': 'application/json',
    Origin: origin
  };
  if (cookie !== undefined) headers.Cookie = cookie;
  const withToken =
    TURNSTILE_PATHS.has(path) && !('turnstile_token' in body)
      ? { ...body, turnstile_token: tokenFor(TURNSTILE_PATHS.get(path)!) }
      : body;
  return handleWebApiRequest(
    new Request(`${origin}${path}`, {
      method: 'POST',
      headers,
      body: JSON.stringify(withToken)
    }),
    harness.bindings
  );
}

function modPost(harness: Harness, path: string, body: unknown) {
  return worker.fetch(
    new Request(`${MOD_ORIGIN}${path}`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body)
    }),
    harness.bindings
  );
}

function cookieOf(response: Response): string {
  const header = response.headers.get('Set-Cookie') ?? '';
  expect(header).toContain('__Host-bpp_session=');
  return header.split(';')[0];
}

async function errorCode(response: Response): Promise<string> {
  return (await response.json<{ error: { code: string } }>()).error.code;
}

function officialSdkAccountRaw(
  rawIdToken: string,
  username: string,
  prefixFields = ''
): Response {
  return new Response(
    `{${prefixFields}"id":${rawIdToken},"state":"Active","identities":[{"provider":"steam","subject":"secret-steam-id"}],"player":{"gems":100,"profile":{"username":${JSON.stringify(username)},"activeTitleId":1}},"createdAt":"2026-01-01T00:00:00Z"}`,
    { status: 200, headers: { 'Content-Type': 'application/json' } }
  );
}

function sdkBindBody(bindCode: string, gameAccountId: string) {
  return {
    bind_code: bindCode,
    game_token: 'sdk.access.token.secret',
    game_account_id: gameAccountId,
    auth_provider: 'sdk'
  };
}

async function seedReview(
  runId: string,
  hero: string,
  title: string,
  badge: string
): Promise<void> {
  const payload = {
    v: 1,
    rev: '1',
    s: 85,
    title,
    badges: [badge],
    n: 10,
    t1: 8,
    t2: 1,
    hl: [0],
    c: [
      {
        d: 1,
        h: 0,
        k: 's',
        ok: 1,
        p: 0,
        r: 0,
        o: [['template-0', 'top', null, 1]],
        tag: 'brilliant'
      }
    ]
  };
  const stream = new Response(
    new TextEncoder().encode(JSON.stringify(payload))
  ).body!.pipeThrough(new CompressionStream('gzip'));
  const gz = new Uint8Array(await new Response(stream).arrayBuffer());
  const now = Date.now();
  await env.REVIEWS_DB.prepare(
    `INSERT OR REPLACE INTO run_choice_reviews
      (run_id, hero, rev, title, badges_json, stored_at_ms, payload_gz, updated_at_ms)
     VALUES (?1, ?2, '1', ?3, ?4, ?5, ?6, ?5)`
  )
    .bind(runId, hero, title, JSON.stringify([badge]), now, gz)
    .run();
}

function officialSummary(id: string, userName: string): Response {
  return new Response(
    JSON.stringify({
      id,
      userName,
      email: 'official@secret.com',
      hasViewedDailySpecial: true
    }),
    { status: 200, headers: { 'Content-Type': 'application/json' } }
  );
}

async function register(
  harness: Harness,
  email: string,
  password = PASSWORD
): Promise<string> {
  expect(
    (await webPost(harness, '/api/register/start', { email })).status
  ).toBe(200);
  const confirmed = await webPost(harness, '/api/register/confirm', {
    email,
    code: lastCode(harness.sent),
    password
  });
  expect(confirmed.status).toBe(200);
  return cookieOf(confirmed);
}

async function accountIdOf(email: string): Promise<string> {
  const row = await env.DB.prepare(
    `SELECT account_id FROM bpp_accounts WHERE email = ?1`
  )
    .bind(email)
    .first<{ account_id: string }>();
  if (row === null) throw new Error(`No account for ${email}`);
  return row.account_id;
}

function bindBody(bindCode: string, gameAccountId: string) {
  return {
    bind_code: bindCode,
    game_token: 'jwe.game.token.secret',
    game_account_id: gameAccountId,
    platform: 'Steam',
    flavor: 'Paid'
  };
}

async function newBindCode(harness: Harness, cookie: string): Promise<string> {
  const response = await webPost(harness, '/api/bind-code', {}, cookie);
  expect(response.status).toBe(200);
  return (await response.json<{ code: string }>()).code;
}

async function linkedAccount(
  harness: Harness,
  email: string,
  gameAccountId: string,
  userName = 'Player'
): Promise<{ cookie: string; accountId: string }> {
  const cookie = await register(harness, email);
  const code = await newBindCode(harness, cookie);
  const fetchSpy = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(officialSummary(gameAccountId, userName));
  const bound = await modPost(
    harness,
    '/account/bind',
    bindBody(code, gameAccountId)
  );
  fetchSpy.mockRestore();
  expect(bound.status).toBe(200);
  return { cookie, accountId: await accountIdOf(email) };
}

// A D1 binding that runs `before` once, right before the first statement whose
// SQL matches `pattern` executes: a deterministic stand-in for a concurrent
// request landing between a handler's check and its write.
function interleavedDb(pattern: RegExp, before: () => Promise<unknown>) {
  let fired = false;
  const fire = async () => {
    if (fired) return;
    fired = true;
    await before();
  };
  const wrap = (statement: D1PreparedStatement, sql: string) =>
    new Proxy(statement, {
      get(target, property) {
        if (property === 'bind') {
          return (...values: unknown[]) => wrap(target.bind(...values), sql);
        }
        if (
          pattern.test(sql) &&
          (property === 'run' || property === 'first' || property === 'all')
        ) {
          return async (...args: unknown[]) => {
            await fire();
            return (
              Reflect.get(target, property) as (...a: unknown[]) => unknown
            ).apply(target, args);
          };
        }
        const value = Reflect.get(target, property);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });
  return new Proxy(env.DB, {
    get(target, property) {
      if (property === 'prepare') {
        return (sql: string) => wrap(target.prepare(sql), sql);
      }
      if (property === 'batch') {
        return async (statements: D1PreparedStatement[]) => {
          await fire();
          return target.batch(statements);
        };
      }
      const value = Reflect.get(target, property);
      return typeof value === 'function' ? value.bind(target) : value;
    }
  });
}

async function count(sql: string, ...params: unknown[]): Promise<number> {
  const row = await env.DB.prepare(sql)
    .bind(...params)
    .first<{ c: number }>();
  return Number(row?.c);
}

const RUN_PROJECTION = {
  status: 'completed',
  game_mode: 'Ranked',
  hero: 'Vanessa',
  started_at_ms: 1_785_620_000_000,
  ended_at_ms: 1_785_625_000_000,
  day: 12,
  victories: 10,
  losses: 2,
  prestige: 20,
  final_player_rank: 'Legend',
  final_player_rating: 1450,
  final_player_rating_delta: 28,
  final_player_peak_rating: 1490
};

afterEach(() => {
  vi.restoreAllMocks();
});

describe('website registration, login, and password reset', () => {
  test('register start sends a code only for a new email, and confirm creates the account and a session', async () => {
    const harness = makeHarness();
    const start = await webPost(harness, '/api/register/start', {
      email: '  New@Example.COM '
    });
    expect(start.status).toBe(200);
    expect(await start.json()).toEqual({ ok: true });
    expect(harness.sent).toHaveLength(1);
    expect(harness.sent[0].to).toBe('new@example.com');
    const code = lastCode(harness.sent);
    expect(harness.sent[0].subject).toBe(`BazaarPlusPlus 注册验证码：${code}`);
    expect(harness.sent[0].html).toContain(`>${code}</td>`);

    const short = await webPost(harness, '/api/register/confirm', {
      email: 'new@example.com',
      code,
      password: 'short'
    });
    expect(short.status).toBe(400);
    expect(await errorCode(short)).toBe('invalid_password');

    const wrong = await webPost(harness, '/api/register/confirm', {
      email: 'new@example.com',
      code: code === '000000' ? '111111' : '000000',
      password: PASSWORD
    });
    expect(wrong.status).toBe(401);
    expect(await errorCode(wrong)).toBe('invalid_verification_code');

    const confirmed = await webPost(harness, '/api/register/confirm', {
      email: 'NEW@example.com',
      code,
      password: PASSWORD
    });
    expect(confirmed.status).toBe(200);
    expect(await confirmed.json()).toEqual({ email: 'new@example.com' });
    const setCookie = confirmed.headers.get('Set-Cookie') ?? '';
    for (const attribute of ['HttpOnly', 'Secure', 'SameSite=Lax', 'Path=/']) {
      expect(setCookie).toContain(attribute);
    }

    const stored = await env.DB.prepare(
      `SELECT password_hash FROM bpp_accounts WHERE email = 'new@example.com'`
    ).first<{ password_hash: string }>();
    expect(stored?.password_hash).toMatch(
      /^pbkdf2-sha256\$100000\$[A-Za-z0-9_-]{22}\$[A-Za-z0-9_-]{43}$/
    );

    const me = await webGet(harness, '/api/me', cookieOf(confirmed));
    expect(me.status).toBe(200);
    expect(await me.json()).toEqual({
      email: 'new@example.com',
      game: null
    });

    expect(
      (
        await webPost(harness, '/api/register/confirm', {
          email: 'new@example.com',
          code,
          password: PASSWORD
        })
      ).status
    ).toBe(401);
    expect(
      (
        await webPost(harness, '/api/register/start', {
          email: 'new@example.com'
        })
      ).status
    ).toBe(200);
    expect(harness.sent).toHaveLength(1);
  });

  test('a registration that loses the email race gets email_already_registered and no session', async () => {
    const harness = makeHarness();
    await webPost(harness, '/api/register/start', {
      email: 'race@example.com'
    });
    const code = lastCode(harness.sent);
    await env.DB.prepare(
      `INSERT INTO bpp_accounts (account_id, email, password_hash, created_at_ms, updated_at_ms)
       VALUES ('winner', 'race@example.com', 'x', 1, 1)`
    ).run();
    const sessionsBefore = await count(
      `SELECT COUNT(*) AS c FROM bpp_web_sessions`
    );

    const confirmed = await webPost(harness, '/api/register/confirm', {
      email: 'race@example.com',
      code,
      password: PASSWORD
    });
    expect(confirmed.status).toBe(409);
    expect(await errorCode(confirmed)).toBe('email_already_registered');
    expect(await count(`SELECT COUNT(*) AS c FROM bpp_web_sessions`)).toBe(
      sessionsBefore
    );
    expect(await accountIdOf('race@example.com')).toBe('winner');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_email_challenges
         WHERE email = 'race@example.com' AND consumed_at_ms IS NULL`
      )
    ).toBe(1);
  });

  test('a reset whose write fails leaves the code usable for the retry', async () => {
    const harness = makeHarness();
    const cookie = await register(harness, 'retry-reset@example.com');
    await webPost(harness, '/api/password/reset/start', {
      email: 'retry-reset@example.com'
    });
    const code = lastCode(harness.sent);
    const body = {
      email: 'retry-reset@example.com',
      code,
      password: 'brand new password'
    };

    const failingDb = new Proxy(env.DB, {
      get(target, property) {
        if (property === 'batch') {
          return () => Promise.reject(new Error('D1 is down'));
        }
        const value = Reflect.get(target, property);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });
    const failed = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/password/reset/confirm`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Origin: SITE_ORIGIN },
        body: JSON.stringify(body)
      }),
      { ...harness.bindings, DB: failingDb }
    );
    expect(failed.status).toBe(503);
    expect((await webGet(harness, '/api/me', cookie)).status).toBe(200);

    const retried = await webPost(harness, '/api/password/reset/confirm', body);
    expect(retried.status).toBe(200);
    expect((await webGet(harness, '/api/me', cookie)).status).toBe(401);
  });

  test('a login verified against a password that a reset replaces meanwhile gets no session', async () => {
    const harness = makeHarness();
    await register(harness, 'reset-race@example.com');
    const accountId = await accountIdOf('reset-race@example.com');
    const sessionsBefore = await count(
      `SELECT COUNT(*) AS c FROM bpp_web_sessions WHERE account_id = ?1`,
      accountId
    );
    const racingDb = interleavedDb(/INSERT INTO bpp_web_sessions/, () =>
      env.DB.prepare(
        `UPDATE bpp_accounts SET password_hash = 'replaced' WHERE account_id = ?1`
      )
        .bind(accountId)
        .run()
    );
    const login = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/login`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Origin: SITE_ORIGIN },
        body: JSON.stringify({
          email: 'reset-race@example.com',
          password: PASSWORD,
          turnstile_token: tokenFor('login')
        })
      }),
      { ...harness.bindings, DB: racingDb }
    );
    expect(login.status).toBe(401);
    expect(await errorCode(login)).toBe('invalid_credentials');
    expect(login.headers.get('Set-Cookie')).toBeNull();
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_web_sessions WHERE account_id = ?1`,
        accountId
      )
    ).toBe(sessionsBefore);
  });

  test('register start caps sends per email per hour and still answers 200', async () => {
    const harness = makeHarness();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.now());
    for (let index = 0; index < 6; index += 1) {
      clock.mockReturnValue(Date.now() + 60_000);
      const response = await webPost(harness, '/api/register/start', {
        email: 'cap@example.com'
      });
      expect(response.status).toBe(200);
    }
    expect(harness.sent).toHaveLength(5);
  });

  test('login accepts the right password and answers invalid_credentials for a wrong password or an unknown email', async () => {
    const harness = makeHarness();
    await register(harness, 'login@example.com');

    const good = await webPost(harness, '/api/login', {
      email: 'Login@Example.com',
      password: PASSWORD
    });
    expect(good.status).toBe(200);
    expect(await good.json()).toEqual({ email: 'login@example.com' });
    expect((await webGet(harness, '/api/me', cookieOf(good))).status).toBe(200);

    const derive = vi.spyOn(crypto.subtle, 'deriveBits');
    for (const body of [
      { email: 'login@example.com', password: 'wrong password!' },
      { email: 'nobody@example.com', password: PASSWORD }
    ]) {
      derive.mockClear();
      const failed = await webPost(harness, '/api/login', body);
      expect(derive).toHaveBeenCalledOnce();
      expect(derive.mock.calls[0][0]).toMatchObject({
        name: 'PBKDF2',
        hash: 'SHA-256',
        iterations: 100_000
      });
      expect(failed.status).toBe(401);
      expect(failed.headers.get('Set-Cookie')).toBeNull();
      expect(await errorCode(failed)).toBe('invalid_credentials');
    }
  });

  test('the per-email login limiter keys on the normalized email, unknown emails included', async () => {
    const counts = new Map<string, number>();
    const harness = makeHarness({
      LOGIN_EMAIL_RATE_LIMITER: {
        limit: async ({ key }: { key: string }) => {
          const next = (counts.get(key) ?? 0) + 1;
          counts.set(key, next);
          return { success: next <= 2 };
        }
      }
    });
    await register(harness, 'limited@example.com');

    expect(
      (
        await webPost(harness, '/api/login', {
          email: 'limited@example.com',
          password: PASSWORD
        })
      ).status
    ).toBe(200);
    expect(
      (
        await webPost(harness, '/api/login', {
          email: ' LIMITED@example.com',
          password: 'wrong password!'
        })
      ).status
    ).toBe(401);
    const third = await webPost(harness, '/api/login', {
      email: 'Limited@Example.com',
      password: PASSWORD
    });
    expect(third.status).toBe(429);
    expect(third.headers.get('Retry-After')).toBe('60');
    expect(await errorCode(third)).toBe('rate_limited');

    for (let index = 0; index < 2; index += 1) {
      expect(
        (
          await webPost(harness, '/api/login', {
            email: 'ghost@example.com',
            password: PASSWORD
          })
        ).status
      ).toBe(401);
    }
    expect(
      (
        await webPost(harness, '/api/login', {
          email: 'ghost@example.com',
          password: PASSWORD
        })
      ).status
    ).toBe(429);
    expect([...counts.keys()].sort()).toEqual([
      'ghost@example.com',
      'limited@example.com',
      'otp-confirm:register:limited@example.com'
    ]);
  });

  test('password reset sets the new password, signs out every session, and signs this browser in', async () => {
    const harness = makeHarness();
    const first = await register(harness, 'reset@example.com');
    const second = cookieOf(
      await webPost(harness, '/api/login', {
        email: 'reset@example.com',
        password: PASSWORD
      })
    );

    const unknown = await webPost(harness, '/api/password/reset/start', {
      email: 'unknown@example.com'
    });
    expect(unknown.status).toBe(200);
    expect(harness.sent).toHaveLength(1);

    expect(
      (
        await webPost(harness, '/api/password/reset/start', {
          email: 'reset@example.com'
        })
      ).status
    ).toBe(200);
    expect(harness.sent).toHaveLength(2);
    expect(harness.sent[1].subject).toContain('重置密码验证码');
    const reset = await webPost(harness, '/api/password/reset/confirm', {
      email: 'reset@example.com',
      code: lastCode(harness.sent),
      password: 'a brand new password'
    });
    expect(reset.status).toBe(200);
    expect(await reset.json()).toEqual({ email: 'reset@example.com' });

    for (const old of [first, second]) {
      expect((await webGet(harness, '/api/me', old)).status).toBe(401);
    }
    expect((await webGet(harness, '/api/me', cookieOf(reset))).status).toBe(
      200
    );
    expect(
      (
        await webPost(harness, '/api/login', {
          email: 'reset@example.com',
          password: PASSWORD
        })
      ).status
    ).toBe(401);
    expect(
      (
        await webPost(harness, '/api/login', {
          email: 'reset@example.com',
          password: 'a brand new password'
        })
      ).status
    ).toBe(200);
  });
});

describe('Turnstile on register start, login, and reset start', () => {
  const STARTS = [
    ['/api/register/start', { email: 'bot@example.com' }],
    ['/api/password/reset/start', { email: 'bot@example.com' }],
    ['/api/login', { email: 'bot@example.com', password: PASSWORD }]
  ] as const;

  function sealedHarness(overrides: Partial<Env> = {}): {
    harness: Harness;
    loginLimits: () => number;
  } {
    let limits = 0;
    const harness = makeHarness({
      DB: new Proxy(env.DB, {
        get() {
          throw new Error('D1 must not be reached before Turnstile passes');
        }
      }),
      LOGIN_EMAIL_RATE_LIMITER: {
        limit: async () => {
          limits += 1;
          return { success: true };
        }
      },
      ...overrides
    });
    return { harness, loginLimits: () => limits };
  }

  async function expectRefused(
    harness: Harness,
    body: Record<string, unknown>,
    status: number,
    code: string,
    retryable: boolean
  ): Promise<void> {
    for (const [path, fields] of STARTS) {
      const response = await webPost(harness, path, { ...fields, ...body });
      expect(response.status, path).toBe(status);
      const { error } = await response.json<{
        error: { code: string; retryable: boolean };
      }>();
      expect(error, path).toMatchObject({ code, retryable });
    }
    expect(harness.sent).toEqual([]);
  }

  test('a missing or failed token gets captcha_failed before any D1 query, email, or login limit', async () => {
    const { harness, loginLimits } = sealedHarness();
    await expectRefused(
      harness,
      { turnstile_token: undefined },
      403,
      'captcha_failed',
      false
    );
    await expectRefused(
      harness,
      { turnstile_token: 'x'.repeat(2049) },
      403,
      'captcha_failed',
      false
    );

    // Cloudflare's always-fail test secret.
    const failing = sealedHarness({
      TURNSTILE_SECRET_KEY: '2x0000000000000000000000000000000AA'
    });
    await expectRefused(failing.harness, {}, 403, 'captcha_failed', false);
    expect(loginLimits() + failing.loginLimits()).toBe(0);
  });

  test('a token solved on another host gets captcha_failed', async () => {
    const { harness } = sealedHarness();
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (_url, init) => {
      const token = (init!.body as FormData).get('response');
      return Response.json({
        success: true,
        hostname: 'evil.example',
        action: typeof token === 'string' ? token.split(':')[1] : undefined
      });
    });
    await expectRefused(harness, {}, 403, 'captcha_failed', false);
  });

  test('a token solved for another form gets captcha_failed', async () => {
    const { harness } = sealedHarness();
    for (const [path, fields] of STARTS) {
      const other = path === '/api/login' ? 'register' : 'login';
      const response = await webPost(harness, path, {
        ...fields,
        turnstile_token: tokenFor(other)
      });
      expect(response.status, path).toBe(403);
      expect(await errorCode(response), path).toBe('captcha_failed');
    }
    expect(harness.sent).toEqual([]);
  });

  test('a siteverify outage gets retryable captcha_unavailable', async () => {
    const { harness } = sealedHarness();
    const fetchSpy = vi
      .spyOn(globalThis, 'fetch')
      .mockRejectedValue(new Error('timeout'));
    await expectRefused(harness, {}, 503, 'captcha_unavailable', true);
    fetchSpy.mockResolvedValue(new Response('oops', { status: 500 }));
    await expectRefused(harness, {}, 503, 'captcha_unavailable', true);
  });

  test('a missing or rejected secret fails closed with internal_error', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const missing = sealedHarness({ TURNSTILE_SECRET_KEY: undefined });
    await expectRefused(missing.harness, {}, 500, 'internal_error', true);
    const wrong = sealedHarness({ TURNSTILE_SECRET_KEY: 'not-our-secret' });
    await expectRefused(wrong.harness, {}, 500, 'internal_error', true);
  });

  test('a passing token reaches the route, and siteverify gets the secret, token, and client address', async () => {
    const harness = makeHarness();
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const response = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/register/start`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Origin: SITE_ORIGIN,
          'CF-Connecting-IP': '203.0.113.7'
        },
        body: JSON.stringify({
          email: 'human@example.com',
          turnstile_token: 'solved-token:register'
        })
      }),
      harness.bindings
    );
    expect(response.status).toBe(200);
    expect(harness.sent).toHaveLength(1);

    expect(fetchSpy).toHaveBeenCalledTimes(1);
    const [url, init] = fetchSpy.mock.calls[0] as [string, RequestInit];
    expect(url).toBe(
      'https://challenges.cloudflare.com/turnstile/v0/siteverify'
    );
    const form = init.body as FormData;
    expect(Object.fromEntries(form)).toEqual({
      secret: env.TURNSTILE_SECRET_KEY,
      response: 'solved-token:register',
      remoteip: '203.0.113.7'
    });
  });

  test('confirm steps, Bind Codes, and logout need no token', async () => {
    const harness = makeHarness();
    const cookie = await register(harness, 'no-token@example.com');
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    expect((await webPost(harness, '/api/bind-code', {}, cookie)).status).toBe(
      200
    );
    expect((await webPost(harness, '/api/logout', {}, cookie)).status).toBe(
      200
    );
    expect(fetchSpy).not.toHaveBeenCalled();
  });
});

describe('Bind Codes and linking from the mod', () => {
  test('a Bind Code replaces the previous one, expires, and is refused once the account is linked', async () => {
    const harness = makeHarness();
    const cookie = await register(harness, 'codes@example.com');
    const before = Date.now();
    const response = await webPost(harness, '/api/bind-code', {}, cookie);
    const first = await response.json<{
      code: string;
      expires_at_ms: number;
    }>();
    expect(first.code).toMatch(BIND_CODE);
    expect(first.expires_at_ms).toBeGreaterThanOrEqual(before + 10 * 60_000);
    expect(first.expires_at_ms).toBeLessThanOrEqual(Date.now() + 10 * 60_000);

    const second = await newBindCode(harness, cookie);
    expect(second).not.toBe(first.code);
    const accountId = await accountIdOf('codes@example.com');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_bind_codes WHERE account_id = ?1`,
        accountId
      )
    ).toBe(1);
    const stored = await env.DB.prepare(
      `SELECT code_hash FROM bpp_bind_codes WHERE account_id = ?1`
    )
      .bind(accountId)
      .first<{ code_hash: string }>();
    expect(stored?.code_hash).toMatch(/^[0-9a-f]{64}$/);

    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const replaced = await modPost(
      harness,
      '/account/bind',
      bindBody(first.code, 'acct-codes')
    );
    expect(replaced.status).toBe(400);
    expect(await errorCode(replaced)).toBe('invalid_bind_code');

    await env.DB.prepare(
      `UPDATE bpp_bind_codes SET expires_at_ms = 1 WHERE account_id = ?1`
    )
      .bind(accountId)
      .run();
    const expired = await modPost(
      harness,
      '/account/bind',
      bindBody(second, 'acct-codes')
    );
    expect(await errorCode(expired)).toBe('invalid_bind_code');

    expect(fetchSpy).not.toHaveBeenCalled();
    const third = await newBindCode(harness, cookie);
    fetchSpy.mockResolvedValueOnce(officialSummary('acct-codes', 'Codes'));
    expect(
      (await modPost(harness, '/account/bind', bindBody(third, 'acct-codes')))
        .status
    ).toBe(200);
    const linked = await webPost(harness, '/api/bind-code', {}, cookie);
    expect(linked.status).toBe(409);
    expect(await errorCode(linked)).toBe('game_account_already_bound');
  });

  test('POST /account/bind links the game account and consumes the code', async () => {
    const harness = makeHarness();
    const logSpy = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const errSpy = vi
      .spyOn(console, 'error')
      .mockImplementation(() => undefined);
    const cookie = await register(harness, 'alice@example.com');
    const code = await newBindCode(harness, cookie);

    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const malformed = await modPost(
      harness,
      '/account/bind',
      bindBody('XYZ', 'acct-alpha')
    );
    expect(malformed.status).toBe(400);
    expect(await errorCode(malformed)).toBe('invalid_bind_code');
    expect(fetchSpy).not.toHaveBeenCalled();

    fetchSpy.mockResolvedValueOnce(officialSummary('acct-other', 'Other'));
    const mismatch = await modPost(
      harness,
      '/account/bind',
      bindBody(code, 'acct-alpha')
    );
    expect(mismatch.status).toBe(409);
    expect(await errorCode(mismatch)).toBe('account_mismatch');

    const unknown = await modPost(
      harness,
      '/account/bind',
      bindBody(code === '22222222' ? '33333333' : '22222222', 'acct-alpha')
    );
    expect(await errorCode(unknown)).toBe('invalid_bind_code');

    fetchSpy.mockResolvedValueOnce(officialSummary('acct-alpha', 'Alice'));
    expect(fetchSpy).toHaveBeenCalledTimes(1);
    const typed = ` ${code.slice(0, 4).toLowerCase()}-${code.slice(4)} `;
    const bound = await modPost(
      harness,
      '/account/bind',
      bindBody(typed, 'acct-alpha')
    );
    expect(bound.status).toBe(200);
    const [calledUrl, calledInit] = fetchSpy.mock.calls.at(-1) as [
      string,
      RequestInit
    ];
    expect(calledUrl).toBe(OFFICIAL_ACCOUNT_SUMMARY_URL);
    expect(new Headers(calledInit.headers).get('Authorization')).toBe(
      'Bearer jwe.game.token.secret'
    );
    expect(await bound.json()).toEqual({
      user_name: 'Alice',
      email_masked: 'a***@example.com'
    });
    const aliceId = await accountIdOf('alice@example.com');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_bind_codes WHERE account_id = ?1`,
        aliceId
      )
    ).toBe(0);

    const me = await webGet(harness, '/api/me', cookie);
    const meBody = await me.json<{
      game: { user_name: string; linked_at_ms: number };
    }>();
    expect(meBody.game.user_name).toBe('Alice');
    expect(meBody.game.linked_at_ms).toBeGreaterThan(0);

    fetchSpy.mockResolvedValueOnce(officialSummary('acct-alpha', 'Alice'));
    expect(
      await errorCode(
        await modPost(harness, '/account/bind', bindBody(code, 'acct-alpha'))
      )
    ).toBe('invalid_bind_code');

    const logs = JSON.stringify([...logSpy.mock.calls, ...errSpy.mock.calls]);
    for (const secret of [
      code,
      'jwe.game.token.secret',
      'alice@example.com',
      PASSWORD
    ]) {
      expect(logs).not.toContain(secret);
    }
  });

  test('a game account linked elsewhere is refused and the Bind Code stays usable', async () => {
    const harness = makeHarness();
    await linkedAccount(harness, 'first@example.com', 'acct-shared');
    const cookie = await register(harness, 'second@example.com');
    const code = await newBindCode(harness, cookie);

    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      officialSummary('acct-shared', 'Shared')
    );
    const refused = await modPost(
      harness,
      '/account/bind',
      bindBody(code, 'acct-shared')
    );
    expect(refused.status).toBe(409);
    expect(await errorCode(refused)).toBe('game_account_already_bound');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_bind_codes WHERE account_id = ?1`,
        await accountIdOf('second@example.com')
      )
    ).toBe(1);
  });

  test('a link that loses the UNIQUE race rolls the whole batch back and keeps the code', async () => {
    const harness = makeHarness();
    await linkedAccount(harness, 'winner@example.com', 'acct-raced');
    const cookie = await register(harness, 'loser@example.com');
    const code = await newBindCode(harness, cookie);

    let hidden = false;
    const db = new Proxy(env.DB, {
      get(target, property) {
        if (property === 'prepare') {
          return (sql: string) =>
            !hidden &&
            sql.startsWith(
              'SELECT account_id FROM bpp_accounts WHERE game_account_id'
            )
              ? ((hidden = true), { bind: () => ({ first: async () => null }) })
              : target.prepare(sql);
        }
        const value = Reflect.get(target, property);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      officialSummary('acct-raced', 'Raced')
    );
    const raced = await worker.fetch(
      new Request(`${MOD_ORIGIN}/account/bind`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(bindBody(code, 'acct-raced'))
      }),
      { ...harness.bindings, DB: db }
    );
    expect(hidden).toBe(true);
    expect(raced.status).toBe(409);
    expect(await errorCode(raced)).toBe('game_account_already_bound');
    const loser = await accountIdOf('loser@example.com');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_bind_codes WHERE account_id = ?1`,
        loser
      )
    ).toBe(1);
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_accounts WHERE account_id = ?1 AND game_account_id IS NOT NULL`,
        loser
      )
    ).toBe(0);
  });

  test('D1 rolls back earlier statements of a batch when a later one breaks UNIQUE', async () => {
    const harness = makeHarness();
    await linkedAccount(harness, 'held@example.com', 'acct-held');
    const cookie = await register(harness, 'other@example.com');
    await newBindCode(harness, cookie);
    const other = await accountIdOf('other@example.com');

    await expect(
      env.DB.batch([
        env.DB.prepare(`DELETE FROM bpp_bind_codes WHERE account_id = ?1`).bind(
          other
        ),
        env.DB.prepare(
          `UPDATE bpp_accounts SET game_account_id = 'acct-held' WHERE account_id = ?1`
        ).bind(other)
      ])
    ).rejects.toThrow(/UNIQUE constraint failed/);
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_bind_codes WHERE account_id = ?1`,
        other
      )
    ).toBe(1);

    // POST /account/bind reads success from the link UPDATE alone: D1 reports
    // each statement's own changes, not the batch's.
    const results = await env.DB.batch([
      env.DB.prepare(
        `UPDATE bpp_accounts SET updated_at_ms = 2 WHERE account_id = ?1 AND game_account_id IS NULL`
      ).bind(other),
      env.DB.prepare(`DELETE FROM bpp_bind_codes WHERE account_id = ?1`).bind(
        other
      )
    ]);
    expect(results.map(({ meta }) => meta.changes)).toEqual([1, 1]);
  });
});

describe('records read from Bundles', () => {
  const runBytes = new Uint8Array([
    0x1f, 0x8b, 0x08, 0, 0xde, 0xad, 0xbe, 0xef, 0x42, 0x17
  ]);
  const screenshotBytes = new Uint8Array([0xff, 0xd8, 0x55, 0x66, 0xff, 0xd9]);

  async function upload(
    harness: Harness,
    options: Parameters<typeof makeBundleFixture>[0]
  ): Promise<void> {
    const fixture = await makeBundleFixture({
      createdAtMs: Date.now(),
      ...options
    });
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      harness.bindings
    );
    expect(response.status).toBe(201);
  }

  test('every upload keeps its terminal facts and Run range on the Bundle row', async () => {
    const harness = makeHarness();
    vi.spyOn(console, 'log').mockImplementation(() => undefined);
    await upload(harness, {
      bundleId: '01J00000000000000000001001',
      runId: 'run-facts',
      uploaderAccountId: 'acct-anyone',
      runProjection: RUN_PROJECTION,
      runBytes,
      screenshotBytes
    });
    await upload(harness, {
      bundleId: '01J00000000000000000001002',
      runId: 'run-legacy',
      uploaderAccountId: 'acct-anyone'
    });

    const rows = await env.DB.prepare(
      `SELECT run_id, hero, victories, losses, prestige, final_player_rank, final_player_rating,
              final_player_rating_delta, final_player_peak_rating, ended_at_ms, object_key, run_offset, run_length
       FROM bundles WHERE uploader_account_id = 'acct-anyone' ORDER BY run_id`
    ).all<Record<string, unknown> & { object_key: string }>();
    expect(rows.results.map(({ object_key: _key, ...row }) => row)).toEqual([
      {
        run_id: 'run-facts',
        hero: 'Vanessa',
        victories: 10,
        losses: 2,
        prestige: 20,
        final_player_rank: 'Legend',
        final_player_rating: 1450,
        final_player_rating_delta: 28,
        final_player_peak_rating: 1490,
        ended_at_ms: 1_785_625_000_000,
        run_offset: expect.any(Number),
        run_length: runBytes.byteLength
      },
      {
        run_id: 'run-legacy',
        hero: null,
        victories: null,
        losses: null,
        prestige: null,
        final_player_rank: null,
        final_player_rating: null,
        final_player_rating_delta: null,
        final_player_peak_rating: null,
        ended_at_ms: null,
        run_offset: expect.any(Number),
        run_length: expect.any(Number)
      }
    ]);
    const [facts] = rows.results;
    const ranged = await env.BUNDLE_BUCKET.get(facts.object_key, {
      range: {
        offset: Number(facts.run_offset),
        length: Number(facts.run_length)
      }
    });
    expect(new Uint8Array(await ranged!.arrayBuffer())).toEqual(runBytes);
  });

  test('a linked account sees its own Bundles from before the link, within the R2 window, with terminal facts', async () => {
    const harness = makeHarness();
    vi.spyOn(console, 'log').mockImplementation(() => undefined);
    await upload(harness, {
      bundleId: '01J00000000000000000002001',
      runId: 'run-before-link',
      uploaderAccountId: 'acct-player',
      runProjection: {
        ended_at_ms: RUN_PROJECTION.ended_at_ms,
        final_player_rating: 1422
      },
      runBytes
    });
    const { cookie } = await linkedAccount(
      harness,
      'player@example.com',
      'acct-player'
    );
    await upload(harness, {
      bundleId: '01J00000000000000000002002',
      runId: 'run-after-link',
      uploaderAccountId: 'acct-player',
      runProjection: { ...RUN_PROJECTION, hero: 'Dooley', victories: 4 },
      runBytes
    });
    for (const [bundleId, runId, uploader, projection] of [
      ['01J00000000000000000002003', 'run-no-facts', 'acct-player', undefined],
      [
        '01J00000000000000000002004',
        'run-expired',
        'acct-player',
        RUN_PROJECTION
      ],
      ['01J00000000000000000002005', 'run-other', 'acct-other', RUN_PROJECTION]
    ] as const) {
      await upload(harness, {
        bundleId,
        runId,
        uploaderAccountId: uploader,
        runProjection: projection,
        runBytes
      });
    }
    await env.DB.prepare(
      `UPDATE bundles SET stored_at_ms = ?1 WHERE run_id = 'run-expired'`
    )
      .bind(Date.now() - 8 * 24 * 60 * 60 * 1000 - 1000)
      .run();

    const listed = await webGet(harness, '/api/runs', cookie);
    expect(listed.status).toBe(200);
    const { runs } = await listed.json<{ runs: Array<{ run_id: string }> }>();
    expect(runs.map(({ run_id }) => run_id).sort()).toEqual([
      'run-after-link',
      'run-before-link'
    ]);
    expect(
      runs.find(({ run_id }) => run_id === 'run-before-link')
    ).toMatchObject({
      final_player_rating: 1422,
      final_player_peak_rating: null
    });
    expect(runs.find(({ run_id }) => run_id === 'run-after-link')).toEqual({
      run_id: 'run-after-link',
      hero: 'Dooley',
      victories: 4,
      losses: 2,
      prestige: 20,
      final_player_rank: 'Legend',
      final_player_rating: 1450,
      final_player_rating_delta: 28,
      final_player_peak_rating: 1490,
      ended_at_ms: 1_785_625_000_000
    });

    for (const runId of ['run-no-facts', 'run-expired', 'run-other']) {
      for (const suffix of ['', '/payload']) {
        const response = await webGet(
          harness,
          `/api/runs/${runId}${suffix}`,
          cookie
        );
        expect(response.status, `${runId}${suffix}`).toBe(404);
      }
    }

    await pruneExpiredBundles(env.DB, Date.now() + 20 * 24 * 60 * 60 * 1000);
    expect(await count(`SELECT COUNT(*) AS c FROM bundles`)).toBe(0);
    expect(await (await webGet(harness, '/api/runs', cookie)).json()).toEqual({
      runs: []
    });
  });
});

describe('website account API', () => {
  test.each([
    'https://attacker.workers.dev',
    'https://bazaarplusplus-site-preview.attacker.workers.dev'
  ])('rejects a same-origin POST from %s', async (origin) => {
    const response = await webPost(
      makeHarness(),
      '/api/logout',
      {},
      undefined,
      origin
    );
    expect(response.status).toBe(403);
    expect(await response.json()).toMatchObject({
      error: { code: 'forbidden_origin' }
    });
  });

  test('serves /api/* only through WebApi, checks Origin on POST, and answers 404 and 405', async () => {
    const harness = makeHarness();
    expect(
      (
        await worker.fetch(
          new Request(`${MOD_ORIGIN}/api/me`),
          harness.bindings
        )
      ).status
    ).toBe(404);
    expect(typeof WebApi).toBe('function');

    const noOrigin = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/login`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: 'a@example.com', password: PASSWORD })
      }),
      harness.bindings
    );
    expect(noOrigin.status).toBe(403);
    expect(
      (
        await handleWebApiRequest(
          new Request(`${SITE_ORIGIN}/api/login`, {
            method: 'POST',
            headers: { Origin: 'https://evil.example' },
            body: '{}'
          }),
          harness.bindings
        )
      ).status
    ).toBe(403);
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      Response.json({
        success: true,
        hostname: new URL(PREVIEW_ORIGIN).hostname,
        action: 'register'
      })
    );
    expect(
      (
        await webPost(
          harness,
          '/api/register/start',
          { email: 'preview@example.com' },
          undefined,
          PREVIEW_ORIGIN
        )
      ).status
    ).toBe(200);

    for (const removed of [
      '/api/login/start',
      '/api/login/confirm',
      '/api/unbind'
    ]) {
      expect((await webPost(harness, removed)).status).toBe(404);
    }
    expect((await webGet(harness, '/api/runs/run-1/extra')).status).toBe(404);
    const wrongMethod = await webPost(harness, '/api/runs/run-1/payload');
    expect(wrongMethod.status).toBe(405);
    expect(wrongMethod.headers.get('Allow')).toBe('GET');
    expect((await webGet(harness, '/api/me')).status).toBe(401);
  });

  test('/api/me names the linked game account, and an unlinked account has no records', async () => {
    const harness = makeHarness();
    const { cookie } = await linkedAccount(
      harness,
      'me@example.com',
      'acct-me',
      'Me'
    );
    const me = await (
      await webGet(harness, '/api/me', cookie)
    ).json<{
      email: string;
      game: { user_name: string; linked_at_ms: number };
    }>();
    expect(me).toEqual({
      email: 'me@example.com',
      game: {
        user_name: 'Me',
        linked_at_ms: expect.any(Number),
        can_upgrade_sdk: false
      }
    });

    const unlinkedCookie = await register(harness, 'empty@example.com');
    expect(
      await (await webGet(harness, '/api/runs', unlinkedCookie)).json()
    ).toEqual({ runs: [] });
    expect(
      (await webGet(harness, '/api/runs/run-1', unlinkedCookie)).status
    ).toBe(404);
  });

  test('/api/runs/<id> and its payload serve only the signed-in owner', async () => {
    const harness = makeHarness();
    const owner = await linkedAccount(harness, 'owner@example.com', 'acct-own');
    const stranger = await linkedAccount(
      harness,
      'stranger@example.com',
      'acct-stranger'
    );
    const runBytes = new Uint8Array([0x1f, 0x8b, 0x08, 9, 8, 7]);
    const fixture = await makeBundleFixture({
      createdAtMs: Date.now(),
      bundleId: '01J00000000000000000003001',
      runId: 'run-owned',
      uploaderAccountId: 'acct-own',
      runProjection: RUN_PROJECTION,
      runBytes,
      screenshotBytes: new Uint8Array([0xff, 0xd8, 0xff, 0xd9])
    });
    vi.spyOn(console, 'log').mockImplementation(() => undefined);
    expect(
      (
        await worker.fetch(
          uploadRequest(fixture.body, fixture.headers),
          harness.bindings
        )
      ).status
    ).toBe(201);

    const run = await webGet(harness, '/api/runs/run-owned', owner.cookie);
    expect(run.status).toBe(200);
    expect(run.headers.get('X-Content-Type-Options')).toBe('nosniff');
    expect(run.headers.get('Referrer-Policy')).toBe('no-referrer');
    expect(await run.json()).toEqual({
      run: {
        run_id: 'run-owned',
        hero: 'Vanessa',
        victories: 10,
        losses: 2,
        prestige: 20,
        final_player_rank: 'Legend',
        final_player_rating: 1450,
        final_player_rating_delta: 28,
        final_player_peak_rating: 1490,
        ended_at_ms: 1_785_625_000_000
      }
    });

    const payload = await webGet(
      harness,
      '/api/runs/run-owned/payload',
      owner.cookie
    );
    expect(payload.status).toBe(200);
    expect(payload.headers.get('X-Content-Type-Options')).toBe('nosniff');
    expect(payload.headers.get('Referrer-Policy')).toBe('no-referrer');
    expect(payload.headers.get('Content-Type')).toBe(
      'application/x-bpp-run-v6'
    );
    expect(payload.headers.get('Cache-Control')).toBe('private, no-store');
    expect(new Uint8Array(await payload.arrayBuffer())).toEqual(runBytes);

    for (const [path, cookie] of [
      ['/api/runs/run-owned', stranger.cookie],
      ['/api/runs/run-owned/payload', stranger.cookie],
      ['/api/runs/run-missing', owner.cookie]
    ] as const) {
      const response = await webGet(harness, path, cookie);
      expect(response.status, path).toBe(404);
      expect(await errorCode(response)).toBe('not_found');
    }
    expect((await webGet(harness, '/api/runs/run-owned')).status).toBe(401);

    const { object_key } = (await env.DB.prepare(
      `SELECT object_key FROM bundles WHERE run_id = 'run-owned'`
    ).first<{ object_key: string }>())!;
    await env.BUNDLE_BUCKET.delete(object_key);
    const gone = await webGet(
      harness,
      '/api/runs/run-owned/payload',
      owner.cookie
    );
    expect(gone.status).toBe(404);
    expect(await errorCode(gone)).toBe('not_found');
  });

  test('unlink removes only the game link and Bind Code; the Bundles stay as Ghost data', async () => {
    const harness = makeHarness();
    const linked = await linkedAccount(harness, 'unlink@example.com', 'acct-u');
    const fixture = await makeBundleFixture({
      createdAtMs: Date.now(),
      bundleId: '01J00000000000000000004001',
      runId: 'run-unlinked',
      uploaderAccountId: 'acct-u',
      runProjection: RUN_PROJECTION
    });
    vi.spyOn(console, 'log').mockImplementation(() => undefined);
    await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      harness.bindings
    );
    expect(
      (
        await (
          await webGet(harness, '/api/runs', linked.cookie)
        ).json<{
          runs: unknown[];
        }>()
      ).runs
    ).toHaveLength(1);

    const unlinked = await webPost(harness, '/api/unlink', {}, linked.cookie);
    expect(unlinked.status).toBe(200);
    expect(await unlinked.json()).toEqual({ ok: true });
    expect(unlinked.headers.get('Set-Cookie')).toBeNull();

    const account = await env.DB.prepare(
      `SELECT game_account_id, game_user_name, linked_at_ms FROM bpp_accounts WHERE account_id = ?1`
    )
      .bind(linked.accountId)
      .first();
    expect(account).toEqual({
      game_account_id: null,
      game_user_name: null,
      linked_at_ms: null
    });
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bundles WHERE uploader_account_id = 'acct-u'`
      )
    ).toBe(1);

    const me = await webGet(harness, '/api/me', linked.cookie);
    expect(me.status).toBe(200);
    expect(await me.json()).toMatchObject({ game: null });
    expect(
      await (await webGet(harness, '/api/runs', linked.cookie)).json()
    ).toEqual({ runs: [] });
    expect(
      (await webGet(harness, '/api/runs/run-unlinked', linked.cookie)).status
    ).toBe(404);
    await newBindCode(harness, linked.cookie);
  });

  test('account delete checks the password, then removes the rows and the cookie', async () => {
    const harness = makeHarness();
    const linked = await linkedAccount(harness, 'delete@example.com', 'acct-d');
    await webPost(harness, '/api/password/reset/start', {
      email: 'delete@example.com'
    });

    const wrong = await webPost(
      harness,
      '/api/account/delete',
      { password: 'not the password' },
      linked.cookie
    );
    expect(wrong.status).toBe(401);
    expect(await errorCode(wrong)).toBe('invalid_credentials');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_accounts WHERE account_id = ?1`,
        linked.accountId
      )
    ).toBe(1);

    const deleted = await webPost(
      harness,
      '/api/account/delete',
      { password: PASSWORD },
      linked.cookie
    );
    expect(deleted.status).toBe(200);
    expect(deleted.headers.get('Set-Cookie')).toContain('Max-Age=0');
    for (const [table, column, value] of [
      ['bpp_accounts', 'account_id', linked.accountId],
      ['bpp_account_game_identities', 'account_id', linked.accountId],
      ['bpp_web_sessions', 'account_id', linked.accountId],
      ['bpp_bind_codes', 'account_id', linked.accountId],
      ['bpp_email_challenges', 'email', 'delete@example.com']
    ]) {
      expect(
        await count(
          `SELECT COUNT(*) AS c FROM ${table} WHERE ${column} = ?1`,
          value
        ),
        table
      ).toBe(0);
    }
    expect((await webGet(harness, '/api/me', linked.cookie)).status).toBe(401);
  });

  test('logout counts streamed bytes and requires JSON only for nonempty bodies', async () => {
    const h = makeHarness();
    const logout = (
      body: BodyInit | null,
      headers: Record<string, string> = {}
    ) =>
      handleWebApiRequest(
        new Request(SITE_ORIGIN + '/api/logout', {
          method: 'POST',
          headers: { Origin: SITE_ORIGIN, ...headers },
          body
        }),
        h.bindings
      );
    expect((await logout(null)).status).toBe(200);
    expect(
      (await logout('{}', { 'Content-Type': 'application/jsonp' })).status
    ).toBe(400);
    const headers = { 'Content-Type': 'application/json; charset=utf-8' };
    expect((await logout('{}'.padEnd(16384), headers)).status).toBe(200);
    expect((await logout('{}'.padEnd(16385), headers)).status).toBe(400);
    const cancel = vi.fn();
    const stream = new ReadableStream<Uint8Array>(
      {
        start(controller) {
          controller.enqueue(
            new TextEncoder().encode('{"x":"' + '界'.repeat(5459))
          );
          controller.enqueue(new TextEncoder().encode('"}'));
        },
        pull(controller) {
          controller.close();
        },
        cancel
      },
      { highWaterMark: 0 }
    );
    expect((await logout(stream, headers)).status).toBe(400);
    expect(cancel).toHaveBeenCalled();
  });

  test.each([
    '/api/logout',
    '/api/unlink',
    '/api/runs/00000000-0000-4000-8000-000000000002/review/share'
  ])('limits %s by client', async (path) => {
    const h = makeHarness({
      ACCOUNT_RATE_LIMITER: { limit: async () => ({ success: false }) }
    });
    expect((await webPost(h, path)).status).toBe(429);
  });

  test('delete limits the session email before checking the password', async () => {
    const h = makeHarness();
    const cookie = await register(h, 'del-limit@example.com');
    const limit = vi.fn(async () => ({ success: false }));
    h.bindings.LOGIN_EMAIL_RATE_LIMITER = { limit };
    const verify = vi.spyOn(accountCrypto, 'verifyPassword');
    expect(
      (
        await webPost(
          h,
          '/api/account/delete',
          { password: 'wrong-password' },
          cookie
        )
      ).status
    ).toBe(429);
    expect(limit).toHaveBeenCalledWith({ key: 'delete:del-limit@example.com' });
    expect(verify).not.toHaveBeenCalled();
  });

  test('logout clears the cookie but reports failed D1 revocation', async () => {
    const h = makeHarness();
    const cookie = await register(h, 'failed-logout@example.com');
    h.bindings.DB = interleavedDb(/DELETE FROM bpp_web_sessions/i, async () => {
      throw new Error('offline');
    });
    const out = await webPost(h, '/api/logout', {}, cookie);
    expect(out.status).toBe(503);
    expect(await errorCode(out)).toBe('storage_unavailable');
    expect(out.headers.get('Set-Cookie')).toContain('Max-Age=0');
    expect((await webGet(h, '/api/me', cookie)).status).toBe(200);
  });

  test('logout deletes the session and clears the cookie', async () => {
    const harness = makeHarness();
    const cookie = await register(harness, 'logout@example.com');
    const out = await webPost(harness, '/api/logout', {}, cookie);
    expect(out.status).toBe(200);
    expect(out.headers.get('Set-Cookie')).toContain('Max-Age=0');
    expect((await webGet(harness, '/api/me', cookie)).status).toBe(401);
  });
});

describe('Bazaar.Sdk account verification and legacy UUID preservation', () => {
  const LEGACY_UUID = '11111111-2222-3333-4444-555555555555';
  const LEGACY_UUID_OTHER = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';
  const SDK_BIG_INT64 = '9007199254740993';
  const SDK_UPGRADE_INT64 = '9007199254740995';
  const SDK_MAX_INT64 = '9223372036854775807';
  const runBytesLegacy = new Uint8Array([0x1f, 0x8b, 0x08, 0, 0xaa, 0xbb]);
  const runBytesSdk = new Uint8Array([0x1f, 0x8b, 0x08, 0, 0xcc, 0xdd, 0xee]);

  async function uploadRun(
    harness: Harness,
    options: Parameters<typeof makeBundleFixture>[0]
  ): Promise<void> {
    const fixture = await makeBundleFixture({
      createdAtMs: Date.now(),
      ...options
    });
    const response = await worker.fetch(
      uploadRequest(fixture.body, fixture.headers),
      harness.bindings
    );
    expect(response.status).toBe(201);
  }

  test('fresh Bazaar.Sdk link verifies against api.playthebazaar.com with int64 precision safety and no platform headers', async () => {
    const harness = makeHarness();
    const logSpy = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const errSpy = vi
      .spyOn(console, 'error')
      .mockImplementation(() => undefined);
    const cookie = await register(harness, 'sdk-fresh@example.com');
    const code = await newBindCode(harness, cookie);

    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    // Nested "id" and string literal containing "id" before the top-level int64 above MAX_SAFE_INTEGER.
    fetchSpy.mockResolvedValueOnce(
      officialSdkAccountRaw(
        SDK_BIG_INT64,
        'SdkPlayer',
        '"meta":{"id":999,"note":"escaped \\"id\\":123}"},"id":1,'
      )
    );
    const bound = await modPost(
      harness,
      '/account/bind',
      sdkBindBody(code, SDK_BIG_INT64)
    );
    expect(bound.status).toBe(200);
    expect(await bound.json()).toEqual({
      user_name: 'SdkPlayer',
      email_masked: 's***@example.com'
    });

    const [calledUrl, calledInit] = fetchSpy.mock.calls.at(-1) as [
      string,
      RequestInit
    ];
    expect(calledUrl).toBe(OFFICIAL_SDK_ACCOUNT_URL);
    expect(calledInit.redirect).toBe('manual');
    const headers = new Headers(calledInit.headers);
    expect(headers.get('Authorization')).toBe('Bearer sdk.access.token.secret');
    expect(headers.get('X-Platform')).toBeNull();
    expect(headers.get('X-ClientFlavor')).toBeNull();

    const accountId = await accountIdOf('sdk-fresh@example.com');
    const primary = await env.DB.prepare(
      `SELECT game_account_id FROM bpp_accounts WHERE account_id = ?1`
    )
      .bind(accountId)
      .first<{ game_account_id: string }>();
    expect(primary?.game_account_id).toBe(SDK_BIG_INT64);
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_account_game_identities WHERE account_id = ?1`,
        accountId
      )
    ).toBe(0);

    // Once bound to an SDK int64 ID, minting another Bind Code is refused.
    const nextCode = await webPost(harness, '/api/bind-code', {}, cookie);
    expect(nextCode.status).toBe(409);
    expect(await errorCode(nextCode)).toBe('game_account_already_bound');

    // Runs uploaded under the int64 ID are served cleanly.
    await uploadRun(harness, {
      bundleId: '01J00000000000000000009001',
      runId: 'run-sdk-fresh',
      uploaderAccountId: SDK_BIG_INT64,
      runProjection: RUN_PROJECTION,
      runBytes: runBytesSdk
    });
    const listed = await webGet(harness, '/api/runs', cookie);
    expect(listed.status).toBe(200);
    expect(
      (await listed.json<{ runs: Array<{ run_id: string }> }>()).runs.map(
        (r) => r.run_id
      )
    ).toEqual(['run-sdk-fresh']);
    const payload = await webGet(
      harness,
      '/api/runs/run-sdk-fresh/payload',
      cookie
    );
    expect(payload.status).toBe(200);
    expect(new Uint8Array(await payload.arrayBuffer())).toEqual(runBytesSdk);

    // Also verifies string-encoded int64 and MAX_INT64.
    const maxCookie = await register(harness, 'sdk-max@example.com');
    const maxCode = await newBindCode(harness, maxCookie);
    fetchSpy.mockResolvedValueOnce(
      officialSdkAccountRaw(`"${SDK_MAX_INT64}"`, 'MaxInt64')
    );
    const maxBound = await modPost(
      harness,
      '/account/bind',
      sdkBindBody(maxCode, SDK_MAX_INT64)
    );
    expect(maxBound.status).toBe(200);

    const logs = JSON.stringify([...logSpy.mock.calls, ...errSpy.mock.calls]);
    for (const secret of [
      code,
      'sdk.access.token.secret',
      'secret-steam-id',
      'sdk-fresh@example.com'
    ]) {
      expect(logs).not.toContain(secret);
    }
  });

  test('Bazaar.Sdk verifier rejects bad payloads, auth failures, and invalid auth_provider claims', async () => {
    const harness = makeHarness();
    const cookie = await register(harness, 'sdk-errors@example.com');
    const code = await newBindCode(harness, cookie);
    const fetchSpy = vi.spyOn(globalThis, 'fetch');

    const badProvider = await modPost(harness, '/account/bind', {
      ...sdkBindBody(code, SDK_BIG_INT64),
      auth_provider: 'unknown'
    });
    expect(badProvider.status).toBe(400);
    expect(await errorCode(badProvider)).toBe('invalid_body');

    const nonInt64Claim = await modPost(
      harness,
      '/account/bind',
      sdkBindBody(code, LEGACY_UUID)
    );
    expect(nonInt64Claim.status).toBe(400);
    expect(await errorCode(nonInt64Claim)).toBe('invalid_body');
    expect(fetchSpy).not.toHaveBeenCalled();

    for (const status of [401, 403]) {
      fetchSpy.mockResolvedValueOnce(new Response('nope', { status }));
      const rejected = await modPost(
        harness,
        '/account/bind',
        sdkBindBody(code, SDK_BIG_INT64)
      );
      expect(rejected.status).toBe(401);
      expect(await errorCode(rejected)).toBe('game_token_rejected');
    }

    fetchSpy.mockResolvedValueOnce(officialSdkAccountRaw('123456', 'Mismatch'));
    const mismatch = await modPost(
      harness,
      '/account/bind',
      sdkBindBody(code, SDK_BIG_INT64)
    );
    expect(mismatch.status).toBe(409);
    expect(await errorCode(mismatch)).toBe('account_mismatch');

    for (const badResponse of [
      new Response('upstream down', { status: 502 }),
      new Response('not-json', { status: 200 }),
      officialSdkAccountRaw('0', 'Zero'),
      officialSdkAccountRaw('-42', 'Negative'),
      officialSdkAccountRaw('12.5', 'Float'),
      officialSdkAccountRaw('9223372036854775808', 'Overflow'),
      new Response(JSON.stringify({ id: 42, player: { profile: {} } }), {
        status: 200
      })
    ]) {
      fetchSpy.mockResolvedValueOnce(badResponse);
      const unavailable = await modPost(
        harness,
        '/account/bind',
        sdkBindBody(code, SDK_BIG_INT64)
      );
      expect(unavailable.status).toBe(502);
      expect(await errorCode(unavailable)).toBe('game_api_unavailable');
    }

    fetchSpy.mockRejectedValueOnce(
      new DOMException('timed out', 'TimeoutError')
    );
    const timedOut = await modPost(
      harness,
      '/account/bind',
      sdkBindBody(code, SDK_BIG_INT64)
    );
    expect(timedOut.status).toBe(502);
    expect(await errorCode(timedOut)).toBe('game_api_unavailable');

    // Redirect responses are never followed on either legacy or SDK backends.
    for (const status of [301, 302, 307, 308]) {
      for (const body of [
        bindBody(code, LEGACY_UUID),
        sdkBindBody(code, SDK_BIG_INT64)
      ]) {
        fetchSpy.mockResolvedValueOnce(
          new Response(null, {
            status,
            headers: { Location: 'https://playthebazaar.com/redirected' }
          })
        );
        const redirected = await modPost(harness, '/account/bind', body);
        expect(redirected.status).toBe(502);
        expect(await errorCode(redirected)).toBe('game_api_unavailable');
        const [, init] = fetchSpy.mock.calls.at(-1) as [string, RequestInit];
        expect(init.redirect).toBe('manual');
      }
    }
  });

  test('upgrading a legacy UUID account to Bazaar.Sdk int64 preserves legacy runs, reviews, achievements, and pending review eligibility', async () => {
    const harness = makeHarness();
    vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const { cookie, accountId } = await linkedAccount(
      harness,
      'upgrade@example.com',
      LEGACY_UUID,
      'LegacyName'
    );

    await uploadRun(harness, {
      bundleId: '01J00000000000000000009101',
      runId: 'run-legacy-reviewed',
      uploaderAccountId: LEGACY_UUID,
      runProjection: { ...RUN_PROJECTION, hero: 'Vanessa' },
      runBytes: runBytesLegacy
    });
    await uploadRun(harness, {
      bundleId: '01J00000000000000000009102',
      runId: 'run-legacy-pending',
      uploaderAccountId: LEGACY_UUID,
      runProjection: { ...RUN_PROJECTION, hero: 'Pygmalien' },
      runBytes: runBytesLegacy
    });
    await seedReview(
      'run-legacy-reviewed',
      'Vanessa',
      'legacy_captain',
      'old_badge'
    );

    // Legacy UUID accounts report can_upgrade_sdk: true and may mint a Bind Code
    // to upgrade to Bazaar.Sdk, but cannot swap to a different legacy UUID.
    const meBeforeUpgrade = await webGet(harness, '/api/me', cookie);
    expect(await meBeforeUpgrade.json()).toMatchObject({
      email: 'upgrade@example.com',
      game: { user_name: 'LegacyName', can_upgrade_sdk: true }
    });
    const upgradeCode = await newBindCode(harness, cookie);
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    fetchSpy.mockResolvedValueOnce(
      officialSummary(LEGACY_UUID_OTHER, 'OtherLegacy')
    );
    const blockedLegacySwap = await modPost(
      harness,
      '/account/bind',
      bindBody(upgradeCode, LEGACY_UUID_OTHER)
    );
    expect(blockedLegacySwap.status).toBe(409);
    expect(await errorCode(blockedLegacySwap)).toBe(
      'game_account_already_bound'
    );

    // Upgrade to SDK int64 preserves LEGACY_UUID in bpp_account_game_identities.
    fetchSpy.mockResolvedValueOnce(
      officialSdkAccountRaw(SDK_UPGRADE_INT64, 'UpgradedName')
    );
    const upgraded = await modPost(
      harness,
      '/account/bind',
      sdkBindBody(upgradeCode, SDK_UPGRADE_INT64)
    );
    expect(upgraded.status).toBe(200);
    expect(await upgraded.json()).toEqual({
      user_name: 'UpgradedName',
      email_masked: 'u***@example.com'
    });

    // Primary game_account_id is now int64; further bind codes are refused.
    const me = await webGet(harness, '/api/me', cookie);
    expect(await me.json()).toMatchObject({
      email: 'upgrade@example.com',
      game: { user_name: 'UpgradedName', can_upgrade_sdk: false }
    });
    expect((await webPost(harness, '/api/bind-code', {}, cookie)).status).toBe(
      409
    );
    const ids = await env.DB.prepare(
      `SELECT game_account_id FROM bpp_account_game_identities WHERE account_id = ?1 ORDER BY game_account_id`
    )
      .bind(accountId)
      .all<{ game_account_id: string }>();
    expect(ids.results.map((r) => r.game_account_id)).toEqual([LEGACY_UUID]);

    await uploadRun(harness, {
      bundleId: '01J00000000000000000009103',
      runId: 'run-sdk-reviewed',
      uploaderAccountId: SDK_UPGRADE_INT64,
      runProjection: { ...RUN_PROJECTION, hero: 'Dooley' },
      runBytes: runBytesSdk
    });
    await uploadRun(harness, {
      bundleId: '01J00000000000000000009104',
      runId: 'run-sdk-pending',
      uploaderAccountId: SDK_UPGRADE_INT64,
      runProjection: { ...RUN_PROJECTION, hero: 'Mak' },
      runBytes: runBytesSdk
    });
    await seedReview('run-sdk-reviewed', 'Dooley', 'sdk_master', 'new_badge');

    // /api/runs lists BOTH legacy UUID and SDK int64 runs.
    const runsBody = await (
      await webGet(harness, '/api/runs', cookie)
    ).json<{ runs: Array<{ run_id: string }> }>();
    expect(runsBody.runs.map((r) => r.run_id).sort()).toEqual([
      'run-legacy-pending',
      'run-legacy-reviewed',
      'run-sdk-pending',
      'run-sdk-reviewed'
    ]);

    // Detail, payload, review, and share work for BOTH legacy and SDK runs.
    for (const [runId, expectedBytes] of [
      ['run-legacy-reviewed', runBytesLegacy],
      ['run-sdk-reviewed', runBytesSdk]
    ] as const) {
      expect(
        (await webGet(harness, `/api/runs/${runId}`, cookie)).status,
        runId
      ).toBe(200);
      const payloadResp = await webGet(
        harness,
        `/api/runs/${runId}/payload`,
        cookie
      );
      expect(payloadResp.status, runId).toBe(200);
      expect(new Uint8Array(await payloadResp.arrayBuffer())).toEqual(
        expectedBytes
      );
      const reviewResp = await webGet(
        harness,
        `/api/runs/${runId}/review`,
        cookie
      );
      expect(reviewResp.status, runId).toBe(200);
      const shareResp = await webPost(
        harness,
        `/api/runs/${runId}/review/share`,
        {},
        cookie
      );
      expect(shareResp.status, runId).toBe(200);
    }

    // Achievements credit reviewed runs from BOTH identities.
    const achievements = await (
      await webGet(harness, '/api/reviews/achievements', cookie)
    ).json<{
      totalReviewed: number;
      titles: Record<string, number>;
      badges: Record<string, number>;
    }>();
    expect(achievements).toEqual({
      totalReviewed: 2,
      titles: { legacy_captain: 1, sdk_master: 1 },
      badges: { old_badge: 1, new_badge: 1 }
    });

    // Pending review queue picks up BOTH legacy UUID and SDK int64 pending runs without duplicates.
    const pendingResp = await worker.fetch(
      new Request(`${MOD_ORIGIN}/internal/reviews/pending?rev=1&limit=50`, {
        headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` }
      }),
      harness.bindings
    );
    expect(pendingResp.status).toBe(200);
    const pendingBody = await pendingResp.json<{
      reviews: Array<{ run_id: string }>;
    }>();
    const pendingIds = pendingBody.reviews.map((r) => r.run_id);
    expect(pendingIds).toContain('run-legacy-pending');
    expect(pendingIds).toContain('run-sdk-pending');
    expect(new Set(pendingIds).size).toBe(pendingIds.length);

    // Another BPP account cannot claim either the preserved legacy UUID or the upgraded int64 ID.
    const strangerCookie = await register(harness, 'stranger-sdk@example.com');
    const strangerCode = await newBindCode(harness, strangerCookie);
    fetchSpy.mockResolvedValueOnce(officialSummary(LEGACY_UUID, 'LegacySteal'));
    const stealLegacy = await modPost(
      harness,
      '/account/bind',
      bindBody(strangerCode, LEGACY_UUID)
    );
    expect(stealLegacy.status).toBe(409);
    expect(await errorCode(stealLegacy)).toBe('game_account_already_bound');

    fetchSpy.mockResolvedValueOnce(
      officialSdkAccountRaw(SDK_UPGRADE_INT64, 'SdkSteal')
    );
    const stealSdk = await modPost(
      harness,
      '/account/bind',
      sdkBindBody(strangerCode, SDK_UPGRADE_INT64)
    );
    expect(stealSdk.status).toBe(409);
    expect(await errorCode(stealSdk)).toBe('game_account_already_bound');

    // Concurrent race against the preserved legacy UUID PK in bpp_account_game_identities
    // rolls back the whole batch and preserves the loser's Bind Code and NULL link.
    let hidden = false;
    const racingDb = new Proxy(env.DB, {
      get(target, property) {
        if (property === 'prepare') {
          return (sql: string) =>
            !hidden &&
            sql.startsWith(
              'SELECT account_id FROM bpp_accounts WHERE game_account_id'
            )
              ? ((hidden = true), { bind: () => ({ first: async () => null }) })
              : target.prepare(sql);
        }
        const value = Reflect.get(target, property);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });
    fetchSpy.mockResolvedValueOnce(officialSummary(LEGACY_UUID, 'LegacyRace'));
    const racedLegacy = await worker.fetch(
      new Request(`${MOD_ORIGIN}/account/bind`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(bindBody(strangerCode, LEGACY_UUID))
      }),
      { ...harness.bindings, DB: racingDb }
    );
    expect(hidden).toBe(true);
    expect(racedLegacy.status).toBe(409);
    expect(await errorCode(racedLegacy)).toBe('game_account_already_bound');
    const strangerId = await accountIdOf('stranger-sdk@example.com');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_bind_codes WHERE account_id = ?1`,
        strangerId
      )
    ).toBe(1);
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_accounts WHERE account_id = ?1 AND game_account_id IS NOT NULL`,
        strangerId
      )
    ).toBe(0);

    // Unlink removes both primary and preserved legacy identities cleanly.
    expect((await webPost(harness, '/api/unlink', {}, cookie)).status).toBe(
      200
    );
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_account_game_identities WHERE account_id = ?1`,
        accountId
      )
    ).toBe(0);
    expect(await (await webGet(harness, '/api/runs', cookie)).json()).toEqual({
      runs: []
    });
    expect(
      (await webGet(harness, '/api/runs/run-legacy-reviewed', cookie)).status
    ).toBe(404);
    expect(
      (await webGet(harness, '/api/runs/run-sdk-reviewed', cookie)).status
    ).toBe(404);
    const pendingAfterUnlink = await (
      await worker.fetch(
        new Request(`${MOD_ORIGIN}/internal/reviews/pending?rev=1&limit=50`, {
          headers: { Authorization: `Bearer ${env.REVIEW_INGEST_TOKEN}` }
        }),
        harness.bindings
      )
    ).json<{ reviews: Array<{ run_id: string }> }>();
    const pendingAfterIds = pendingAfterUnlink.reviews.map((r) => r.run_id);
    expect(pendingAfterIds).not.toContain('run-legacy-pending');
    expect(pendingAfterIds).not.toContain('run-sdk-pending');

    // After unlink, the int64 ID can be freshly linked again.
    fetchSpy.mockResolvedValueOnce(
      officialSdkAccountRaw(SDK_UPGRADE_INT64, 'ReboundSdk')
    );
    expect(
      (
        await modPost(
          harness,
          '/account/bind',
          sdkBindBody(strangerCode, SDK_UPGRADE_INT64)
        )
      ).status
    ).toBe(200);
  });

  test('migration triggers keep identity ownership synchronized when the previous Worker unlinks or rebinds', async () => {
    const harness = makeHarness();
    vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const mixedUuid = '22222222-3333-4444-5555-666666666666';
    const accountA = await linkedAccount(
      harness,
      'mixed-a@example.com',
      mixedUuid,
      'MixedA'
    );
    const cookieB = await register(harness, 'mixed-b@example.com');
    const accountBId = await accountIdOf('mixed-b@example.com');
    const cookieC = await register(harness, 'mixed-c@example.com');
    const accountCId = await accountIdOf('mixed-c@example.com');

    await uploadRun(harness, {
      bundleId: '01J00000000000000000009201',
      runId: 'run-mixed-uuid',
      uploaderAccountId: mixedUuid,
      runProjection: RUN_PROJECTION,
      runBytes: runBytesLegacy
    });

    // Previous Worker unlinks Account A by updating only bpp_accounts.
    await env.DB.prepare(
      `UPDATE bpp_accounts
       SET game_account_id = NULL, game_user_name = NULL, linked_at_ms = NULL, updated_at_ms = ?2
       WHERE account_id = ?1`
    )
      .bind(accountA.accountId, Date.now())
      .run();
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_account_game_identities WHERE account_id = ?1`,
        accountA.accountId
      )
    ).toBe(0);

    // Previous Worker then binds the UUID to Account B by updating only bpp_accounts.
    await env.DB.prepare(
      `UPDATE bpp_accounts
       SET game_account_id = ?2, game_user_name = 'MixedB', linked_at_ms = ?3, updated_at_ms = ?3
       WHERE account_id = ?1 AND game_account_id IS NULL`
    )
      .bind(accountBId, mixedUuid, Date.now())
      .run();

    // New Worker links Account A to SDK ID 42. Account A must NOT retain access to mixedUuid.
    const codeA = await newBindCode(harness, accountA.cookie);
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    fetchSpy.mockResolvedValueOnce(officialSdkAccountRaw('42', 'MixedASdk'));
    expect(
      (await modPost(harness, '/account/bind', sdkBindBody(codeA, '42'))).status
    ).toBe(200);

    expect(
      await (await webGet(harness, '/api/runs', accountA.cookie)).json()
    ).toEqual({ runs: [] });
    expect(
      (await webGet(harness, '/api/runs/run-mixed-uuid', accountA.cookie))
        .status
    ).toBe(404);
    expect(
      (await webGet(harness, '/api/runs/run-mixed-uuid', cookieB)).status
    ).toBe(200);

    // Account B upgrades mixedUuid -> SDK ID 43, preserving mixedUuid in bpp_account_game_identities.
    const codeB = await newBindCode(harness, cookieB);
    fetchSpy.mockResolvedValueOnce(officialSdkAccountRaw('43', 'MixedBSdk'));
    expect(
      (await modPost(harness, '/account/bind', sdkBindBody(codeB, '43'))).status
    ).toBe(200);

    // Even if a previous Worker tries to assign mixedUuid directly to Account C on bpp_accounts,
    // the trigger enforces global uniqueness across both tables and aborts the write.
    await expect(
      env.DB.prepare(
        `UPDATE bpp_accounts
         SET game_account_id = ?2, game_user_name = 'MixedC', linked_at_ms = ?3, updated_at_ms = ?3
         WHERE account_id = ?1 AND game_account_id IS NULL`
      )
        .bind(accountCId, mixedUuid, Date.now())
        .run()
    ).rejects.toThrow(/UNIQUE constraint failed/);
    expect(
      (await webGet(harness, '/api/runs/run-mixed-uuid', cookieC)).status
    ).toBe(404);

    // Previous Worker's exact unlink SQL on an upgraded account also clears its preserved legacy identity,
    // and previous Worker's exact bind SQL returns meta.changes === 1 for normal links.
    await env.DB.prepare(
      `UPDATE bpp_accounts
       SET game_account_id = NULL, game_user_name = NULL, linked_at_ms = NULL, updated_at_ms = ?2
       WHERE account_id = ?1`
    )
      .bind(accountBId, Date.now())
      .run();
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_account_game_identities WHERE account_id = ?1`,
        accountBId
      )
    ).toBe(0);
    const oldWorkerBind = await env.DB.prepare(
      `UPDATE bpp_accounts
       SET game_account_id = ?2, game_user_name = 'MixedC', linked_at_ms = ?3, updated_at_ms = ?3
       WHERE account_id = ?1 AND game_account_id IS NULL`
    )
      .bind(accountCId, mixedUuid, Date.now())
      .run();
    expect(oldWorkerBind.meta.changes).toBe(1);
    expect(
      (await webGet(harness, '/api/runs/run-mixed-uuid', cookieC)).status
    ).toBe(200);

    // Updating bpp_account_game_identities cannot assign another account's primary UUID
    // via either game_account_id or account_id mutation.
    const preservedUuid = '44444444-5555-6666-7777-888888888888';
    await env.DB.prepare(
      `INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
       VALUES (?1, ?2, ?3)`
    )
      .bind(preservedUuid, accountA.accountId, Date.now())
      .run();
    await expect(
      env.DB.prepare(
        `UPDATE bpp_account_game_identities
         SET game_account_id = ?1
         WHERE game_account_id = ?2`
      )
        .bind(mixedUuid, preservedUuid)
        .run()
    ).rejects.toThrow(/UNIQUE constraint failed/);
    await expect(
      env.DB.prepare(
        `UPDATE bpp_account_game_identities
         SET account_id = ?1
         WHERE game_account_id = ?2`
      )
        .bind(accountCId, preservedUuid)
        .run()
    ).resolves.toBeDefined();
    await expect(
      env.DB.prepare(
        `UPDATE bpp_account_game_identities
         SET account_id = ?1
         WHERE game_account_id = ?2`
      )
        .bind(accountA.accountId, preservedUuid)
        .run()
    ).resolves.toBeDefined();

    // Update of account_id colliding with a primary game_account_id held by another account aborts.
    const accountD = await linkedAccount(
      harness,
      'mixed-d@example.com',
      '55555555-6666-7777-8888-999999999999',
      'MixedD'
    );
    await env.DB.prepare(
      `INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
       VALUES (?1, ?2, ?3)`
    )
      .bind(
        '55555555-6666-7777-8888-999999999999',
        accountD.accountId,
        Date.now()
      )
      .run();
    await expect(
      env.DB.prepare(
        `UPDATE bpp_account_game_identities
         SET account_id = ?1
         WHERE game_account_id = ?2`
      )
        .bind(accountA.accountId, '55555555-6666-7777-8888-999999999999')
        .run()
    ).rejects.toThrow(/UNIQUE constraint failed/);
  });

  test('AccountBindRequest schema matches runtime legacy/SDK boundaries including signed int64 max', () => {
    expect(
      AccountBindRequest.safeParse(bindBody('ABCD2345', LEGACY_UUID)).success
    ).toBe(true);
    expect(
      AccountBindRequest.safeParse({
        ...bindBody('ABCD2345', LEGACY_UUID),
        auth_provider: 'legacy'
      }).success
    ).toBe(true);
    expect(
      AccountBindRequest.safeParse({
        bind_code: 'ABCD2345',
        game_token: 'tok',
        game_account_id: LEGACY_UUID
      }).success
    ).toBe(false);
    expect(
      AccountBindRequest.safeParse(sdkBindBody('ABCD2345', '1')).success
    ).toBe(true);
    expect(
      AccountBindRequest.safeParse(sdkBindBody('ABCD2345', SDK_BIG_INT64))
        .success
    ).toBe(true);
    expect(
      AccountBindRequest.safeParse(sdkBindBody('ABCD2345', SDK_MAX_INT64))
        .success
    ).toBe(true);
    for (const invalidSdkId of [
      '0',
      '-1',
      '01',
      '9223372036854775808',
      '9999999999999999999',
      LEGACY_UUID
    ]) {
      expect(
        AccountBindRequest.safeParse(sdkBindBody('ABCD2345', invalidSdkId))
          .success,
        invalidSdkId
      ).toBe(false);
    }
  });

  test('bind-code, unlink, logout, and delete reject cross-account or stale-link mutations when expected identity preconditions do not match', async () => {
    const harness = makeHarness();
    vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const aliceUuid = '77777777-4444-5555-6666-777777777771';
    const bobUuid = '77777777-4444-5555-6666-777777777772';
    const bobSdkId = '9007199254740998';

    const alice = await linkedAccount(
      harness,
      'guard-alice@example.com',
      aliceUuid,
      'GuardAlice'
    );
    const bob = await linkedAccount(
      harness,
      'guard-bob@example.com',
      bobUuid,
      'GuardBob'
    );
    const fetchSpy = vi.spyOn(globalThis, 'fetch');

    const bobMeBefore = await (
      await webGet(harness, '/api/me', bob.cookie)
    ).json<{ game: { linked_at_ms: number } }>();
    const bobLegacyLinkedAt = bobMeBefore.game.linked_at_ms;

    // Bob's cookie with Alice's expected_email is rejected on bind-code without touching Bob's bind codes.
    const wrongAccountBindCode = await webPost(
      harness,
      '/api/bind-code',
      {
        expected_email: 'guard-alice@example.com',
        expected_linked_at_ms: bobLegacyLinkedAt
      },
      bob.cookie
    );
    expect(wrongAccountBindCode.status).toBe(409);
    expect(
      (await wrongAccountBindCode.json<{ error: { code: string } }>()).error
        .code
    ).toBe('account_mismatch');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_bind_codes WHERE account_id = ?1`,
        bob.accountId
      )
    ).toBe(0);

    // Matching expected_email and expected_linked_at_ms succeeds for Bob's legacy upgrade bind code.
    const bobCodeResp = await webPost(
      harness,
      '/api/bind-code',
      {
        expected_email: 'guard-bob@example.com',
        expected_linked_at_ms: bobLegacyLinkedAt
      },
      bob.cookie
    );
    expect(bobCodeResp.status).toBe(200);
    const { code: bobUpgradeCode } = await bobCodeResp.json<{ code: string }>();

    // Upgrade Bob to SDK int64 (preserving bobUuid in bpp_account_game_identities).
    fetchSpy.mockResolvedValueOnce(
      officialSdkAccountRaw(bobSdkId, 'GuardBobSdk')
    );
    expect(
      (
        await modPost(
          harness,
          '/account/bind',
          sdkBindBody(bobUpgradeCode, bobSdkId)
        )
      ).status
    ).toBe(200);

    const bobMeAfter = await (
      await webGet(harness, '/api/me', bob.cookie)
    ).json<{ game: { linked_at_ms: number } }>();

    // Stale expected_linked_at_ms on unlink (same account upgraded in another tab) is rejected,
    // keeping Bob's SDK primary link AND preserved legacy UUID intact.
    const staleLinkUnlink = await webPost(
      harness,
      '/api/unlink',
      {
        expected_email: 'guard-bob@example.com',
        expected_linked_at_ms: bobLegacyLinkedAt - 1
      },
      bob.cookie
    );
    expect(staleLinkUnlink.status).toBe(409);
    expect(
      (await staleLinkUnlink.json<{ error: { code: string } }>()).error.code
    ).toBe('account_mismatch');

    // Cross-account unlink (Alice's expected_email with Bob's cookie) is also rejected.
    const wrongAccountUnlink = await webPost(
      harness,
      '/api/unlink',
      {
        expected_email: 'guard-alice@example.com',
        expected_linked_at_ms: bobMeAfter.game.linked_at_ms
      },
      bob.cookie
    );
    expect(wrongAccountUnlink.status).toBe(409);
    expect(
      (await wrongAccountUnlink.json<{ error: { code: string } }>()).error.code
    ).toBe('account_mismatch');
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_accounts WHERE account_id = ?1 AND game_account_id = ?2`,
        bob.accountId,
        bobSdkId
      )
    ).toBe(1);
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_account_game_identities WHERE account_id = ?1 AND game_account_id = ?2`,
        bob.accountId,
        bobUuid
      )
    ).toBe(1);

    // Cross-account logout and delete reject without destroying Bob's session or account.
    const wrongAccountLogout = await webPost(
      harness,
      '/api/logout',
      { expected_email: 'guard-alice@example.com' },
      bob.cookie
    );
    expect(wrongAccountLogout.status).toBe(409);
    expect((await webGet(harness, '/api/me', bob.cookie)).status).toBe(200);

    const wrongAccountDelete = await webPost(
      harness,
      '/api/account/delete',
      {
        password: PASSWORD,
        expected_email: 'guard-alice@example.com'
      },
      bob.cookie
    );
    expect(wrongAccountDelete.status).toBe(409);
    expect((await webGet(harness, '/api/me', bob.cookie)).status).toBe(200);

    // Matching expected_email and current linked_at_ms unlinks cleanly.
    const matchingUnlink = await webPost(
      harness,
      '/api/unlink',
      {
        expected_email: 'guard-bob@example.com',
        expected_linked_at_ms: bobMeAfter.game.linked_at_ms
      },
      bob.cookie
    );
    expect(matchingUnlink.status).toBe(200);
    expect(
      await count(
        `SELECT COUNT(*) AS c FROM bpp_account_game_identities WHERE account_id = ?1`,
        bob.accountId
      )
    ).toBe(0);
    // Keep Alice's account untouched throughout.
    expect((await webGet(harness, '/api/me', alice.cookie)).status).toBe(200);
  });
});

describe('email challenge and session boundaries', () => {
  let email: string;
  beforeEach(() => {
    email = crypto.randomUUID() + '@example.com';
  });
  async function start(h: Harness) {
    expect((await webPost(h, '/api/register/start', { email })).status).toBe(
      200
    );
    return lastCode(h.sent);
  }
  const confirm = (h: Harness, code: string, path = '/api/register/confirm') =>
    webPost(h, path, { email, code, password: PASSWORD });
  async function rejected(response: Response) {
    expect(response.status).toBe(401);
    expect(await errorCode(response)).toBe('invalid_verification_code');
  }
  test('concurrent starts send once and resend opens at sixty seconds', async () => {
    const h = makeHarness();
    const now = Date.now();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(now);
    await Promise.all([start(h), start(h)]);
    clock.mockReturnValue(now + 59_999);
    await start(h);
    expect(h.sent).toHaveLength(1);
    clock.mockReturnValue(now + 60_000);
    await start(h);
    expect(h.sent).toHaveLength(2);
  });

  test('a competing reset taking the final hourly slot suppresses registration delivery', async () => {
    const h = makeHarness();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.now());
    for (let n = 0; n < 4; n++) {
      await start(h);
      clock.mockReturnValue(Date.now() + 61_000);
    }
    h.bindings.DB = interleavedDb(
      /INSERT INTO bpp_email_challenges/i,
      async () =>
        env.DB.prepare(`INSERT INTO bpp_email_challenges
        (challenge_id,purpose,email,code_hmac,attempts,created_at_ms,expires_at_ms)
        VALUES ('competing','reset',?1,?2,0,?3,?4)`)
          .bind(email, 'a'.repeat(64), Date.now(), Date.now() + 600_000)
          .run()
    );
    await start(h);
    expect(h.sent).toHaveLength(4);
    expect(
      await count(
        'SELECT COUNT(*) AS c FROM bpp_email_challenges WHERE email = ?1',
        email
      )
    ).toBe(5);
  });

  test.each([
    ['register', 'register'],
    ['password/reset', 'reset']
  ])(
    'limits %s confirmation before reserving an attempt',
    async (path, purpose) => {
      const limit = vi.fn(async () => ({ success: false }));
      const h = makeHarness({ LOGIN_EMAIL_RATE_LIMITER: { limit } });
      const code = await start(h);
      expect((await confirm(h, code, `/api/${path}/confirm`)).status).toBe(429);
      expect(limit).toHaveBeenCalledWith({
        key: `otp-confirm:${purpose}:${email}`
      });
      expect(
        await env.DB.prepare(
          'SELECT attempts FROM bpp_email_challenges WHERE email = ?1'
        )
          .bind(email)
          .first('attempts')
      ).toBe(0);
    }
  );

  test('the correct fifth attempt reserves the last slot and succeeds', async () => {
    const h = makeHarness();
    const code = await start(h);
    const wrong = code === '111111' ? '222222' : '111111';
    for (let n = 0; n < 4; n++) await rejected(await confirm(h, wrong));
    expect((await confirm(h, code)).status).toBe(200);
    expect(
      await env.DB.prepare(
        'SELECT attempts FROM bpp_email_challenges WHERE email = ?1'
      )
        .bind(email)
        .first('attempts')
    ).toBe(5);
  });

  test('concurrent confirmations compare at most five codes', async () => {
    const h = makeHarness();
    const code = await start(h);
    const wrong = code === '345678' ? '876543' : '345678';
    const compare = vi.spyOn(accountCrypto, 'hmacVerificationCode');
    const responses = await Promise.all(
      Array.from({ length: 8 }, () => confirm(h, wrong))
    );
    for (const response of responses) await rejected(response);
    expect(compare).toHaveBeenCalledTimes(5);
    await rejected(await confirm(h, code));
  });

  test('five failed attempts lock out even the correct code', async () => {
    const h = makeHarness();
    const code = await start(h);
    const wrong = code === '123456' ? '654321' : '123456';
    for (let i = 0; i < 5; i++) await rejected(await confirm(h, wrong));
    expect(
      await env.DB.prepare(
        'SELECT attempts FROM bpp_email_challenges WHERE email = ?1'
      )
        .bind(email)
        .first('attempts')
    ).toBe(5);
    await rejected(await confirm(h, code));
    expect(
      await env.DB.prepare(
        'SELECT COUNT(*) AS n FROM bpp_accounts WHERE email = ?1'
      )
        .bind(email)
        .first('n')
    ).toBe(0);
  });
  test('a real code expires after ten minutes', async () => {
    const h = makeHarness();
    const code = await start(h);
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 600_001);
    await rejected(await confirm(h, code));
    await rejected(await confirm(h, code === '123456' ? '654321' : '123456'));
    expect(
      await env.DB.prepare(
        'SELECT attempts, consumed_at_ms FROM bpp_email_challenges WHERE email = ?1'
      )
        .bind(email)
        .first()
    ).toEqual({ attempts: 0, consumed_at_ms: null });
  });
  test('an active session expires after thirty days', async () => {
    const h = makeHarness();
    const cookie = await register(h, email);
    expect((await webGet(h, '/api/me', cookie)).status).toBe(200);
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 30 * 86400000 + 1);
    const response = await webGet(h, '/api/me', cookie);
    expect(response.status).toBe(401);
    expect(await errorCode(response)).toBe('unauthorized');
  });
  test('reset cannot consume a registration challenge', async () => {
    const h = makeHarness();
    const code = await start(h);
    await rejected(await confirm(h, code, '/api/password/reset/confirm'));
    expect(
      await env.DB.prepare(
        'SELECT attempts, consumed_at_ms FROM bpp_email_challenges WHERE email = ?1'
      )
        .bind(email)
        .first()
    ).toEqual({ attempts: 0, consumed_at_ms: null });
    expect((await confirm(h, code)).status).toBe(200);
  });
  test('only the newest code can register', async () => {
    const h = makeHarness();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.now());
    vi.spyOn(accountCrypto, 'generateSixDigitCode')
      .mockReturnValueOnce('124567')
      .mockReturnValueOnce('853241');
    const first = await start(h);
    clock.mockReturnValue(Date.now() + 60_000);
    const second = await start(h);
    expect([first, second]).toEqual(['124567', '853241']);
    await rejected(await confirm(h, first));
    expect((await confirm(h, second)).status).toBe(200);
  });
  test('failed delivery removes the pending challenge', async () => {
    const h = makeHarness();
    const count = () =>
      env.DB.prepare(
        'SELECT COUNT(*) AS n FROM bpp_email_challenges WHERE email = ?1'
      )
        .bind(email)
        .first('n');
    let pending: unknown;
    const send = vi
      .spyOn(h.bindings.EMAIL!, 'send')
      .mockImplementation(async () => {
        pending = await count();
        throw new Error('delivery failed');
      });
    const response = await webPost(h, '/api/register/start', { email });
    expect(send).toHaveBeenCalledOnce();
    expect(pending).toBe(1);
    expect(response.status).toBe(503);
    expect(await count()).toBe(0);
  });
});

function oversizedStream(chunkBytes = 8192) {
  const cancel = vi.fn();
  const pull = vi.fn((controller: ReadableByteStreamController) => {
    controller.enqueue(new Uint8Array(chunkBytes));
    if (pull.mock.calls.length === 13) controller.close();
  });
  return {
    body: new ReadableStream({ type: 'bytes', pull, cancel }),
    pull,
    cancel
  };
}

test.each([true, false])(
  'stops oversized Mod JSON early (declared size %s)',
  async (declared) => {
    const { body, pull, cancel } = oversizedStream();
    const headers = new Headers({ 'Content-Type': 'application/json' });
    if (declared) headers.set('Content-Length', '106496');
    const response = await worker.fetch(
      new Request(MOD_ORIGIN + '/account/bind', {
        method: 'POST',
        headers,
        body
      }),
      makeHarness().bindings
    );
    expect(response.status).toBe(413);
    expect(await errorCode(response)).toBe('invalid_body');
    expect(cancel).toHaveBeenCalledOnce();
    expect(pull).toHaveBeenCalledTimes(declared ? 0 : 3);
  }
);

test('rejects unsafe header values before contacting Tempo', async () => {
  const harness = makeHarness();
  const cookie = await register(harness, 'header-test@example.com');
  const code = await newBindCode(harness, cookie);
  const fetchSpy = vi
    .spyOn(globalThis, 'fetch')
    .mockRejectedValue(new Error('unexpected request'));
  for (const [field, value] of [
    ['game_token', 'abc\r\n'],
    ['game_token', 'abc def'],
    ['platform', 'a\0b'],
    ['flavor', '测试']
  ]) {
    const response = await modPost(harness, '/account/bind', {
      ...bindBody(code, 'acct-headers'),
      [field]: value
    });
    expect(response.status).toBe(400);
    expect(await errorCode(response)).toBe('invalid_body');
  }
  expect(fetchSpy).not.toHaveBeenCalled();
});

test('cancels rejected and oversized Tempo responses', async () => {
  const harness = makeHarness();
  const code = await newBindCode(
    harness,
    await register(harness, 'response-limit@example.com')
  );
  for (const status of [403, 503, 200]) {
    const { body, cancel, pull } = oversizedStream(256 * 1024);
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      new Response(body, { status })
    );
    const res = await modPost(
      harness,
      '/account/bind',
      bindBody(code, 'acct-responses')
    );
    expect(await errorCode(res)).toBe(
      status === 403 ? 'game_token_rejected' : 'game_api_unavailable'
    );
    expect(cancel).toHaveBeenCalledOnce();
    expect(pull).toHaveBeenCalledTimes(status === 200 ? 9 : 0);
  }
});
