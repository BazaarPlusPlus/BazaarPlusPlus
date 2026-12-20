import { env } from 'cloudflare:test';
import { afterEach, expect, test, vi } from 'vitest';

import worker from '../src/index';
import { contractVersion, logEvent } from '../src/observability';
import { makeBundleFixture, uploadRequest } from './fixtures/bundle';

afterEach(() => {
  vi.restoreAllMocks();
});

test('contract versions accept bounded tokens and collapse untrusted values', () => {
  expect(contractVersion('6.5.0')).toBe('6.5.0');
  expect(contractVersion('https://example.invalid/version')).toBe('unknown');
  expect(contractVersion('v'.repeat(65))).toBe('unknown');
});

test('exact forbidden fields are omitted and reported in encounter order', () => {
  const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
  const forbiddenFields = [
    'account_id',
    'player_account_id',
    'uploader_account_id',
    'opponent_account_id',
    'game_account_id',
    'email',
    'email_address',
    'otp',
    'verification_code',
    'passcode',
    'authorization',
    'token',
    'secret',
    'password',
    'body',
    'download_url',
    'presigned_url',
    'url',
    'projection_json',
    'screenshot'
  ];

  logEvent('test.redaction', {
    safe: 'retained',
    ...Object.fromEntries(
      forbiddenFields.map((key) => [key, `sensitive-${key}`])
    )
  });

  expect(JSON.parse(String(log.mock.calls[0]?.[0]))).toEqual({
    event: 'test.redaction',
    safe: 'retained',
    redacted_fields: forbiddenFields
  });
});

test('forbidden suffixes are redacted without matching safe production names', () => {
  const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);

  logEvent('test.suffixes', {
    owner_account_id: 'account',
    api_token: 'token',
    signing_secret: 'secret',
    object_url: 'url',
    account_hash: 'hash',
    object_key: 'key',
    route: '/route',
    error_name: 'Error',
    has_screenshot: true
  });

  expect(JSON.parse(String(log.mock.calls[0]?.[0]))).toEqual({
    event: 'test.suffixes',
    account_hash: 'hash',
    object_key: 'key',
    route: '/route',
    error_name: 'Error',
    has_screenshot: true,
    redacted_fields: [
      'owner_account_id',
      'api_token',
      'signing_secret',
      'object_url'
    ]
  });
});

test('string values containing X-Amz- are redacted', () => {
  const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);

  logEvent('test.presign', {
    before: 'retained',
    capability: 'https://example.com/object?X-Amz-Signature=secret',
    after: 'retained-too'
  });

  expect(JSON.parse(String(log.mock.calls[0]?.[0]))).toEqual({
    event: 'test.presign',
    before: 'retained',
    after: 'retained-too',
    redacted_fields: ['capability']
  });
});

test('caller-supplied redacted_fields cannot forge the audit list', () => {
  const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);

  logEvent('test.forged-redaction', {
    safe: true,
    redacted_fields: ['not-really-redacted']
  });

  expect(JSON.parse(String(log.mock.calls[0]?.[0]))).toEqual({
    event: 'test.forged-redaction',
    safe: true,
    redacted_fields: ['redacted_fields']
  });
});

test('logging never throws for unserializable fields or failing sinks', () => {
  const circular: Record<string, unknown> = {};
  circular.self = circular;
  const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);

  expect(() => logEvent('test.circular', { circular })).not.toThrow();
  expect(JSON.parse(String(log.mock.calls[0]?.[0]))).toEqual({
    event: 'test.circular',
    redacted_fields: ['circular']
  });

  log.mockImplementation(() => {
    throw new Error('sink failed');
  });
  expect(() =>
    logEvent('test.sink-failure', { outcome: 'ignored' })
  ).not.toThrow();
});

test('structured logs omit caller identities, secrets, bodies and presigned URLs', async () => {
  const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
  const error = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  const account = 'sensitive-account-must-not-be-logged';
  const fixture = await makeBundleFixture({
    createdAtMs: Date.now(),
    bundleId: '01J00000000000000000000811',
    runId: 'observability-run',
    uploaderAccountId: account,
    opponentAccountId: account
  });
  expect(
    (await worker.fetch(uploadRequest(fixture.body, fixture.headers), env))
      .status
  ).toBe(201);
  const fetchSpy = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
    new Response(JSON.stringify({ id: account, userName: 'Player' }), {
      status: 200,
      headers: { 'Content-Type': 'application/json' }
    })
  );
  const sessionRes = await worker.fetch(
    new Request('https://mod-api-v6.bazaarplusplus.com/ghost-battles/session', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        game_token: 'sensitive-game-token-must-not-be-logged',
        game_account_id: account,
        platform: 'Steam',
        flavor: 'Paid'
      })
    }),
    env
  );
  fetchSpy.mockRestore();
  expect(sessionRes.status).toBe(200);
  const { session_token: sessionToken } = await sessionRes.json<{
    session_token: string;
  }>();
  expect(
    (
      await worker.fetch(
        new Request(
          `https://mod-api-v6.bazaarplusplus.com/ghost-battles?player_account_id=${account}`,
          { headers: { Authorization: `Bearer ${sessionToken}` } }
        ),
        env
      )
    ).status
  ).toBe(200);

  const output = JSON.stringify([...log.mock.calls, ...error.mock.calls]);
  expect(output).not.toContain(account);
  expect(output).not.toContain('sensitive-game-token-must-not-be-logged');
  expect(output).not.toContain(sessionToken);
  expect(output).not.toContain(env.BUNDLE_SYNC_TOKEN);
  expect(output).not.toContain(env.BAZAARDB_DELIVERY_TOKEN);
  expect(output).not.toContain(env.R2_PRESIGN_SECRET_ACCESS_KEY);
  expect(output).not.toContain(env.ACCOUNT_CODE_SECRET);
  expect(output).not.toContain('X-Amz-');
});
