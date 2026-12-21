import {
  afterEach,
  beforeEach,
  describe,
  expect,
  test,
  vi
} from 'vite-plus/test';
import {
  alertMarker,
  formatAlertBody,
  runOpsAlert,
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

describe('--resolve', () => {
  const issuesUrl = 'https://api.github.com/repos/org/repo/issues';
  const marker = alertMarker('steam-snapshot-channel-ptr');

  beforeEach(() => {
    vi.stubEnv('GITHUB_TOKEN', 'token');
    vi.stubEnv('GITHUB_REPOSITORY', 'org/repo');
    vi.stubEnv('GITHUB_WORKFLOW', 'Steam snapshot watch');
    vi.stubEnv('GITHUB_SERVER_URL', 'https://github.com');
    vi.stubEnv('GITHUB_RUN_ID', '123');
    vi.stubEnv('OPS_ALERT_KEY', 'steam-snapshot-channel-ptr');
  });

  afterEach(() => {
    vi.unstubAllEnvs();
  });

  test('ignores other keys and pull requests without writing or notifying', async () => {
    const log = vi.fn();
    const fetchImpl = vi.fn(async (_url: string, _init?: RequestInit) =>
      Response.json([
        { number: 1, body: alertMarker('steam-snapshot-channel-ptr-extra') },
        { number: 2, body: marker, pull_request: {} },
        { number: 3, body: null }
      ])
    );
    expect(await runOpsAlert(['--resolve'], fetchImpl, log)).toBe(0);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const [url, init] = fetchImpl.mock.calls[0];
    expect(url).toContain(`${issuesUrl}?state=open&labels=ops-alert&`);
    expect(init?.method ?? 'GET').toBe('GET');
    expect(log).not.toHaveBeenCalled();
  });

  test('comments on and completes every matching issue across pages', async () => {
    const writes: { url: string; method: string; payload: unknown }[] = [];
    const fetchImpl = async (url: string, init?: RequestInit) => {
      if (!init?.method) {
        if (url.endsWith('&page=1'))
          return Response.json([{ number: 42, body: marker }], {
            headers: { link: `<${issuesUrl}?page=2>; rel="next"` }
          });
        return Response.json([{ number: 43, body: `${marker}\nold failure` }]);
      }
      writes.push({
        url,
        method: init.method,
        payload: JSON.parse(String(init.body))
      });
      return Response.json({});
    };
    expect(await runOpsAlert(['--resolve'], fetchImpl, vi.fn())).toBe(0);
    expect(writes).toEqual(
      [42, 43].flatMap((number) => [
        {
          url: `${issuesUrl}/${number}/comments`,
          method: 'POST',
          payload: {
            body: expect.stringMatching(
              /^Steam snapshot watch recovered at \d{4}-\d\d-\d\dT.*Z\. Run: https:\/\/github\.com\/org\/repo\/actions\/runs\/123$/
            )
          }
        },
        {
          url: `${issuesUrl}/${number}`,
          method: 'PATCH',
          payload: { state: 'closed', state_reason: 'completed' }
        }
      ])
    );
  });

  test('continues resolving later matches when a recovery comment fails', async () => {
    const writes: string[] = [];
    const log = vi.fn();
    const fetchImpl = async (url: string, init?: RequestInit) => {
      if (!init?.method)
        return Response.json([
          { number: 42, body: marker },
          { number: 43, body: marker }
        ]);
      writes.push(`${init.method} ${url}`);
      if (url.endsWith('/42/comments')) throw new Error('connection closed');
      return Response.json({});
    };
    expect(await runOpsAlert(['--resolve'], fetchImpl, log)).toBe(0);
    expect(log).toHaveBeenCalledWith(
      expect.stringMatching(/WARNING: .*#42.*connection closed/)
    );
    expect(writes).toEqual([
      `POST ${issuesUrl}/42/comments`,
      `POST ${issuesUrl}/43/comments`,
      `PATCH ${issuesUrl}/43`
    ]);
  });

  test.each(['GET', 'POST', 'PATCH'])(
    'warns and exits successfully if %s fails',
    async (method) => {
      const log = vi.fn();
      const requests: string[] = [];
      const fetchImpl = async (_url: string, init?: RequestInit) => {
        const current = init?.method ?? 'GET';
        requests.push(current);
        if (current === method) return new Response('', { status: 503 });
        return Response.json([{ number: 42, body: marker }]);
      };
      expect(await runOpsAlert(['--resolve'], fetchImpl, log)).toBe(0);
      expect(requests.at(-1)).toBe(method);
      expect(log).toHaveBeenCalledWith(
        expect.stringMatching(/WARNING: .*HTTP 503/)
      );
    }
  );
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
