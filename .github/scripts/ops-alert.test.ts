import { expect, test } from 'vite-plus/test';
import { alertMarker, formatAlertBody, upsertOpsAlert } from './ops-alert.ts';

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
