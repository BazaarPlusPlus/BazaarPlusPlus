import { createScheduledController, env } from 'cloudflare:test';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

import type { Env } from '../../src/env';
import worker from '../../src/index';
import {
  fromBase64Url,
  hashPassword,
  hmacBindCode,
  sha256Hex
} from '../../src/modules/account-crypto';
import { dispatchDueGhostNotifications } from '../../src/modules/apns-dispatcher';
import { enqueueGhostNotification } from '../../src/modules/ghost-push';
import { signGhostSessionToken } from '../../src/modules/ghost-session';
import {
  clearApnsJwtCache,
  decryptPushToken,
  encryptPushToken
} from '../../src/modules/push-crypto';
import { handleWebApiRequest } from '../../src/modules/web-account-api';
import { PUSH_DISPATCH_CRON } from '../../src/scheduled';
import { generateTestApnsKey } from '../fixtures/apns';

const ORIGIN = 'https://mod-api-v6.bazaarplusplus.com';
const SITE_ORIGIN = 'https://bazaarplusplus.com';
const NOW = 1_785_628_800_000;
const ZERO_UUID = '00000000-0000-0000-0000-000000000000';
const THIRTY_DAYS_MS = 30 * 24 * 60 * 60 * 1000;
const FIVE_DAYS_MS = 5 * 24 * 60 * 60 * 1000;
const FIFTEEN_MINUTES_MS = 15 * 60 * 1000;
const DAILY_PUSH_CAP = 3;

function baseEnv(overrides: Partial<Env> = {}): Env {
  return {
    ...env,
    ACCOUNT_RATE_LIMITER: { limit: async () => ({ success: true }) },
    PUSH_RATE_LIMITER: { limit: async () => ({ success: true }) },
    GHOST_INBOX_RATE_LIMITER: { limit: async () => ({ success: true }) },
    ...overrides
  };
}

function officialOk(id: string, userName = 'PlayerOne'): Response {
  return new Response(JSON.stringify({ id, userName }), {
    status: 200,
    headers: { 'Content-Type': 'application/json' }
  });
}

function sdkOfficialOk(id: string, username = 'SdkPlayer'): Response {
  return new Response(
    JSON.stringify({ id, player: { profile: { username } } }),
    {
      status: 200,
      headers: { 'Content-Type': 'application/json' }
    }
  );
}

function legacyClaim(accountId: string) {
  return {
    game_token: 'official-game-token',
    game_account_id: accountId,
    platform: 'Steam',
    flavor: 'Paid'
  };
}

function sdkClaim(accountId: string) {
  return {
    auth_provider: 'sdk' as const,
    game_token: 'sdk-game-token',
    game_account_id: accountId
  };
}

function jsonRequest(
  path: string,
  method: 'POST' | 'DELETE',
  body: unknown,
  headers: Record<string, string> = {}
): Request {
  return new Request(`${ORIGIN}${path}`, {
    method,
    headers: { 'Content-Type': 'application/json', ...headers },
    body: JSON.stringify(body)
  });
}

async function verifyEs256Jwt(
  token: string,
  publicKey: CryptoKey
): Promise<{
  header: Record<string, unknown>;
  claims: Record<string, unknown>;
}> {
  const [headerB64, claimsB64, sigB64] = token.split('.');
  expect(sigB64).toBeTruthy();
  const sig = fromBase64Url(sigB64);
  expect(sig).not.toBeNull();
  const valid = await crypto.subtle.verify(
    { name: 'ECDSA', hash: 'SHA-256' },
    publicKey,
    sig!,
    new TextEncoder().encode(`${headerB64}.${claimsB64}`)
  );
  expect(valid).toBe(true);
  const decode = (part: string) =>
    JSON.parse(new TextDecoder().decode(fromBase64Url(part)!)) as Record<
      string,
      unknown
    >;
  return { header: decode(headerB64), claims: decode(claimsB64) };
}

async function seedGhostBattle(options: {
  bundleId: string;
  runId: string;
  uploaderAccountId: string;
  opponentAccountId: string;
  battleId: string;
  recordedAtMs?: number;
  storedAtMs?: number;
}): Promise<void> {
  const recordedAtMs = options.recordedAtMs ?? NOW - 60_000;
  const storedAtMs = options.storedAtMs ?? NOW - 30_000;
  const objectKey = `bundles/2026-08-02/${options.bundleId}.bundle`;
  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO bundles (
         bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
         object_bytes, client_created_at_ms, stored_at_ms, available_at_ms, has_screenshot
       ) VALUES (?1, ?2, ?3, ?4, ?5, 100, ?6, ?7, ?7, 0)`
    ).bind(
      options.bundleId,
      options.runId,
      options.uploaderAccountId,
      objectKey,
      'a'.repeat(64),
      recordedAtMs,
      storedAtMs
    ),
    env.DB.prepare(
      `INSERT INTO ghost_battle_summaries (
         uploader_account_id, battle_id, bundle_id, opponent_account_id,
         recorded_at_ms, is_final_battle, day, hour, result, winner_combatant_id,
         player_display_name, player_hero_name, opponent_hero_name,
         player_rank, player_rating, opponent_level, opponent_prestige, opponent_victories,
         object_key
       ) VALUES (?1, ?2, ?3, ?4, ?5, 1, 10, 18, 'win', 'Player', 'Challenger', 'Vanessa', 'Pygmalien', 'Legend', 1500, 12, 8, 7, ?6)`
    ).bind(
      options.uploaderAccountId,
      options.battleId,
      options.bundleId,
      options.opponentAccountId,
      recordedAtMs,
      objectKey
    )
  ]);
}

async function sessionAuthHeader(accountId: string, nowMs = NOW) {
  const { sessionToken } = await signGhostSessionToken(
    env.ACCOUNT_CODE_SECRET!,
    accountId,
    nowMs
  );
  return { Authorization: `Bearer ${sessionToken}` };
}

beforeEach(() => {
  clearApnsJwtCache();
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
});

afterEach(() => {
  clearApnsJwtCache();
  vi.restoreAllMocks();
});

async function seedDispatch(count: number, privateKeyPem?: string) {
  const topic = 'com.bazaarplusplus.ios';
  const rows = await Promise.all(
    Array.from({ length: count }, async (_, i) => {
      const account = `dispatch-${i}`;
      const cipher = await encryptPushToken(
        env.PUSH_TOKEN_SECRET!,
        account,
        'sandbox',
        topic,
        (17 + i).toString(16).repeat(32)
      );
      return [
        env.DB.prepare(`INSERT INTO push_grants
        (account_id, token_hmac, token_cipher, registered_at_ms, generation, expires_at_ms)
        VALUES (?1, ?1, ?2, ?3, 'active', ?4)`).bind(
          account,
          cipher,
          NOW - 23000,
          NOW + FIVE_DAYS_MS
        ),
        env.DB.prepare(`INSERT INTO ghost_inbox
        (locator, receiver_account_id, grant_generation, uploader_account_id, battle_id,
         bundle_id, source, event_key, created_at_ms, expires_at_ms, delivery_state, due_at_ms)
        VALUES (?1, ?1, 'active', 'challenger', ?1, ?1, 'test', ?1, ?2, ?3, 'pending', ?4)`).bind(
          account,
          NOW - 19000,
          NOW + THIRTY_DAYS_MS,
          NOW + i
        )
      ];
    })
  );
  await env.DB.batch(rows.flat());
  return baseEnv({
    APNS_PUSH_ENABLED: 'true',
    APNS_TEAM_ID: 'TESTTEAM01',
    APNS_KEY_ID: 'KEY1234567',
    APNS_PRIVATE_KEY_P8:
      privateKeyPem ?? (await generateTestApnsKey()).privateKeyPem,
    APNS_TOPIC: topic,
    APNS_ENVIRONMENT: 'sandbox'
  });
}

describe('APNs dispatch', () => {
  afterEach(async () => {
    await env.DB.batch([
      env.DB.prepare(
        "DELETE FROM ghost_inbox WHERE receiver_account_id LIKE 'dispatch-%'"
      ),
      env.DB.prepare(
        "DELETE FROM push_grants WHERE account_id LIKE 'dispatch-%'"
      )
    ]);
  });

  test.each(['BadDeviceToken', 'DeviceTokenNotForTopic', 'Unregistered'])(
    'revokes the matching grant on APNs 400 %s',
    async (reason) => {
      const pushEnv = await seedDispatch(1);
      const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
      vi.spyOn(globalThis, 'fetch').mockResolvedValue(
        Response.json({ reason }, { status: 400 })
      );

      expect(await dispatchDueGhostNotifications(pushEnv, NOW)).toMatchObject({
        failed: 1
      });
      expect(
        await env.DB.prepare(
          `SELECT token_hmac, token_cipher, registration_version, delivery_state
           FROM push_grants JOIN ghost_inbox ON account_id = receiver_account_id`
        ).first()
      ).toEqual({
        token_hmac: null,
        token_cipher: null,
        registration_version: 2,
        delivery_state: 'failed'
      });
      expect(JSON.parse(String(log.mock.calls[0][0]))).toMatchObject({
        event: 'push.dispatch.unregistered',
        status: 400,
        reason,
        cleared_grant: true
      });
    }
  );

  test.each([
    ['BadDeviceToken', 'old timestamp'],
    ['DeviceTokenNotForTopic', 'renewal']
  ])('ignores a stale APNs 400 %s after %s', async (reason, stale) => {
    const pushEnv = await seedDispatch(1);
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    vi.spyOn(globalThis, 'fetch').mockImplementation(async () => {
      if (stale === 'renewal') {
        await env.DB.prepare(
          'UPDATE push_grants SET registration_version = 7'
        ).run();
      }
      const timestamp = stale === 'old timestamp' ? NOW - 24_000 : NOW;
      return Response.json({ reason, timestamp }, { status: 400 });
    });

    expect(await dispatchDueGhostNotifications(pushEnv, NOW)).toMatchObject({
      failed: 1
    });
    expect(
      await env.DB.prepare('SELECT token_cipher FROM push_grants').first(
        'token_cipher'
      )
    ).toBeTruthy();
    expect(JSON.parse(String(log.mock.calls[0][0]))).toMatchObject({
      event: 'push.dispatch.stale_unregistered',
      status: 400,
      reason,
      cleared_grant: false
    });
  });

  test.each(['PayloadTooLarge', 'BadExpirationDate'])(
    'keeps the grant on APNs 400 %s',
    async (reason) => {
      const pushEnv = await seedDispatch(1);
      vi.spyOn(globalThis, 'fetch').mockResolvedValue(
        Response.json({ reason }, { status: 400 })
      );
      expect(await dispatchDueGhostNotifications(pushEnv, NOW)).toMatchObject({
        failed: 1
      });
      expect(
        await env.DB.prepare('SELECT token_cipher FROM push_grants').first(
          'token_cipher'
        )
      ).toBeTruthy();
    }
  );

  test('cancels an oversized APNs error stream before trusting its token error', async () => {
    const pushEnv = await seedDispatch(1);
    const error = vi
      .spyOn(console, 'error')
      .mockImplementation(() => undefined);
    const cancel = vi.fn();
    const body = new ReadableStream(
      {
        start(controller) {
          controller.enqueue(
            new TextEncoder().encode(
              '{"reason":"BadDeviceToken"}'.padEnd(16_385)
            )
          );
        },
        pull(controller) {
          controller.close();
        },
        cancel
      },
      { highWaterMark: 0 }
    );
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(
      new Response(body, { status: 400 })
    );

    expect(await dispatchDueGhostNotifications(pushEnv, NOW)).toMatchObject({
      failed: 1
    });
    expect(cancel).toHaveBeenCalledOnce();
    expect(JSON.parse(String(error.mock.calls[0][0]))).toMatchObject({
      event: 'push.dispatch.rejected',
      reason: 'unknown',
      status: 400
    });
    expect(
      await env.DB.prepare('SELECT token_cipher FROM push_grants').first(
        'token_cipher'
      )
    ).toBeTruthy();
  });

  test('does not refund a 503 when the retry would hit expiration', async () => {
    const pushEnv = await seedDispatch(1);
    await env.DB.prepare('UPDATE ghost_inbox SET expires_at_ms = ?1')
      .bind(NOW + FIFTEEN_MINUTES_MS)
      .run();
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(
      new Response(null, { status: 503 })
    );

    expect(await dispatchDueGhostNotifications(pushEnv, NOW)).toMatchObject({
      failed: 1,
      retried: 0
    });
    expect(
      await env.DB.prepare('SELECT quota_used FROM push_grants').first(
        'quota_used'
      )
    ).toBe(1);
  });

  test.each([
    ["UPDATE ghost_inbox SET attempt_id = 'other'", 'sending', 1],
    ["UPDATE ghost_inbox SET delivery_state = 'skipped'", 'skipped', 1],
    [
      "UPDATE push_grants SET quota_day = '2026-08-03', quota_used = 2",
      'pending',
      2
    ]
  ] as const)(
    'respects changes during an APNs retry request: %s',
    async (change, state, used) => {
      const pushEnv = await seedDispatch(1);
      vi.spyOn(globalThis, 'fetch').mockImplementation(async () => {
        await env.DB.prepare(change).run();
        return new Response(null, { status: 429 });
      });

      await dispatchDueGhostNotifications(pushEnv, NOW);
      expect(
        await env.DB.prepare(`SELECT quota_used, delivery_state FROM push_grants
      JOIN ghost_inbox ON account_id = receiver_account_id`).first()
      ).toEqual({ quota_used: used, delivery_state: state });
    }
  );

  test('isolates a D1 retry failure, rolls back its refund and dispatches later items', async () => {
    const pushEnv = await seedDispatch(6);
    const error = vi
      .spyOn(console, 'error')
      .mockImplementation(() => undefined);
    const seq = await env.DB.prepare(
      "SELECT seq FROM ghost_inbox WHERE locator = 'dispatch-0'"
    ).first('seq');
    await env.DB.prepare(`CREATE TRIGGER fail_retry BEFORE UPDATE ON ghost_inbox
      WHEN NEW.locator = 'dispatch-0' AND NEW.delivery_state = 'pending'
      BEGIN SELECT RAISE(ABORT, 'injected retry failure'); END`).run();
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (_, init) =>
      new Headers(init?.headers).get('apns-collapse-id') === 'dispatch-0'
        ? new Response('invalid JSON', { status: 503 })
        : new Response(null)
    );
    try {
      expect(
        await dispatchDueGhostNotifications(pushEnv, NOW + 9, 60, () => NOW + 9)
      ).toMatchObject({ processed: 6, failed: 1, sent: 5, retried: 0 });
      expect(JSON.parse(String(error.mock.calls[0][0]))).toEqual({
        event: 'push.dispatch.item_error',
        seq,
        error_name: 'Error'
      });
      expect(
        await env.DB.prepare(`SELECT quota_used, delivery_state FROM push_grants
        JOIN ghost_inbox ON account_id = receiver_account_id WHERE seq = ?1`)
          .bind(seq)
          .first()
      ).toEqual({ quota_used: 1, delivery_state: 'sending' });
    } finally {
      await env.DB.prepare('DROP TRIGGER fail_retry').run();
    }
  });

  test('preserves a future due time when the claim clock trails the scheduled tick', async () => {
    const pushEnv = await seedDispatch(1);
    const result = await dispatchDueGhostNotifications(
      pushEnv,
      NOW + 37,
      60,
      () => NOW - 113
    );
    expect(result.deferred).toBe(1);
    expect(
      await env.DB.prepare(
        'SELECT due_at_ms, delivery_state FROM ghost_inbox'
      ).first()
    ).toEqual({ due_at_ms: NOW, delivery_state: 'pending' });
  });

  test('invalid provider key leaves every due row and quota untouched', async () => {
    const pushEnv = await seedDispatch(4, 'invalid-p8');
    const fetchSpy = vi
      .spyOn(globalThis, 'fetch')
      .mockRejectedValue(new Error('unexpected send'));
    const result = await dispatchDueGhostNotifications(
      pushEnv,
      NOW + 7,
      60,
      () => NOW + 9
    );
    const rows =
      await env.DB.prepare(`SELECT delivery_state, attempts, attempt_id, quota_used
      FROM ghost_inbox JOIN push_grants ON account_id = receiver_account_id`).all();
    expect(rows.results).toHaveLength(4);
    for (const row of rows.results) {
      expect(row).toEqual({
        delivery_state: 'pending',
        attempts: 0,
        attempt_id: null,
        quota_used: 0
      });
    }
    expect(result.processed).toBe(0);
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  test('signs once for concurrent sends and renews after a 403 on the next tick', async () => {
    const pushEnv = await seedDispatch(6);
    const sign = vi.spyOn(crypto.subtle, 'sign');
    const signatures = () =>
      sign.mock.calls.filter(([, key]) => key.algorithm.name === 'ECDSA');
    const headers: (string | null)[] = [];
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (_, init) => {
      headers.push(new Headers(init?.headers).get('authorization'));
      return headers.length === 1
        ? Response.json({ reason: 'InvalidProviderToken' }, { status: 403 })
        : new Response(null);
    });
    expect(
      await dispatchDueGhostNotifications(pushEnv, NOW + 4, 60, () => NOW + 4)
    ).toMatchObject({ sent: 4, failed: 1 });
    expect(signatures()).toHaveLength(1);
    expect(headers).toHaveLength(5);
    expect(headers[0]).toMatch(/^bearer /);
    expect(new Set(headers).size).toBe(1);
    expect(
      (
        await dispatchDueGhostNotifications(
          pushEnv,
          NOW + 60_000,
          60,
          () => NOW + 60_000
        )
      ).sent
    ).toBe(1);
    expect(signatures()).toHaveLength(2);
    expect(headers[5]).not.toBe(headers[0]);
  });

  test('accepts escaped PEM newlines and cancels the success response stream', async () => {
    const { privateKeyPem } = await generateTestApnsKey();
    const pushEnv = await seedDispatch(
      1,
      privateKeyPem.replaceAll('\n', '\\n')
    );
    const cancel = vi.fn();
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(
      new Response(new ReadableStream({ cancel }))
    );
    expect((await dispatchDueGhostNotifications(pushEnv, NOW)).sent).toBe(1);
    expect(cancel).toHaveBeenCalledOnce();
  });
});

describe('push token cryptography', () => {
  test('encrypts APNs tokens with AAD bound to account, environment, and topic', async () => {
    const token = 'ab'.repeat(32);
    const cipher = await encryptPushToken(
      env.PUSH_TOKEN_SECRET!,
      'acct-crypto-1',
      'sandbox',
      'com.bazaarplusplus.ios',
      token
    );
    expect(cipher).not.toContain(token);
    expect(
      await decryptPushToken(
        env.PUSH_TOKEN_SECRET!,
        'acct-crypto-1',
        'sandbox',
        'com.bazaarplusplus.ios',
        cipher
      )
    ).toBe(token);
    expect(
      await decryptPushToken(
        env.PUSH_TOKEN_SECRET!,
        'acct-crypto-other',
        'sandbox',
        'com.bazaarplusplus.ios',
        cipher
      )
    ).toBeNull();
    expect(
      await decryptPushToken(
        env.PUSH_TOKEN_SECRET!,
        'acct-crypto-1',
        'production',
        'com.bazaarplusplus.ios',
        cipher
      )
    ).toBeNull();
    expect(
      await decryptPushToken(
        env.PUSH_TOKEN_SECRET!,
        'acct-crypto-1',
        'sandbox',
        'com.other.app',
        cipher
      )
    ).toBeNull();
  });
});

describe('POST /push/register and DELETE /push/register', () => {
  test('registers, renews same installation, enforces single-device conflict, and replaces cleanly', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const revokeSecret = 'revoke-secret-0123456789abcdef0123456789';
    const revokeHash = await sha256Hex(revokeSecret);
    const rawToken1 = '11'.repeat(32);
    const rawToken2 = '22'.repeat(32);

    fetchSpy.mockResolvedValueOnce(officialOk('acct-push-reg'));
    const firstRes = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-push-reg'),
        installation_id: 'install-device-0001',
        apns_token: rawToken1.toUpperCase(),
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(firstRes.status).toBe(200);
    const first = await firstRes.json<{
      generation: string;
      expires_at_ms: number;
      registration_version: number;
    }>();
    expect(first.registration_version).toBe(1);
    expect(first.expires_at_ms).toBe(NOW + THIRTY_DAYS_MS);

    const storedRow = await env.DB.prepare(
      `SELECT token_cipher, token_hmac, generation, registration_version FROM push_grants WHERE account_id = 'acct-push-reg'`
    ).first<{
      token_cipher: string;
      token_hmac: string;
      generation: string;
      registration_version: number;
    }>();
    expect(storedRow?.token_cipher).toBeTruthy();
    expect(storedRow?.token_cipher).not.toContain(rawToken1);
    expect(storedRow?.generation).toBe(first.generation);

    // Enqueue a pending notification under generation 1.
    await seedGhostBattle({
      bundleId: '01J00000000000000000000101',
      runId: 'run-push-replace-1',
      uploaderAccountId: 'challenger-1',
      opponentAccountId: 'acct-push-reg',
      battleId: 'battle-push-replace-1'
    });
    const enq = await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-replace-1',
        uploaderAccountId: 'challenger-1',
        battleId: 'battle-push-replace-1',
        bundleId: '01J00000000000000000000101'
      },
      NOW
    );
    expect(enq).toMatchObject({ status: 'enqueued', deliveryState: 'pending' });

    // Renewing the same installation preserves generation and increments registration_version.
    fetchSpy.mockResolvedValueOnce(officialOk('acct-push-reg'));
    const renewRes = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-push-reg'),
        installation_id: 'install-device-0001',
        apns_token: rawToken2,
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(renewRes.status).toBe(200);
    const renewed = await renewRes.json<{
      generation: string;
      registration_version: number;
    }>();
    expect(renewed.generation).toBe(first.generation);
    expect(renewed.registration_version).toBe(2);

    // A second installation without replace: true is rejected with 409 push_device_conflict.
    fetchSpy.mockResolvedValueOnce(officialOk('acct-push-reg'));
    const conflictRes = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-push-reg'),
        installation_id: 'install-device-0002',
        apns_token: '33'.repeat(32),
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(conflictRes.status).toBe(409);
    expect(await conflictRes.json()).toMatchObject({
      error: { code: 'push_device_conflict', retryable: false }
    });

    // With replace: true, generation rotates and prior pending pushes are skipped.
    fetchSpy.mockResolvedValueOnce(officialOk('acct-push-reg'));
    const replaceRes = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-push-reg'),
        installation_id: 'install-device-0002',
        apns_token: '33'.repeat(32),
        revoke_hash: revokeHash,
        replace: true
      }),
      baseEnv()
    );
    expect(replaceRes.status).toBe(200);
    const replaced = await replaceRes.json<{
      generation: string;
      registration_version: number;
    }>();
    expect(replaced.generation).not.toBe(first.generation);
    expect(replaced.registration_version).toBe(3);

    const oldInbox = await env.DB.prepare(
      `SELECT delivery_state, due_at_ms FROM ghost_inbox WHERE event_key = 'ev-replace-1'`
    ).first<{ delivery_state: string; due_at_ms: number | null }>();
    expect(oldInbox).toEqual({ delivery_state: 'skipped', due_at_ms: null });
  });

  test('a losing concurrent replace does not skip pending notifications or overwrite the winning renewal', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const revokeHash = 'e'.repeat(64);
    fetchSpy.mockResolvedValueOnce(officialOk('acct-race-1'));
    const initRes = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-race-1'),
        installation_id: 'install-race-orig',
        apns_token: '81'.repeat(32),
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(initRes.status).toBe(200);
    const { generation } = await initRes.json<{ generation: string }>();

    await seedGhostBattle({
      bundleId: '01J00000000000000000000199',
      runId: 'run-race-1',
      uploaderAccountId: 'challenger-race',
      opponentAccountId: 'acct-race-1',
      battleId: 'battle-race-1'
    });
    const enq = await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-race-1',
        uploaderAccountId: 'challenger-race',
        battleId: 'battle-race-1',
        bundleId: '01J00000000000000000000199'
      },
      NOW
    );
    expect(enq).toMatchObject({ status: 'enqueued', deliveryState: 'pending' });

    // Interleave a winning same-installation renewal (version 1 -> 2, same generation)
    // right before the replace request commits its D1 batch.
    const origBatch = env.DB.batch.bind(env.DB);
    let interleaved = false;
    const racingDb = new Proxy(env.DB, {
      get(target, prop, receiver) {
        if (prop === 'batch') {
          return async <T>(statements: D1PreparedStatement[]) => {
            if (!interleaved) {
              interleaved = true;
              await env.DB.prepare(
                `UPDATE push_grants
                 SET registration_version = 2, token_hmac = 'renewed-hmac', token_cipher = 'renewed-cipher'
                 WHERE account_id = 'acct-race-1'`
              ).run();
            }
            return origBatch<T>(statements);
          };
        }
        const value = Reflect.get(target, prop, receiver);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });

    fetchSpy.mockResolvedValueOnce(officialOk('acct-race-1'));
    const lostReplace = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-race-1'),
        installation_id: 'install-race-other',
        apns_token: '82'.repeat(32),
        revoke_hash: revokeHash,
        replace: true
      }),
      baseEnv({ DB: racingDb })
    );
    expect(lostReplace.status).toBe(409);

    const grantAfter = await env.DB.prepare(
      `SELECT installation_id, registration_version, generation, token_cipher
       FROM push_grants WHERE account_id = 'acct-race-1'`
    ).first<{
      installation_id: string;
      registration_version: number;
      generation: string;
      token_cipher: string;
    }>();
    expect(grantAfter).toEqual({
      installation_id: 'install-race-orig',
      registration_version: 2,
      generation,
      token_cipher: 'renewed-cipher'
    });

    const inboxAfter = await env.DB.prepare(
      `SELECT delivery_state, due_at_ms FROM ghost_inbox WHERE event_key = 'ev-race-1'`
    ).first<{ delivery_state: string; due_at_ms: number | null }>();
    expect(inboxAfter).toEqual({ delivery_state: 'pending', due_at_ms: NOW });
  });

  test('rejects active cross-account collision and reclaims expired cross-account collision', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const revokeHash = 'f'.repeat(64);
    const sharedToken = '44'.repeat(32);

    fetchSpy.mockResolvedValueOnce(sdkOfficialOk('100001'));
    const regA = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...sdkClaim('100001'),
        installation_id: 'install-shared-device',
        apns_token: sharedToken,
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(regA.status).toBe(200);

    // Active collision on another account fails with 409.
    fetchSpy.mockResolvedValueOnce(sdkOfficialOk('100002'));
    const regBConflict = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...sdkClaim('100002'),
        installation_id: 'install-shared-device',
        apns_token: '55'.repeat(32),
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(regBConflict.status).toBe(409);
    expect(await regBConflict.json()).toMatchObject({
      error: { code: 'push_device_conflict' }
    });

    // Expire account A's grant; account B can now claim the installation & token.
    await env.DB.prepare(
      `UPDATE push_grants SET expires_at_ms = ?1, quota_day = '2026-08-02', quota_used = 2 WHERE account_id = '100001'`
    )
      .bind(NOW - 1)
      .run();

    fetchSpy.mockResolvedValueOnce(sdkOfficialOk('100002'));
    const regBOk = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...sdkClaim('100002'),
        installation_id: 'install-shared-device',
        apns_token: sharedToken,
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(regBOk.status).toBe(200);

    const oldRow = await env.DB.prepare(
      `SELECT installation_id, token_hmac, token_cipher, quota_used FROM push_grants WHERE account_id = '100001'`
    ).first<{
      installation_id: string | null;
      token_hmac: string | null;
      token_cipher: string | null;
      quota_used: number;
    }>();
    expect(oldRow).toEqual({
      installation_id: null,
      token_hmac: null,
      token_cipher: null,
      quota_used: 2
    });
  });

  test('revokes via device secret or game claim idempotently while preserving same-day quota', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const revokeSecret = 'my-device-revoke-secret-0123456789abcdef';
    const revokeHash = await sha256Hex(revokeSecret);

    fetchSpy.mockResolvedValueOnce(officialOk('acct-revoke-1'));
    const regRes = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-revoke-1'),
        installation_id: 'install-revoke-0001',
        apns_token: '66'.repeat(32),
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    const { generation } = await regRes.json<{ generation: string }>();

    // Simulate 2 pushes already used today.
    const today = new Date(NOW).toISOString().slice(0, 10);
    await env.DB.prepare(
      `UPDATE push_grants SET quota_day = ?1, quota_used = 2, last_sent_at_ms = ?2 WHERE account_id = 'acct-revoke-1'`
    )
      .bind(today, NOW - 5_000)
      .run();

    // Wrong secret returns idempotent 204 without revoking the active grant.
    const wrongRes = await worker.fetch(
      jsonRequest('/push/register', 'DELETE', {
        installation_id: 'install-revoke-0001',
        generation,
        revoke_secret: 'wrong-secret-0123456789abcdef0123456789'
      }),
      baseEnv()
    );
    expect(wrongRes.status).toBe(204);
    expect(wrongRes.headers.get('cache-control')).toBe('no-store');
    expect(wrongRes.headers.get('X-Content-Type-Options')).toBe('nosniff');
    expect(wrongRes.headers.get('Referrer-Policy')).toBe('no-referrer');
    expect(wrongRes.headers.get('x-request-id')).toBeTruthy();

    const stillActive = await env.DB.prepare(
      `SELECT token_cipher FROM push_grants WHERE account_id = 'acct-revoke-1'`
    ).first<{ token_cipher: string | null }>();
    expect(stillActive?.token_cipher).not.toBeNull();

    // Correct device secret revokes token fields and preserves quota_used.
    const delRes = await worker.fetch(
      jsonRequest('/push/register', 'DELETE', {
        installation_id: 'install-revoke-0001',
        generation,
        revoke_secret: revokeSecret
      }),
      baseEnv()
    );
    expect(delRes.status).toBe(204);

    const revokedRow = await env.DB.prepare(
      `SELECT installation_id, token_cipher, generation, quota_day, quota_used, last_sent_at_ms
       FROM push_grants WHERE account_id = 'acct-revoke-1'`
    ).first<{
      installation_id: string | null;
      token_cipher: string | null;
      generation: string;
      quota_day: string;
      quota_used: number;
      last_sent_at_ms: number;
    }>();
    expect(revokedRow?.installation_id).toBeNull();
    expect(revokedRow?.token_cipher).toBeNull();
    expect(revokedRow?.generation).not.toBe(generation);
    expect(revokedRow?.quota_day).toBe(today);
    expect(revokedRow?.quota_used).toBe(2);

    // Re-registering the same day still preserves quota_used = 2.
    fetchSpy.mockResolvedValueOnce(officialOk('acct-revoke-1'));
    const reregRes = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-revoke-1'),
        installation_id: 'install-revoke-0001',
        apns_token: '77'.repeat(32),
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(reregRes.status).toBe(200);
    const afterRereg = await env.DB.prepare(
      `SELECT quota_used FROM push_grants WHERE account_id = 'acct-revoke-1'`
    ).first<{ quota_used: number }>();
    expect(afterRereg?.quota_used).toBe(2);

    // Game-claim revoke also works.
    fetchSpy.mockResolvedValueOnce(officialOk('acct-revoke-1'));
    const claimDel = await worker.fetch(
      jsonRequest('/push/register', 'DELETE', legacyClaim('acct-revoke-1')),
      baseEnv()
    );
    expect(claimDel.status).toBe(204);
    const afterClaimDel = await env.DB.prepare(
      `SELECT token_cipher FROM push_grants WHERE account_id = 'acct-revoke-1'`
    ).first<{ token_cipher: string | null }>();
    expect(afterClaimDel?.token_cipher).toBeNull();

    // Rejects mixing device-secret and game-claim fields.
    const mixedDel = await worker.fetch(
      jsonRequest('/push/register', 'DELETE', {
        ...legacyClaim('acct-revoke-1'),
        installation_id: 'install-revoke-0001',
        generation,
        revoke_secret: revokeSecret
      }),
      baseEnv()
    );
    expect(mixedDel.status).toBe(400);
  });

  test('rejects zero UUID, malformed APNs tokens, and missing push secret', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    fetchSpy.mockResolvedValueOnce(officialOk(ZERO_UUID));
    const zeroRes = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim(ZERO_UUID),
        installation_id: 'install-zero-uuid-1',
        apns_token: 'a'.repeat(64),
        revoke_hash: 'b'.repeat(64)
      }),
      baseEnv()
    );
    expect(zeroRes.status).toBe(400);

    const oddToken = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-bad-tok'),
        installation_id: 'install-bad-token-1',
        apns_token: 'a'.repeat(65),
        revoke_hash: 'b'.repeat(64)
      }),
      baseEnv()
    );
    expect(oddToken.status).toBe(400);

    const noSecret = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-no-secret'),
        installation_id: 'install-no-secret-1',
        apns_token: 'a'.repeat(64),
        revoke_hash: 'b'.repeat(64)
      }),
      baseEnv({ PUSH_TOKEN_SECRET: undefined })
    );
    expect(noSecret.status).toBe(500);
  });
});

describe('enqueueGhostNotification, GET /ghost-battles/inbox, and POST /ghost-battles/resolve', () => {
  test('enforces enqueue guards and supports cross-platform inbox + single-battle resolve without signing on inbox read', async () => {
    // Rejects zero uploader and self-battle.
    await seedGhostBattle({
      bundleId: '01J00000000000000000000201',
      runId: 'run-zero-up',
      uploaderAccountId: ZERO_UUID,
      opponentAccountId: 'acct-inbox-1',
      battleId: 'battle-zero-up'
    });
    expect(
      await enqueueGhostNotification(
        env.DB,
        {
          source: 'test',
          eventKey: 'ev-zero-up',
          uploaderAccountId: ZERO_UUID,
          battleId: 'battle-zero-up',
          bundleId: '01J00000000000000000000201'
        },
        NOW
      )
    ).toEqual({ status: 'rejected', reason: 'zero_uploader' });

    await seedGhostBattle({
      bundleId: '01J00000000000000000000202',
      runId: 'run-self',
      uploaderAccountId: 'acct-inbox-1',
      opponentAccountId: 'acct-inbox-1',
      battleId: 'battle-self'
    });
    expect(
      await enqueueGhostNotification(
        env.DB,
        {
          source: 'test',
          eventKey: 'ev-self',
          uploaderAccountId: 'acct-inbox-1',
          battleId: 'battle-self',
          bundleId: '01J00000000000000000000202'
        },
        NOW
      )
    ).toEqual({ status: 'rejected', reason: 'self_battle' });

    // Seed two battles with the SAME battle_id from DIFFERENT uploaders.
    await seedGhostBattle({
      bundleId: '01J00000000000000000000203',
      runId: 'run-inbox-a',
      uploaderAccountId: 'uploader-a',
      opponentAccountId: 'acct-inbox-1',
      battleId: 'shared-battle-id',
      recordedAtMs: NOW - 10_000,
      storedAtMs: NOW - 5_000
    });
    await seedGhostBattle({
      bundleId: '01J00000000000000000000204',
      runId: 'run-inbox-b',
      uploaderAccountId: 'uploader-b',
      opponentAccountId: 'acct-inbox-1',
      battleId: 'shared-battle-id',
      recordedAtMs: NOW - (FIVE_DAYS_MS - 120_000),
      storedAtMs: NOW - 5_000
    });
    await seedGhostBattle({
      bundleId: '01J00000000000000000000205',
      runId: 'run-inbox-subsec',
      uploaderAccountId: 'uploader-c',
      opponentAccountId: 'acct-inbox-1',
      battleId: 'subsec-battle-id',
      recordedAtMs: NOW - (FIVE_DAYS_MS - 300),
      storedAtMs: NOW - 5_000
    });

    // Neither requires a push_grants row (cross-platform Desktop Mod inbox).
    const firstEnq = await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-inbox-a',
        uploaderAccountId: 'uploader-a',
        battleId: 'shared-battle-id',
        bundleId: '01J00000000000000000000203'
      },
      NOW
    );
    expect(firstEnq).toMatchObject({
      status: 'enqueued',
      deliveryState: 'none'
    });
    // Duplicate battle returns duplicate even with a different eventKey.
    expect(
      await enqueueGhostNotification(
        env.DB,
        {
          source: 'test',
          eventKey: 'ev-inbox-a-dup',
          uploaderAccountId: 'uploader-a',
          battleId: 'shared-battle-id',
          bundleId: '01J00000000000000000000203'
        },
        NOW
      )
    ).toEqual({ status: 'duplicate' });

    const secondEnq = await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-inbox-b',
        uploaderAccountId: 'uploader-b',
        battleId: 'shared-battle-id',
        bundleId: '01J00000000000000000000204'
      },
      NOW
    );
    expect(secondEnq).toMatchObject({
      status: 'enqueued',
      deliveryState: 'none'
    });

    // Unauthenticated inbox/resolve fail with 401 even under GHOST_AUTH_MODE=optional.
    expect(
      (
        await worker.fetch(
          new Request(`${ORIGIN}/ghost-battles/inbox`),
          baseEnv({ GHOST_AUTH_MODE: 'optional' })
        )
      ).status
    ).toBe(401);
    expect(
      (
        await worker.fetch(
          jsonRequest('/ghost-battles/resolve', 'POST', {
            id: firstEnq.status === 'enqueued' ? firstEnq.locator : ''
          }),
          baseEnv({ GHOST_AUTH_MODE: 'optional' })
        )
      ).status
    ).toBe(401);

    const authHeaders = await sessionAuthHeader('acct-inbox-1');

    // Page 1 with limit=1; verify zero R2 presigning by removing R2 credentials.
    const page1Res = await worker.fetch(
      new Request(`${ORIGIN}/ghost-battles/inbox?limit=1`, {
        headers: authHeaders
      }),
      baseEnv({
        R2_PRESIGN_ACCESS_KEY_ID: '',
        R2_PRESIGN_SECRET_ACCESS_KEY: ''
      })
    );
    expect(page1Res.status).toBe(200);
    const page1 = await page1Res.json<{
      items: Array<{
        id: string;
        created_at_ms: number;
        expires_at_ms: number;
      }>;
      next_cursor: string | null;
      has_more: boolean;
    }>();
    expect(page1.items).toHaveLength(1);
    expect(page1.has_more).toBe(true);
    expect(page1.next_cursor).toBeTruthy();

    // Cursor belongs to acct-inbox-1; another account gets 409 account_mismatch.
    const otherAuth = await sessionAuthHeader('acct-other');
    const foreignCursorRes = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox?after=${encodeURIComponent(page1.next_cursor!)}`,
        { headers: otherAuth }
      ),
      baseEnv()
    );
    expect(foreignCursorRes.status).toBe(409);
    expect(await foreignCursorRes.json()).toMatchObject({
      error: { code: 'account_mismatch' }
    });

    // Page 2 resumes cleanly, and page 3 returns empty while preserving next_cursor.
    const page2Res = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox?after=${encodeURIComponent(page1.next_cursor!)}&limit=10`,
        { headers: authHeaders }
      ),
      baseEnv()
    );
    const page2 = await page2Res.json<{
      items: Array<{ id: string }>;
      next_cursor: string | null;
      has_more: boolean;
    }>();
    expect(page2.items).toHaveLength(1);
    expect(page2.has_more).toBe(false);

    const page3Res = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox?after=${encodeURIComponent(page2.next_cursor!)}`,
        { headers: authHeaders }
      ),
      baseEnv()
    );
    const page3 = await page3Res.json<{
      items: unknown[];
      next_cursor: string | null;
      has_more: boolean;
    }>();
    expect(page3).toEqual({
      items: [],
      next_cursor: page2.next_cursor,
      has_more: false
    });

    // Resolve page 1 locator -> uploader-a, standard 900s presigned TTL.
    const resolve1Res = await worker.fetch(
      jsonRequest(
        '/ghost-battles/resolve',
        'POST',
        { id: page1.items[0].id },
        authHeaders
      ),
      baseEnv()
    );
    expect(resolve1Res.status).toBe(200);
    const resolve1 = await resolve1Res.json<{
      battle: {
        bundle_id: string;
        player: { account_id: string };
        download_url: string;
        download_expires_at_ms: number;
      };
    }>();
    expect(resolve1.battle.player.account_id).toBe('uploader-a');
    expect(resolve1.battle.bundle_id).toBe('01J00000000000000000000203');
    expect(resolve1.battle.download_expires_at_ms).toBe(NOW + 900_000);

    // Resolve page 2 locator -> uploader-b, TTL clamped to remaining ~120s window.
    const resolve2Res = await worker.fetch(
      jsonRequest(
        '/ghost-battles/resolve',
        'POST',
        { id: page2.items[0].id },
        authHeaders
      ),
      baseEnv()
    );
    expect(resolve2Res.status).toBe(200);
    const resolve2 = await resolve2Res.json<{
      battle: {
        player: { account_id: string };
        download_expires_at_ms: number;
      };
    }>();
    expect(resolve2.battle.player.account_id).toBe('uploader-b');
    expect(resolve2.battle.download_expires_at_ms).toBe(NOW + 120_000);

    // Composite mode distinguishes uploader-a vs uploader-b for identical battle_id.
    const compositeRes = await worker.fetch(
      jsonRequest(
        '/ghost-battles/resolve',
        'POST',
        {
          uploader_account_id: 'uploader-b',
          battle_id: 'shared-battle-id',
          bundle_id: '01J00000000000000000000204'
        },
        authHeaders
      ),
      baseEnv()
    );
    expect(compositeRes.status).toBe(200);
    expect(
      (await compositeRes.json<{ battle: { bundle_id: string } }>()).battle
        .bundle_id
    ).toBe('01J00000000000000000000204');

    // Wrong owner, mismatched bundle_id, sub-second remaining lifetime, and unknown locator return 404.
    for (const [body, headers] of [
      [{ id: page1.items[0].id }, otherAuth],
      [{ id: 'A'.repeat(22) }, authHeaders],
      [
        {
          uploader_account_id: 'uploader-a',
          battle_id: 'shared-battle-id',
          bundle_id: '01J00000000000000000000204'
        },
        authHeaders
      ],
      [
        {
          uploader_account_id: 'uploader-c',
          battle_id: 'subsec-battle-id',
          bundle_id: '01J00000000000000000000205'
        },
        authHeaders
      ]
    ] as const) {
      const denied = await worker.fetch(
        jsonRequest('/ghost-battles/resolve', 'POST', body, headers),
        baseEnv()
      );
      expect(denied.status).toBe(404);
      expect(await denied.json()).toMatchObject({
        error: { code: 'not_found' }
      });
    }
  });
});

describe('APNs dispatcher and scheduled push cron', () => {
  test('signs valid ES256 JWT, sends generic payload, enforces cooldown & daily quota, and handles 410/429/transport errors', async () => {
    const { privateKeyPem, publicKey } = await generateTestApnsKey();
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const logSpy = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const errSpy = vi
      .spyOn(console, 'error')
      .mockImplementation(() => undefined);

    const pushEnv = baseEnv({
      PUSH_TOKEN_SECRET: 'test-push-token-secret-with-newline\n',
      APNS_PUSH_ENABLED: 'true',
      APNS_TEAM_ID: 'TESTTEAM01',
      APNS_KEY_ID: 'KEY1234567',
      APNS_PRIVATE_KEY_P8: privateKeyPem,
      APNS_TOPIC: 'com.bazaarplusplus.ios',
      APNS_ENVIRONMENT: 'sandbox'
    });

    const rawDeviceToken = 'de'.repeat(32);
    const revokeSecret = 'apns-revoke-secret-0123456789abcdef012345';
    fetchSpy.mockResolvedValueOnce(officialOk('acct-apns-1'));
    const reg = await worker.fetch(
      jsonRequest('/push/register', 'POST', {
        ...legacyClaim('acct-apns-1'),
        installation_id: 'install-apns-0001',
        apns_token: rawDeviceToken,
        revoke_hash: await sha256Hex(revokeSecret)
      }),
      pushEnv
    );
    expect(reg.status).toBe(200);

    // Seed 4 battles for acct-apns-1 to test cooldown + 3/day quota.
    const locators: string[] = [];
    for (let i = 1; i <= DAILY_PUSH_CAP + 1; i += 1) {
      const bundleId = `01J0000000000000000000030${i}`;
      await seedGhostBattle({
        bundleId,
        runId: `run-apns-${i}`,
        uploaderAccountId: `challenger-apns-${i}`,
        opponentAccountId: 'acct-apns-1',
        battleId: `battle-apns-${i}`
      });
      const res = await enqueueGhostNotification(
        env.DB,
        {
          source: 'test',
          eventKey: `ev-apns-${i}`,
          uploaderAccountId: `challenger-apns-${i}`,
          battleId: `battle-apns-${i}`,
          bundleId
        },
        NOW
      );
      expect(res.status).toBe('enqueued');
      if (res.status === 'enqueued') locators.push(res.locator);
    }

    // Batch 1 at NOW: 1 sent (with trailing-newline secret normalized cleanly), 3 deferred.
    fetchSpy.mockResolvedValueOnce(new Response(null, { status: 200 }));
    await worker.scheduled(
      createScheduledController({
        cron: PUSH_DISPATCH_CRON,
        scheduledTime: NOW
      }),
      pushEnv
    );
    expect(fetchSpy).toHaveBeenCalledTimes(2); // 1 official verify + 1 APNs send

    const [apnsUrl, apnsInit] = fetchSpy.mock.calls[1];
    expect(apnsUrl).toBe(
      `https://api.sandbox.push.apple.com/3/device/${rawDeviceToken}`
    );
    const headers = new Headers(apnsInit?.headers);
    expect(headers.get('apns-topic')).toBe('com.bazaarplusplus.ios');
    expect(headers.get('apns-push-type')).toBe('alert');
    expect(headers.get('apns-priority')).toBe('10');
    expect(headers.get('apns-collapse-id')).toBe(locators[0]);

    const firstJwt = headers.get('authorization')!.replace(/^bearer /i, '');
    const verified = await verifyEs256Jwt(firstJwt, publicKey);
    expect(verified.header).toEqual({ alg: 'ES256', kid: 'KEY1234567' });
    expect(verified.claims).toEqual({
      iss: 'TESTTEAM01',
      iat: Math.floor(NOW / 1000)
    });
    expect(JSON.parse(apnsInit?.body as string)).toEqual({
      aps: {
        alert: {
          'title-loc-key': 'New Ghost Battle',
          'loc-key': 'A player faced your ghost board. Tap to watch the replay.'
        }
      },
      v: 1,
      id: locators[0]
    });

    // Batch 2 at NOW + 15m: sends 2nd item reusing cached JWT, defers remaining 2.
    const t2 = NOW + FIFTEEN_MINUTES_MS;
    fetchSpy.mockResolvedValueOnce(new Response(null, { status: 200 }));
    const s2 = await dispatchDueGhostNotifications(pushEnv, t2, 60, () => t2);
    expect(s2).toMatchObject({ sent: 1, deferred: 2 });
    const secondJwt = new Headers(fetchSpy.mock.calls[2][1]?.headers)
      .get('authorization')!
      .replace(/^bearer /i, '');
    expect(secondJwt).toBe(firstJwt);

    // Batch 3 at NOW + 30m: sends 3rd (hits daily cap 3), skips 4th!
    const t3 = NOW + 2 * FIFTEEN_MINUTES_MS;
    fetchSpy.mockResolvedValueOnce(new Response(null, { status: 200 }));
    const s3 = await dispatchDueGhostNotifications(pushEnv, t3, 60, () => t3);
    expect(s3).toMatchObject({ sent: 1, skipped: 1 });

    // Day +1: retry both the first and last available daily slots.
    const day1 = NOW + 24 * 60 * 60 * 1000;
    const tick = (n: number) => day1 + n * FIFTEEN_MINUTES_MS;
    const dispatchAt = (n: number) =>
      dispatchDueGhostNotifications(pushEnv, tick(n), 60, () => tick(n));
    const quota = () =>
      env.DB.prepare(
        "SELECT quota_used, last_sent_at_ms FROM push_grants WHERE account_id = 'acct-apns-1'"
      ).first();
    async function enqueueAt(n: number) {
      const bundleId = `01J0000000000000000000032${n}`;
      const uploaderAccountId = `challenger-retry-${n}`;
      const battleId = `battle-retry-${n}`;
      await seedGhostBattle({
        bundleId,
        runId: `run-retry-${n}`,
        uploaderAccountId,
        opponentAccountId: 'acct-apns-1',
        battleId,
        recordedAtMs: tick(n) - 10_000,
        storedAtMs: tick(n) - 5_000
      });
      await enqueueGhostNotification(
        env.DB,
        {
          source: 'test',
          eventKey: `ev-retry-${n}`,
          uploaderAccountId,
          battleId,
          bundleId
        },
        tick(n)
      );
    }
    await enqueueAt(0);
    fetchSpy.mockResolvedValueOnce(
      new Response('invalid JSON', { status: 503 })
    );
    expect(await dispatchAt(0)).toMatchObject({ retried: 1 });
    expect(await quota()).toEqual({ quota_used: 0, last_sent_at_ms: day1 });
    expect(
      logSpy.mock.calls.map(([line]) => JSON.parse(String(line)))
    ).toContainEqual(
      expect.objectContaining({
        event: 'push.dispatch.retry_scheduled',
        status: 503,
        reason: 'unknown'
      })
    );
    fetchSpy.mockResolvedValueOnce(new Response(null));
    expect(await dispatchAt(1)).toMatchObject({ sent: 1 });
    expect(await quota()).toEqual({ quota_used: 1, last_sent_at_ms: tick(1) });

    await enqueueAt(2);
    fetchSpy.mockResolvedValueOnce(new Response(null));
    expect(await dispatchAt(2)).toMatchObject({ sent: 1 });

    await enqueueAt(3);
    fetchSpy.mockResolvedValueOnce(
      Response.json({ reason: 'TooManyRequests' }, { status: 429 })
    );
    expect(await dispatchAt(3)).toMatchObject({ retried: 1 });
    expect(await quota()).toEqual({ quota_used: 2, last_sent_at_ms: tick(3) });
    fetchSpy.mockResolvedValueOnce(new Response(null));
    expect(await dispatchAt(4)).toMatchObject({ sent: 1 });
    expect(await quota()).toEqual({ quota_used: 3, last_sent_at_ms: tick(4) });

    await enqueueAt(5);
    const callsAtCap = fetchSpy.mock.calls.length;
    expect(await dispatchAt(5)).toMatchObject({ skipped: 1, sent: 0 });
    expect(fetchSpy).toHaveBeenCalledTimes(callsAtCap);

    // Day +2: test first-attempt transport error (no resend!) and consecutive 503 exhaustion.
    const day2 = NOW + 2 * 24 * 60 * 60 * 1000;
    await seedGhostBattle({
      bundleId: '01J00000000000000000000314',
      runId: 'run-apns-net1',
      uploaderAccountId: 'challenger-net1',
      opponentAccountId: 'acct-apns-1',
      battleId: 'battle-apns-net1',
      recordedAtMs: day2 - 10_000,
      storedAtMs: day2 - 5_000
    });
    await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-apns-net1',
        uploaderAccountId: 'challenger-net1',
        battleId: 'battle-apns-net1',
        bundleId: '01J00000000000000000000314'
      },
      day2
    );
    fetchSpy.mockRejectedValueOnce(new TypeError('network timeout'));
    expect(
      await dispatchDueGhostNotifications(pushEnv, day2, 60, () => day2)
    ).toMatchObject({ failed: 1, retried: 0 });
    expect(
      await env.DB.prepare(
        `SELECT delivery_state, due_at_ms, attempts FROM ghost_inbox WHERE event_key = 'ev-apns-net1'`
      ).first()
    ).toEqual({ delivery_state: 'failed', due_at_ms: null, attempts: 1 });

    expect(await quota()).toEqual({ quota_used: 1, last_sent_at_ms: day2 });

    // Consecutive 503 fails on attempt 2.
    const day2b = day2 + FIFTEEN_MINUTES_MS;
    await seedGhostBattle({
      bundleId: '01J00000000000000000000315',
      runId: 'run-apns-503x2',
      uploaderAccountId: 'challenger-503x2',
      opponentAccountId: 'acct-apns-1',
      battleId: 'battle-apns-503x2',
      recordedAtMs: day2b - 10_000,
      storedAtMs: day2b - 5_000
    });
    await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-apns-503x2',
        uploaderAccountId: 'challenger-503x2',
        battleId: 'battle-apns-503x2',
        bundleId: '01J00000000000000000000315'
      },
      day2b
    );
    fetchSpy.mockResolvedValueOnce(
      new Response(JSON.stringify({ reason: 'InternalServerError' }), {
        status: 503
      })
    );
    expect(
      await dispatchDueGhostNotifications(pushEnv, day2b, 60, () => day2b)
    ).toMatchObject({ retried: 1 });
    const day2bRetry = day2b + FIFTEEN_MINUTES_MS;
    fetchSpy.mockResolvedValueOnce(
      new Response(JSON.stringify({ reason: 'InternalServerError' }), {
        status: 503
      })
    );
    expect(
      await dispatchDueGhostNotifications(
        pushEnv,
        day2bRetry,
        60,
        () => day2bRetry
      )
    ).toMatchObject({ failed: 1 });
    expect(
      await env.DB.prepare(
        `SELECT delivery_state, due_at_ms, attempts FROM ghost_inbox WHERE event_key = 'ev-apns-503x2'`
      ).first()
    ).toEqual({ delivery_state: 'failed', due_at_ms: null, attempts: 2 });

    expect(await quota()).toEqual({
      quota_used: 2,
      last_sent_at_ms: day2bRetry
    });

    // Day +3: live clock catches an item that expired after scheduledTime before claim.
    const day3 = NOW + 3 * 24 * 60 * 60 * 1000;
    await seedGhostBattle({
      bundleId: '01J00000000000000000000316',
      runId: 'run-apns-expired-clock',
      uploaderAccountId: 'challenger-exp-clk',
      opponentAccountId: 'acct-apns-1',
      battleId: 'battle-apns-expired-clock',
      recordedAtMs: day3 - (FIVE_DAYS_MS - 10_000),
      storedAtMs: day3 - 5_000
    });
    await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-apns-exp-clk',
        uploaderAccountId: 'challenger-exp-clk',
        battleId: 'battle-apns-expired-clock',
        bundleId: '01J00000000000000000000316'
      },
      day3
    );
    const callsBeforeClock = fetchSpy.mock.calls.length;
    expect(
      await dispatchDueGhostNotifications(
        pushEnv,
        day3,
        60,
        () => day3 + 20_000
      )
    ).toMatchObject({ skipped: 1, sent: 0 });
    expect(fetchSpy.mock.calls.length).toBe(callsBeforeClock);

    // Day +3 continued: stale 410 (old timestamp) and mid-flight renewal 410 (version mismatch)
    // must NOT clear push_grants; fresh matching 410 DOES clear push_grants.
    const t410Stale = day3 + FIFTEEN_MINUTES_MS;
    await seedGhostBattle({
      bundleId: '01J00000000000000000000311',
      runId: 'run-apns-410-stale',
      uploaderAccountId: 'challenger-410-s',
      opponentAccountId: 'acct-apns-1',
      battleId: 'battle-apns-410-stale',
      recordedAtMs: t410Stale - 10_000,
      storedAtMs: t410Stale - 5_000
    });
    await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-apns-410-stale',
        uploaderAccountId: 'challenger-410-s',
        battleId: 'battle-apns-410-stale',
        bundleId: '01J00000000000000000000311'
      },
      t410Stale
    );
    fetchSpy.mockResolvedValueOnce(
      new Response(
        JSON.stringify({ reason: 'Unregistered', timestamp: NOW - 1000 }),
        { status: 410 }
      )
    );
    expect(
      await dispatchDueGhostNotifications(
        pushEnv,
        t410Stale,
        60,
        () => t410Stale
      )
    ).toMatchObject({ failed: 1 });
    const afterStale410 = await env.DB.prepare(
      `SELECT token_cipher FROM push_grants WHERE account_id = 'acct-apns-1'`
    ).first<{ token_cipher: string | null }>();
    expect(afterStale410?.token_cipher).not.toBeNull();
    expect(
      logSpy.mock.calls.some((c) =>
        String(c[0]).includes('"event":"push.dispatch.stale_unregistered"')
      )
    ).toBe(true);

    // Concurrent renewal during APNs request bumps registration_version before 410 returns.
    const t410Race = day3 + 2 * FIFTEEN_MINUTES_MS;
    await seedGhostBattle({
      bundleId: '01J00000000000000000000317',
      runId: 'run-apns-410-race',
      uploaderAccountId: 'challenger-410-r',
      opponentAccountId: 'acct-apns-1',
      battleId: 'battle-apns-410-race',
      recordedAtMs: t410Race - 10_000,
      storedAtMs: t410Race - 5_000
    });
    await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-apns-410-race',
        uploaderAccountId: 'challenger-410-r',
        battleId: 'battle-apns-410-race',
        bundleId: '01J00000000000000000000317'
      },
      t410Race
    );
    fetchSpy.mockImplementationOnce(async () => {
      await env.DB.prepare(
        `UPDATE push_grants SET registration_version = registration_version + 1 WHERE account_id = 'acct-apns-1'`
      ).run();
      return new Response(
        JSON.stringify({ reason: 'Unregistered', timestamp: t410Race }),
        { status: 410 }
      );
    });
    expect(
      await dispatchDueGhostNotifications(pushEnv, t410Race, 60, () => t410Race)
    ).toMatchObject({ failed: 1 });
    const afterRace410 = await env.DB.prepare(
      `SELECT token_cipher, registration_version FROM push_grants WHERE account_id = 'acct-apns-1'`
    ).first<{ token_cipher: string | null; registration_version: number }>();
    expect(afterRace410?.token_cipher).not.toBeNull();
    expect(afterRace410?.registration_version).toBe(2);

    // Fresh 410 with matching version & timestamp clears push_grants cleanly.
    const t410Fresh = day3 + 24 * 60 * 60 * 1000;
    await seedGhostBattle({
      bundleId: '01J00000000000000000000312',
      runId: 'run-apns-410-fresh',
      uploaderAccountId: 'challenger-410-f',
      opponentAccountId: 'acct-apns-1',
      battleId: 'battle-apns-410-fresh',
      recordedAtMs: t410Fresh - 10_000,
      storedAtMs: t410Fresh - 5_000
    });
    await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-apns-410-fresh',
        uploaderAccountId: 'challenger-410-f',
        battleId: 'battle-apns-410-fresh',
        bundleId: '01J00000000000000000000312'
      },
      t410Fresh
    );
    fetchSpy.mockResolvedValueOnce(
      new Response(
        JSON.stringify({ reason: 'Unregistered', timestamp: t410Fresh }),
        { status: 410 }
      )
    );
    expect(
      await dispatchDueGhostNotifications(
        pushEnv,
        t410Fresh,
        60,
        () => t410Fresh
      )
    ).toMatchObject({ failed: 1 });
    const afterFresh410 = await env.DB.prepare(
      `SELECT token_cipher, installation_id FROM push_grants WHERE account_id = 'acct-apns-1'`
    ).first<{ token_cipher: string | null; installation_id: string | null }>();
    expect(afterFresh410).toEqual({
      token_cipher: null,
      installation_id: null
    });

    // Observability check: no secrets, raw tokens, locators, or raw account IDs logged.
    const allLogs = [
      ...logSpy.mock.calls.map((c) => String(c[0])),
      ...errSpy.mock.calls.map((c) => String(c[0]))
    ].join('\n');
    expect(allLogs).not.toContain(rawDeviceToken);
    expect(allLogs).not.toContain(revokeSecret);
    expect(allLogs).not.toContain('acct-apns-1');
    for (const loc of locators) expect(allLogs).not.toContain(loc);
    expect(allLogs).not.toContain('X-Amz-');
  });
});

describe('account unlink, delete, and legacy upgrade push revocation', () => {
  test('web unlink revokes push grants on primary and preserved legacy UUIDs, and guarded mismatch leaves grants untouched', async () => {
    const legacyId = '11111111-2222-3333-4444-555555555555';
    const sdkId = '9007199254740001';
    const session = 'S'.repeat(43);

    await env.DB.batch([
      env.DB.prepare(
        `INSERT INTO bpp_accounts (account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms)
         VALUES ('web-unlink-1', 'unlink@example.com', 'x', ?1, 1000, 1, 1)`
      ).bind(sdkId),
      env.DB.prepare(
        `INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
         VALUES (?1, 'web-unlink-1', 500)`
      ).bind(legacyId),
      env.DB.prepare(
        `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
         VALUES (?1, 'web-unlink-1', 1, ?2)`
      ).bind(await sha256Hex(session), NOW + 60_000),
      env.DB.prepare(
        `INSERT INTO push_grants (
           account_id, installation_id, token_hmac, token_cipher,
           registration_version, registered_at_ms, generation, expires_at_ms
         ) VALUES
           (?1, 'inst-sdk-unlink', 'hm-sdk', 'ci-sdk', 1, 1, 'gen_sdk_00000000000001', ?3),
           (?2, 'inst-leg-unlink', 'hm-leg', 'ci-leg', 1, 1, 'gen_leg_00000000000002', ?3)`
      ).bind(sdkId, legacyId, NOW + THIRTY_DAYS_MS),
      env.DB.prepare(
        `INSERT INTO ghost_inbox (
           locator, receiver_account_id, grant_generation,
           uploader_account_id, battle_id, bundle_id,
           source, event_key, created_at_ms, expires_at_ms,
           delivery_state, due_at_ms
         ) VALUES
           ('loc_unlink_00000000001', ?1, 'gen_sdk_00000000000001', 'up-1', 'b-u1', '01J00000000000000000000401', 'test', 'ev-u1', 1, ?3, 'pending', ?4),
           ('loc_unlink_00000000002', ?2, 'gen_leg_00000000000002', 'up-2', 'b-u2', '01J00000000000000000000402', 'test', 'ev-u2', 1, ?3, 'pending', ?4)`
      ).bind(sdkId, legacyId, NOW + 60_000, NOW)
    ]);

    // Simulate a mid-flight link change AFTER session check and BEFORE D1 batch executes.
    const origBatch = env.DB.batch.bind(env.DB);
    let racedUnlink = false;
    const racingUnlinkDb = new Proxy(env.DB, {
      get(target, prop, receiver) {
        if (prop === 'batch') {
          return async <T>(statements: D1PreparedStatement[]) => {
            if (!racedUnlink) {
              racedUnlink = true;
              await env.DB.prepare(
                `UPDATE bpp_accounts SET linked_at_ms = 2000 WHERE account_id = 'web-unlink-1'`
              ).run();
            }
            return origBatch<T>(statements);
          };
        }
        const value = Reflect.get(target, prop, receiver);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });

    const raceMismatch = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/unlink`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${session}`
        },
        body: JSON.stringify({ expected_linked_at_ms: 1000 })
      }),
      baseEnv({ DB: racingUnlinkDb })
    );
    expect(raceMismatch.status).toBe(409);
    expect(
      await env.DB.prepare(
        `SELECT COUNT(*) AS c FROM push_grants WHERE token_cipher IS NOT NULL AND account_id IN (?1, ?2)`
      )
        .bind(sdkId, legacyId)
        .first<{ c: number }>()
    ).toEqual({ c: 2 });
    expect(
      await env.DB.prepare(
        `SELECT COUNT(*) AS c FROM ghost_inbox WHERE delivery_state = 'pending' AND receiver_account_id IN (?1, ?2)`
      )
        .bind(sdkId, legacyId)
        .first<{ c: number }>()
    ).toEqual({ c: 2 });

    // Matching guard (2000) unlinks and revokes both primary and legacy push grants + pending inbox rows.
    const ok = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/unlink`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${session}`
        },
        body: JSON.stringify({ expected_linked_at_ms: 2000 })
      }),
      baseEnv()
    );
    expect(ok.status).toBe(200);

    const afterGrants = await env.DB.prepare(
      `SELECT COUNT(*) AS c FROM push_grants WHERE token_cipher IS NOT NULL AND account_id IN (?1, ?2)`
    )
      .bind(sdkId, legacyId)
      .first<{ c: number }>();
    expect(afterGrants?.c).toBe(0);
    const afterInbox = await env.DB.prepare(
      `SELECT COUNT(*) AS c FROM ghost_inbox WHERE delivery_state = 'pending' AND receiver_account_id IN (?1, ?2)`
    )
      .bind(sdkId, legacyId)
      .first<{ c: number }>();
    expect(afterInbox?.c).toBe(0);
  });

  test('unguarded web unlink revokes push grants and skips pending deliveries', async () => {
    const sdkId = '9007199254740009';
    const session = 'U'.repeat(43);
    await env.DB.batch([
      env.DB.prepare(
        `INSERT INTO bpp_accounts (account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms)
         VALUES ('web-unlink-ug', 'unlink-ug@example.com', 'x', ?1, 1000, 1, 1)`
      ).bind(sdkId),
      env.DB.prepare(
        `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
         VALUES (?1, 'web-unlink-ug', 1, ?2)`
      ).bind(await sha256Hex(session), NOW + 60_000),
      env.DB.prepare(
        `INSERT INTO push_grants (
           account_id, installation_id, token_hmac, token_cipher,
           registration_version, registered_at_ms, generation, expires_at_ms
         ) VALUES (?1, 'inst-sdk-ug', 'hm-sdk-ug', 'ci-sdk-ug', 1, 1, 'gen_ug_000000000000001', ?2)`
      ).bind(sdkId, NOW + THIRTY_DAYS_MS),
      env.DB.prepare(
        `INSERT INTO ghost_inbox (
           locator, receiver_account_id, grant_generation,
           uploader_account_id, battle_id, bundle_id,
           source, event_key, created_at_ms, expires_at_ms,
           delivery_state, due_at_ms
         ) VALUES ('loc_ug_000000000000001', ?1, 'gen_ug_000000000000001', 'up-1', 'b-ug1', '01J00000000000000000000409', 'test', 'ev-ug1', 1, ?2, 'pending', ?3)`
      ).bind(sdkId, NOW + 60_000, NOW)
    ]);

    const res = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/unlink`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${session}`
        },
        body: '{}'
      }),
      baseEnv()
    );
    expect(res.status).toBe(200);
    expect(
      await env.DB.prepare(
        `SELECT token_cipher FROM push_grants WHERE account_id = ?1`
      )
        .bind(sdkId)
        .first()
    ).toEqual({ token_cipher: null });
    expect(
      await env.DB.prepare(
        `SELECT delivery_state FROM ghost_inbox WHERE event_key = 'ev-ug1'`
      ).first()
    ).toEqual({ delivery_state: 'skipped' });
  });

  test('legacy UUID to SDK int64 upgrade revokes the old UUID push grant in the same batch', async () => {
    const legacyId = '22222222-3333-4444-5555-666666666666';
    const sdkId = '9007199254740002';
    const bindCode = 'ABCDEFGH';
    const codeHash = await hmacBindCode(env.ACCOUNT_CODE_SECRET!, bindCode);

    await env.DB.batch([
      env.DB.prepare(
        `INSERT INTO bpp_accounts (account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms)
         VALUES ('web-upg-1', 'upg@example.com', 'x', ?1, 1000, 1, 1)`
      ).bind(legacyId),
      env.DB.prepare(
        `INSERT INTO bpp_bind_codes (code_hash, account_id, created_at_ms, expires_at_ms)
         VALUES (?1, 'web-upg-1', 1, ?2)`
      ).bind(codeHash, NOW + 60_000),
      env.DB.prepare(
        `INSERT INTO push_grants (
           account_id, installation_id, token_hmac, token_cipher,
           registration_version, registered_at_ms, generation, expires_at_ms
         ) VALUES (?1, 'inst-upg-legacy', 'hm-upg', 'ci-upg', 1, 1, 'gen_upg_00000000000001', ?2)`
      ).bind(legacyId, NOW + THIRTY_DAYS_MS),
      env.DB.prepare(
        `INSERT INTO ghost_inbox (
           locator, receiver_account_id, grant_generation,
           uploader_account_id, battle_id, bundle_id,
           source, event_key, created_at_ms, expires_at_ms,
           delivery_state, due_at_ms
         ) VALUES ('loc_upg_00000000000001', ?1, 'gen_upg_00000000000001', 'up-1', 'b-upg', '01J00000000000000000000403', 'test', 'ev-upg', 1, ?2, 'pending', ?3)`
      ).bind(legacyId, NOW + 60_000, NOW)
    ]);

    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(sdkOfficialOk(sdkId));
    const res = await worker.fetch(
      jsonRequest('/account/bind', 'POST', {
        bind_code: bindCode,
        ...sdkClaim(sdkId)
      }),
      baseEnv()
    );
    expect(res.status).toBe(200);

    const legacyGrant = await env.DB.prepare(
      `SELECT token_cipher, installation_id FROM push_grants WHERE account_id = ?1`
    )
      .bind(legacyId)
      .first<{ token_cipher: string | null; installation_id: string | null }>();
    expect(legacyGrant).toEqual({ token_cipher: null, installation_id: null });

    const legacyInbox = await env.DB.prepare(
      `SELECT delivery_state, due_at_ms FROM ghost_inbox WHERE event_key = 'ev-upg'`
    ).first<{ delivery_state: string; due_at_ms: number | null }>();
    expect(legacyInbox).toEqual({ delivery_state: 'skipped', due_at_ms: null });
  });

  test('web account deletion revokes push grants on primary and preserved legacy UUIDs before deleting the account', async () => {
    const legacyId = '33333333-4444-5555-6666-777777777777';
    const sdkId = '9007199254740003';
    const session = 'D'.repeat(43);
    const password = 'delete-account-password';
    const passwordHash = await hashPassword(password);

    await env.DB.batch([
      env.DB.prepare(
        `INSERT INTO bpp_accounts (account_id, email, password_hash, game_account_id, linked_at_ms, created_at_ms, updated_at_ms)
         VALUES ('web-del-1', 'delete-push@example.com', ?1, ?2, 1000, 1, 1)`
      ).bind(passwordHash, sdkId),
      env.DB.prepare(
        `INSERT INTO bpp_account_game_identities (game_account_id, account_id, linked_at_ms)
         VALUES (?1, 'web-del-1', 500)`
      ).bind(legacyId),
      env.DB.prepare(
        `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
         VALUES (?1, 'web-del-1', 1, ?2)`
      ).bind(await sha256Hex(session), NOW + 60_000),
      env.DB.prepare(
        `INSERT INTO push_grants (
           account_id, installation_id, token_hmac, token_cipher,
           registration_version, registered_at_ms, generation, expires_at_ms
         ) VALUES
           (?1, 'inst-sdk-del', 'hm-sdk-d', 'ci-sdk-d', 1, 1, 'gen_sdk_del_0000000001', ?3),
           (?2, 'inst-leg-del', 'hm-leg-d', 'ci-leg-d', 1, 1, 'gen_leg_del_0000000002', ?3)`
      ).bind(sdkId, legacyId, NOW + THIRTY_DAYS_MS),
      env.DB.prepare(
        `INSERT INTO ghost_inbox (
           locator, receiver_account_id, grant_generation,
           uploader_account_id, battle_id, bundle_id,
           source, event_key, created_at_ms, expires_at_ms,
           delivery_state, due_at_ms
         ) VALUES
           ('loc_del_00000000000001', ?1, 'gen_sdk_del_0000000001', 'up-1', 'b-d1', '01J00000000000000000000404', 'test', 'ev-d1', 1, ?3, 'pending', ?4),
           ('loc_del_00000000000002', ?2, 'gen_leg_del_0000000002', 'up-2', 'b-d2', '01J00000000000000000000405', 'test', 'ev-d2', 1, ?3, 'pending', ?4)`
      ).bind(sdkId, legacyId, NOW + 60_000, NOW)
    ]);

    // Mid-flight link change after session/password check prevents deletion AND push revocation.
    const origBatch = env.DB.batch.bind(env.DB);
    let racedDelete = false;
    const racingDeleteDb = new Proxy(env.DB, {
      get(target, prop, receiver) {
        if (prop === 'batch') {
          return async <T>(statements: D1PreparedStatement[]) => {
            if (!racedDelete) {
              racedDelete = true;
              await env.DB.prepare(
                `UPDATE bpp_accounts SET linked_at_ms = 2000 WHERE account_id = 'web-del-1'`
              ).run();
            }
            return origBatch<T>(statements);
          };
        }
        const value = Reflect.get(target, prop, receiver);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });

    const raceDel = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/account/delete`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${session}`
        },
        body: JSON.stringify({ password, expected_linked_at_ms: 1000 })
      }),
      baseEnv({ DB: racingDeleteDb })
    );
    expect(raceDel.status).toBe(409);
    expect(
      await env.DB.prepare(
        `SELECT COUNT(*) AS c FROM bpp_accounts WHERE account_id = 'web-del-1'`
      ).first()
    ).toEqual({ c: 1 });
    expect(
      await env.DB.prepare(
        `SELECT COUNT(*) AS c FROM push_grants WHERE token_cipher IS NOT NULL AND account_id IN (?1, ?2)`
      )
        .bind(sdkId, legacyId)
        .first()
    ).toEqual({ c: 2 });
    expect(
      await env.DB.prepare(
        `SELECT COUNT(*) AS c FROM ghost_inbox WHERE delivery_state = 'pending' AND receiver_account_id IN (?1, ?2)`
      )
        .bind(sdkId, legacyId)
        .first()
    ).toEqual({ c: 2 });

    const res = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/account/delete`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${session}`
        },
        body: JSON.stringify({ password, expected_linked_at_ms: 2000 })
      }),
      baseEnv()
    );
    expect(res.status).toBe(200);

    const activeGrants = await env.DB.prepare(
      `SELECT COUNT(*) AS c FROM push_grants WHERE token_cipher IS NOT NULL AND account_id IN (?1, ?2)`
    )
      .bind(sdkId, legacyId)
      .first<{ c: number }>();
    expect(activeGrants?.c).toBe(0);

    const pendingInbox = await env.DB.prepare(
      `SELECT COUNT(*) AS c FROM ghost_inbox WHERE delivery_state = 'pending' AND receiver_account_id IN (?1, ?2)`
    )
      .bind(sdkId, legacyId)
      .first<{ c: number }>();
    expect(pendingInbox?.c).toBe(0);
  });
});

test('concurrent pair inserts admit one event, classify retries and reopen at six hours', async () => {
  const events = [1, 2].map((i) => ({
    source: 'test',
    eventKey: 'pair-event-' + i,
    uploaderAccountId: 'pair-uploader',
    battleId: 'pair-battle-' + i,
    bundleId: '01J0000000000000000000090' + i
  }));
  for (const event of events) {
    await seedGhostBattle({
      ...event,
      runId: 'run-' + event.battleId,
      opponentAccountId: 'pair-receiver',
      recordedAtMs: NOW - 8000,
      storedAtMs: NOW - 2000
    });
  }
  const enqueue = (index: number, offset: number) =>
    enqueueGhostNotification(env.DB, events[index], NOW + offset, 21600000);
  const outcomes = await Promise.all([enqueue(0, 0), enqueue(1, 0)]);
  expect(outcomes.map((r) => r.status).sort()).toEqual([
    'cooled_down',
    'enqueued'
  ]);
  const winner = outcomes.findIndex((r) => r.status === 'enqueued');
  expect((await enqueue(winner, 7)).status).toBe('duplicate');
  expect((await enqueue(1 - winner, 21599999)).status).toBe('cooled_down');
  expect((await enqueue(1 - winner, 21600000)).status).toBe('enqueued');
});
