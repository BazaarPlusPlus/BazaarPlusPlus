import { expect, test } from 'vite-plus/test';
import {
  alertMarker,
  formatAlertBody,
  sendOptionalQq,
  upsertOpsAlert
} from './ops-alert.ts';

test('alert payload has a stable marker and concise run context', () => {
  expect(alertMarker('card-art')).toBe('<!-- ops-alert:card-art -->');
  expect(
    formatAlertBody('card-art', 'Card Art failed', 'npm compatibility failed')
  ).toContain('<!-- ops-alert:card-art -->');
  expect(formatAlertBody('card-art', 'Card Art failed')).toContain(
    'Card Art failed'
  );
});

test('repeated alerts update the marked issue instead of creating a duplicate', async () => {
  const requests: { url: string; method: string; body?: string }[] = [];
  const fetchImpl = async (url: string, init?: RequestInit) => {
    requests.push({
      url,
      method: init?.method ?? 'GET',
      body: typeof init?.body === 'string' ? init.body : undefined
    });
    if (init?.method === 'PATCH') return new Response('{}', { status: 200 });
    return new Response(
      JSON.stringify([{ number: 42, body: '<!-- ops-alert:card-art --> old' }]),
      {
        status: 200
      }
    );
  };
  await expect(
    upsertOpsAlert({
      key: 'card-art',
      summary: 'failed',
      token: 'token',
      repository: 'org/repo',
      fetchImpl
    })
  ).resolves.toBe('updated');
  expect(requests.map((request) => request.method)).toEqual(['GET', 'PATCH']);
  expect(requests[1].body).toContain('failed');
});

test('a missing marker creates a new labeled issue', async () => {
  const requests: { method: string; body?: string }[] = [];
  const fetchImpl = async (_url: string, init?: RequestInit) => {
    requests.push({
      method: init?.method ?? 'GET',
      body: typeof init?.body === 'string' ? init.body : undefined
    });
    return new Response(init?.method === 'POST' ? '{}' : '[]', { status: 200 });
  };
  await expect(
    upsertOpsAlert({
      key: 'new-alert',
      summary: 'failed',
      token: 'token',
      repository: 'org/repo',
      fetchImpl
    })
  ).resolves.toBe('created');
  expect(requests.map((request) => request.method)).toEqual(['GET', 'POST']);
  expect(requests[1].body).toContain('ops-alert');
});

test('optional QQ delivery follows the official token and group message API', async () => {
  const old = {
    id: process.env.QQ_BOT_APP_ID,
    secret: process.env.QQ_BOT_APP_SECRET,
    openid: process.env.QQ_TEST_OPENID
  };
  process.env.QQ_BOT_APP_ID = 'app';
  process.env.QQ_BOT_APP_SECRET = 'secret';
  process.env.QQ_TEST_OPENID = 'group';
  const calls: { url: string; body?: string }[] = [];
  const result = await sendOptionalQq('summary', async (url, init) => {
    calls.push({
      url,
      body: typeof init?.body === 'string' ? init.body : undefined
    });
    return url.includes('getAppAccessToken')
      ? new Response(JSON.stringify({ access_token: 'token' }), { status: 200 })
      : new Response('{}', { status: 200 });
  });
  if (old.id === undefined) delete process.env.QQ_BOT_APP_ID;
  else process.env.QQ_BOT_APP_ID = old.id;
  if (old.secret === undefined) delete process.env.QQ_BOT_APP_SECRET;
  else process.env.QQ_BOT_APP_SECRET = old.secret;
  if (old.openid === undefined) delete process.env.QQ_TEST_OPENID;
  else process.env.QQ_TEST_OPENID = old.openid;
  expect(result).toBe(true);
  expect(calls[0].url).toContain('getAppAccessToken');
  expect(calls[1].url).toContain('/v2/groups/group/messages');
});

test('GitHub failures are contained and do not throw from the alert helper', async () => {
  await expect(
    upsertOpsAlert({
      key: 'x',
      summary: 'failed',
      token: 'token',
      repository: 'org/repo',
      fetchImpl: async () => new Response('', { status: 500 })
    })
  ).resolves.toBe('skipped');
});
