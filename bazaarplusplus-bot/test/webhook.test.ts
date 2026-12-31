import { env } from 'cloudflare:test';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { signature, validSignature } from '../src/qq';
import type { WebhookEnv } from '../src/env';
import webhook from '../src/webhook';

const now = 1725442341000;
const ts = '1725442341';
const send = vi.fn();
beforeEach(() => {
  vi.spyOn(Date, 'now').mockReturnValue(now);
  send.mockClear();
});
afterEach(() => {
  vi.restoreAllMocks();
});

function post(
  body: BodyInit,
  headers: HeadersInit = {},
  overrides: Partial<WebhookEnv> = {}
) {
  return webhook.fetch(
    new Request('https://test/webhook', { method: 'POST', body, headers }),
    {
      ...env,
      JOBS: { send, sendBatch: vi.fn(), metrics: vi.fn() },
      ...overrides
    }
  );
}
function challenge(
  plain_token: unknown,
  event_ts: unknown = ts,
  ip = '192.0.2.1'
) {
  return post(JSON.stringify({ op: 13, d: { plain_token, event_ts } }), {
    'X-Bot-Appid': env.QQ_BOT_APP_ID,
    'CF-Connecting-IP': ip
  });
}

test('challenge refuses to sign a callback body', async () => {
  const event = JSON.stringify({
    op: 0,
    t: 'GROUP_ADD_ROBOT',
    d: { group_openid: 'target', timestamp: now }
  });
  const result = await challenge(event);
  expect(result.status).toBe(400);
  expect(await result.text()).not.toContain('signature');
  expect(send).not.toHaveBeenCalled();
});

test.each([
  ['abc', '1725442040'],
  ['abc', '1725442642'],
  ['abc', '01725442341'],
  ['abc', 1725442341],
  ['', ts],
  ['a'.repeat(129), ts],
  ['a b', ts],
  [123, ts]
])('rejects malformed or expired challenge %s %s', async (token, timestamp) => {
  expect((await challenge(token, timestamp)).status).toBe(400);
});

test('signs a fresh challenge containing dash and underscore', async () => {
  const result = await challenge('A_b-93', ts, '192.0.2.2');
  expect(result.status).toBe(200);
  expect(await result.json()).toEqual({
    plain_token: 'A_b-93',
    signature:
      'bbb31a79a1ee197308a10a36c9fc5407678c3003b693c44ecb455991b8a1661af8570a7042f3645a98ee1e96af7888c5191f6195d7446d32a83748fefc356c03'
  });
});

test.each(['QQ_BOT_APP_ID', 'QQ_BOT_APP_SECRET'])(
  'fails closed without %s',
  async (name) => {
    for (const value of ['', undefined]) {
      expect((await post('{}', {}, { [name]: value })).status).toBe(500);
    }
  }
);

test.each(['null', '[]', '42', '"abc"'])(
  'rejects non-object payload %s',
  async (body) => {
    expect((await post(body)).status).toBe(400);
  }
);

test('rejects advertised excess before reading', async () => {
  const request = new Request('https://test/webhook', {
    method: 'POST',
    headers: { 'Content-Length': '65537' },
    body: 'a'.repeat(65537)
  });
  expect(request.headers.get('Content-Length')).toBe('65537');
  expect((await webhook.fetch(request, env)).status).toBe(413);
  expect(request.bodyUsed).toBe(false);
});

test('cancels a lengthless stream as soon as it exceeds 64 KiB', async () => {
  const cancel = vi.fn();
  const body = new ReadableStream<Uint8Array>({
    start(controller) {
      controller.enqueue(new Uint8Array(65534));
      controller.enqueue(new TextEncoder().encode('界'));
    },
    cancel
  });
  const request = new Request('https://test/webhook', { method: 'POST', body });
  expect(request.headers.has('Content-Length')).toBe(false);
  expect((await webhook.fetch(request, env)).status).toBe(413);
  expect(cancel).toHaveBeenCalledOnce();
});

test('allows exactly 64 KiB through to signature verification', async () => {
  expect((await post('{}'.padEnd(65536))).status).toBe(401);
});

function signed(body: string, timestamp: string) {
  return new Headers({
    'X-Signature-Timestamp': timestamp,
    'X-Signature-Ed25519': signature(env.QQ_BOT_APP_SECRET, timestamp + body)
  });
}
test.each([
  ['1725442040', false],
  ['1725442041', true],
  ['1725442641', true],
  ['1725442642', false],
  ['01725442341', false],
  ['1725442341.0', false]
] as const)('checks signed timestamp %s', (timestamp, accepted) => {
  const body = '{"op":0}';
  expect(
    validSignature(env.QQ_BOT_APP_SECRET, signed(body, timestamp), body, now)
  ).toBe(accepted);
});

test.each(['GROUP_ADD_ROBOT', 'GROUP_DEL_ROBOT'])(
  '%s requires a fresh event time',
  async (t) => {
    const submit = (timestamp: unknown) => {
      const body = JSON.stringify({
        op: 0,
        t,
        d: { group_openid: 'group-37', timestamp }
      });
      return post(body, signed(body, ts));
    };
    for (const invalid of [undefined, 'bad date', null]) {
      const response = await submit(invalid);
      expect(response.status).toBe(400);
      expect(await response.text()).toBe('Invalid timestamp');
    }
    for (const offset of [-300001, 30001]) {
      const response = await submit(now + offset);
      expect(response.status).toBe(200);
      expect(await response.json()).toEqual({ op: 12 });
    }
    expect(send).not.toHaveBeenCalled();
    for (const offset of [-300000, 30000]) {
      expect((await submit(new Date(now + offset).toISOString())).status).toBe(
        200
      );
      expect(send).toHaveBeenLastCalledWith({
        kind: t === 'GROUP_ADD_ROBOT' ? 'group_add' : 'group_del',
        groupId: 'group-37',
        timestamp: now + offset
      });
    }
    expect(send).toHaveBeenCalledTimes(2);
  }
);

test('limits requests before parsing by client IP', async () => {
  const limit = vi.fn().mockResolvedValue({ success: false });
  const response = await post(
    '{',
    { 'CF-Connecting-IP': '192.0.2.31' },
    { WEBHOOK_RATE_LIMITER: { limit } }
  );
  expect(response.status).toBe(429);
  expect(limit).toHaveBeenCalledWith({ key: '192.0.2.31' });
});

test('challenge quota is shared within an IPv6 /64 only', async () => {
  for (let i = 0; i < 10; i++) {
    expect((await challenge('fresh', ts, '2001:db8::1')).status).toBe(200);
  }
  expect((await challenge('fresh', ts, '2001:0db8:0:0::27')).status).toBe(429);
  expect((await challenge('fresh', ts, '2001:db8:0:1::27')).status).toBe(200);
});
