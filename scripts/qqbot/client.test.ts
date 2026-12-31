import { expect, test } from 'vite-plus/test';
import { createClient, QQError, type QQClientOptions } from './client.ts';

const token = (value = 'first-token') => Response.json({ access_token: value });
const incident = () =>
  Response.json(
    {
      message: '鉴权失败，请稍后重试',
      code: 11200,
      err_code: 11200,
      trace_id: 'bafe6542...'
    },
    { status: 500 }
  );
const gateway = (status: number) =>
  new Response('<html>gateway failure</html>', { status });
const offline = new Error('offline');

function setup(replies: (Response | Error)[], options: QQClientOptions = {}) {
  const calls: string[] = [];
  const delays: number[] = [];
  const client = createClient(
    { QQ_BOT_APP_ID: 'app', QQ_BOT_APP_SECRET: 'private-secret' },
    {
      fetchImpl: async (url, init) => {
        const path = String(url).split('/').at(-1);
        const auth = new Headers(init?.headers).get('Authorization');
        calls.push(auth ? `${path} ${auth}` : String(path));
        const next = replies.shift();
        if (!next || next instanceof Error)
          throw next ?? new Error('unexpected request');
        return next;
      },
      sleepImpl: async (ms) => {
        delays.push(ms);
      },
      ...options
    }
  );
  return {
    client,
    calls,
    delays,
    upload: () => client.uploadImage('g', Buffer.from('png'), 'overview.png')
  };
}

test('a cached token rejected mid-broadcast with HTTP 500 / 11200 is replaced before retrying /files', async () => {
  const { client, upload, calls, delays } = setup([
    token(),
    Response.json({ name: 'earlier' }),
    incident(),
    token('renewed'),
    Response.json({ file_info: 'image-7' })
  ]);
  await client.getGroupInfo('earlier');
  await expect(upload()).resolves.toEqual({ file_info: 'image-7' });
  expect(calls).toEqual([
    'getAppAccessToken',
    'info QQBot first-token',
    'files QQBot first-token',
    'getAppAccessToken',
    'files QQBot renewed'
  ]);
  expect(delays).toEqual([1000]);
});

for (const route of ['files', 'info']) {
  test.each([500, 502, 503, 0])(
    '%s transient failure is bounded on ' + route,
    async (status) => {
      const failure = () => (status ? gateway(status) : offline);
      const { client, upload, calls, delays } = setup(
        [token(), failure(), failure(), failure()],
        { maxAttempts: 3, baseDelayMs: 37 }
      );
      const result = route === 'files' ? upload() : client.getGroupInfo('g');
      await expect(result).rejects.toBeInstanceOf(QQError);
      await expect(result).rejects.toMatchObject({ status });
      expect(calls).toEqual([
        'getAppAccessToken',
        ...Array(3).fill(route + ' QQBot first-token')
      ]);
      expect(delays).toEqual([37, 74]);
    }
  );
}

for (const send of ['sendMedia', 'sendMarkdown'] as const) {
  test.each([
    [401, {}],
    [500, { code: 11200 }],
    [200, { code: 11241 }],
    [403, { code: 11242 }],
    [400, { code: 11243 }],
    [200, { code: 11244 }],
    [403, { message: 'access_token 已过期' }],
    [403, { message: 'invalid token' }]
  ] as const)(send + ' refreshes on %i %j', async (status, body) => {
    const { client, calls, delays } = setup([
      token(),
      Response.json(body, { status }),
      token('replacement'),
      Response.json({})
    ]);
    await client[send]('g', 'payload');
    expect(calls).toEqual([
      'getAppAccessToken',
      'messages QQBot first-token',
      'getAppAccessToken',
      'messages QQBot replacement'
    ]);
    expect(delays).toEqual([1000]);
  });

  test.each([
    ['7', 7000],
    ['81', 30000],
    ['invalid', 1000]
  ] as const)(send + ' respects Retry-After %s', async (header, ms) => {
    const { client, calls, delays } = setup([
      token(),
      new Response(null, { status: 429, headers: { 'Retry-After': header } }),
      Response.json({})
    ]);
    await client[send]('g', 'payload');
    expect(calls).toEqual([
      'getAppAccessToken',
      'messages QQBot first-token',
      'messages QQBot first-token'
    ]);
    expect(delays).toEqual([ms]);
  });

  test.each([500, 0])(
    send + ' never replays ambiguous delivery (%i)',
    async (status) => {
      const { client, calls, delays } = setup([
        token(),
        status ? gateway(status) : offline,
        Response.json({})
      ]);
      await expect(client[send]('g', 'payload')).rejects.toMatchObject({
        status
      });
      expect(calls).toEqual([
        'getAppAccessToken',
        'messages QQBot first-token'
      ]);
      expect(delays).toEqual([]);
    }
  );
}

test.each([
  [400, 40034105],
  [200, 40093002],
  [403, 17],
  [404, 19]
])('permanent error %i / %i keeps cached credentials', async (status, code) => {
  const { upload, calls, delays } = setup([
    token(),
    Response.json({ code, message: 'permission denied' }, { status }),
    Response.json({ file_info: 'next' })
  ]);
  await expect(upload()).rejects.toMatchObject({ status, code });
  await upload();
  expect(calls).toEqual([
    'getAppAccessToken',
    'files QQBot first-token',
    'files QQBot first-token'
  ]);
  expect(delays).toEqual([]);
});

test('token retries handle network and gateway errors independently of message safety', async () => {
  const { client, calls, delays } = setup(
    [
      offline,
      gateway(503),
      new Response(null, { status: 429, headers: { 'Retry-After': '62' } }),
      token(),
      Response.json({})
    ],
    { maxAttempts: 4 }
  );
  await client.sendMedia('g', 'file');
  expect(calls).toEqual([
    ...Array(4).fill('getAppAccessToken'),
    'messages QQBot first-token'
  ]);
  expect(delays).toEqual([1000, 2000, 30000]);
});

test.each([400, 401, 403, 200, 500])(
  'token failure %i does not expose credentials or restart retries',
  async (status) => {
    const failure = () =>
      Response.json(
        {
          message: 'private-secret',
          access_token: status === 200 ? undefined : 'sensitive-token'
        },
        { status }
      );
    const { upload, calls, delays } = setup([failure(), failure()], {
      maxAttempts: 2
    });
    await expect(upload()).rejects.toThrow(
      `getAppAccessToken ${status} token request failed`
    );
    expect(calls).toEqual(
      Array(status === 500 ? 2 : 1).fill('getAppAccessToken')
    );
    expect(delays).toEqual(status === 500 ? [1000] : []);
  }
);

test.each([undefined, 'broken', 0, -9])(
  'invalid TTL %s refreshes after 7080 seconds',
  async (expires_in) => {
    let clock = 0;
    const { client, calls } = setup(
      [
        Response.json({ access_token: 'alpha', expires_in }),
        Response.json({}),
        Response.json({}),
        token('beta'),
        Response.json({})
      ],
      { now: () => clock }
    );
    await client.getGroupInfo('g');
    clock = 7079999;
    await client.getGroupInfo('g');
    clock = 7080000;
    await client.getGroupInfo('g');
    expect(calls).toEqual([
      'getAppAccessToken',
      'info QQBot alpha',
      'info QQBot alpha',
      'getAppAccessToken',
      'info QQBot beta'
    ]);
  }
);

test('part completion uses QQ polling delays for pending codes and auth backoff for 11200', async () => {
  const { client, calls, delays } = setup([
    token(),
    Response.json({
      upload_id: 'id',
      block_size: 17,
      parts: [{ index: 1, presigned_url: 'https://example.test/part' }],
      upload_config: { retry_delay: 4 }
    }),
    offline,
    new Response(null),
    Response.json({ code: 850012 }, { status: 400 }),
    Response.json({ code: 40093001 }),
    incident(),
    token('fresh'),
    Response.json({}),
    Response.json({ file_info: 'ready' })
  ]);
  await expect(
    client.uploadFile('g', Buffer.from('sample'), 'notes.txt')
  ).resolves.toEqual({ file_info: 'ready' });
  expect(delays).toEqual([4000, 4000, 4000, 1000]);
  expect(calls).toEqual([
    'getAppAccessToken',
    'upload_prepare QQBot first-token',
    'part',
    'part',
    ...Array(3).fill('upload_part_finish QQBot first-token'),
    'getAppAccessToken',
    'upload_part_finish QQBot fresh',
    'files QQBot fresh'
  ]);
});
