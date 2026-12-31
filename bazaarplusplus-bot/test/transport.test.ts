import { env } from 'cloudflare:test';
import { afterEach, expect, test, vi } from 'vitest';
import webhook from '../src/webhook';
import {
  QQClient,
  QQError,
  clearTokenCache,
  signature,
  validSignature
} from '../src/qq';
import { cardArt, Data } from '../src/data';
import consumer, { handleJob } from '../src/consumer';
import type { Job } from '../src/env';
const job: Job = {
  messageId: 'msg',
  groupId: 'group',
  memberId: 'member',
  content: '帮助',
  timestamp: Date.now()
};
afterEach(() => {
  clearTokenCache();
  vi.restoreAllMocks();
});
test('matches QQ official challenge and signature vectors', () => {
  expect(signature('DG5g3B4j9X2KOErG', '1725442341Arq0D5A61EgUu4OxUvOp')).toBe(
    '87befc99c42c651b3aac0278e71ada338433ae26fcb24307bdc5ad38c1adc2d01bcfcadc0842edac85e85205028a1132afe09280305f13aa6909ffc2d652c706'
  );
  const headers = new Headers({
    'X-Signature-Timestamp': '1725442341',
    'X-Signature-Ed25519':
      '87befc99c42c651b3aac0278e71ada338433ae26fcb24307bdc5ad38c1adc2d01bcfcadc0842edac85e85205028a1132afe09280305f13aa6909ffc2d652c706'
  });
  expect(
    validSignature(
      'DG5g3B4j9X2KOErG',
      headers,
      'Arq0D5A61EgUu4OxUvOp',
      1725442341000
    )
  ).toBe(true);
  expect(validSignature('DG5g3B4j9X2KOErG', headers, '{}', 1725442341000)).toBe(
    false
  );
});
function signedHeaders(
  body: string,
  timestamp = String(Math.floor(Date.now() / 1000))
) {
  return new Headers({
    'X-Signature-Timestamp': timestamp,
    'X-Signature-Ed25519': signature(env.QQ_BOT_APP_SECRET, timestamp + body)
  });
}
test('ACKs after queue acceptance and rejects unsigned events', async () => {
  const send = vi.fn().mockResolvedValue(undefined);
  const bindings = { ...env, JOBS: { send } as unknown as Queue<Job> };
  const body = JSON.stringify({
    op: 0,
    t: 'GROUP_AT_MESSAGE_CREATE',
    d: {
      id: 'm',
      group_openid: 'g',
      author: { member_openid: 'u' },
      content: '战绩',
      timestamp: new Date().toISOString()
    }
  });
  const headers = signedHeaders(body);
  expect(
    (
      await webhook.fetch(
        new Request('https://test/webhook', { method: 'POST', body }),
        bindings
      )
    ).status
  ).toBe(401);
  expect(send).not.toHaveBeenCalled();
  expect(
    await (
      await webhook.fetch(
        new Request('https://test/webhook', { method: 'POST', body, headers }),
        bindings
      )
    ).json()
  ).toEqual({ op: 12 });
  expect(send).toHaveBeenCalledWith(
    expect.objectContaining({ memberId: 'u', groupId: 'g', messageId: 'm' })
  );
  send.mockRejectedValueOnce(new Error('Queue down'));
  await expect(
    webhook.fetch(
      new Request('https://test/webhook', { method: 'POST', body, headers }),
      bindings
    )
  ).rejects.toThrow('Queue down');
});
test('bindings are independent of groups and only bound accounts are visible', async () => {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async () =>
    Response.json({
      players: [{ account_id: 'account', display_name: '玩家' }]
    })
  );
  const data = new Data(env, AbortSignal.timeout(10_000));
  await expect(data.resolve('other', '玩家')).rejects.toThrow('没有绑定');
  await data.bind('member', '玩家', 1, Date.now());
  expect(await data.resolve('member')).toEqual({
    account_id: 'account',
    display_name: '玩家'
  });
  expect(await data.resolve('other', '玩家')).toEqual({
    account_id: 'account',
    display_name: '玩家'
  });
  await data.unbind('member');
  await expect(data.resolve('other', '玩家')).rejects.toThrow('没有绑定');
});
test('ambiguous names never bind silently; account fallback requires recent data', async () => {
  const mock = vi.spyOn(globalThis, 'fetch').mockImplementation(async () =>
    Response.json({
      players: [
        { account_id: 'a', display_name: '同名' },
        { account_id: 'b', display_name: '同名' }
      ]
    })
  );
  const data = new Data(env, AbortSignal.timeout(10_000));
  await expect(data.bind('m', '同名', 1, Date.now())).rejects.toThrow('多个');
  mock.mockImplementation(async () => Response.json({ items: [] }));
  await expect(data.bind('m', 'account:a', 1, Date.now())).rejects.toThrow(
    '没有上传'
  );
});
test('help uses passive replies and a fixed sequence; expired jobs do no work', async () => {
  const requests: { url: string; body: Record<string, unknown> }[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => {
    const path = url instanceof Request ? url.url : String(url);
    requests.push({
      url: path,
      body: typeof init?.body === 'string' ? JSON.parse(init.body) : {}
    });
    return Response.json(
      path.includes('getAppAccessToken')
        ? { access_token: 'token', expires_in: 7200 }
        : path.includes('zh-names')
          ? { heroes: {}, names: {} }
          : { id: 'sent' }
    );
  });
  await handleJob({ ...job, timestamp: Date.now() }, env);
  expect(requests.at(-1)?.body).toMatchObject({
    msg_id: 'msg',
    msg_seq: 1,
    msg_type: 0
  });
  const count = requests.length;
  await handleJob({ ...job, timestamp: Date.now() - 300_000 }, env);
  expect(requests).toHaveLength(count);
});

test.each([{}, { fx: { item: 'fx-0123456789abcdef0123.json' } }])(
  'reads plain art with optional Enchantment FX',
  async (extra) => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(
      Response.json({
        version: 4,
        cards: { item: '0123456789abcdef0123.webp', bad: '../escape.webp' },
        ...extra
      })
    );
    expect(await cardArt(new AbortController().signal)).toEqual({
      item: '0123456789abcdef0123.webp'
    });
  }
);

test('QQ tokens are reused by app across jobs until two minutes before expiry', async () => {
  const clock = vi.spyOn(Date, 'now').mockReturnValue(0);
  let tokens = 0;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) =>
    typeof url === 'string' && url.includes('getAppAccessToken')
      ? Response.json({ access_token: `token${++tokens}`, expires_in: '7200' })
      : Response.json({})
  );
  const send = (id: string) =>
    new QQClient(
      { ...env, QQ_BOT_APP_ID: id },
      new AbortController().signal
    ).text(job, 'hi');
  await send('one');
  await send('one');
  await send('two');
  expect(tokens).toBe(2);
  clock.mockReturnValue(7080000);
  await send('one');
  expect(tokens).toBe(3);
});
test.each([401, 403])(
  'QQ refreshes a rejected token once on %s',
  async (status) => {
    const fetchMock = vi
      .spyOn(globalThis, 'fetch')
      .mockImplementation(async (url) =>
        typeof url === 'string' && url.includes('getAppAccessToken')
          ? Response.json({ access_token: 'token', expires_in: 7200 })
          : Response.json(
              status === 401 ? {} : { message: 'access_token expired' },
              { status }
            )
      );
    await expect(
      new QQClient(env, new AbortController().signal).text(job, 'hi')
    ).rejects.toMatchObject({ status });
    expect(fetchMock).toHaveBeenCalledTimes(4);
  }
);

test('invalid token lifetime falls back to 7200 seconds and still refreshes early', async () => {
  const clock = vi.spyOn(Date, 'now').mockReturnValue(0);
  const mock = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(
      Response.json({ access_token: 'first', expires_in: 'invalid' })
    )
    .mockResolvedValueOnce(Response.json({}))
    .mockResolvedValueOnce(Response.json({}))
    .mockResolvedValueOnce(
      Response.json({ access_token: 'second', expires_in: 7200 })
    )
    .mockResolvedValueOnce(Response.json({}));
  const client = new QQClient(env, new AbortController().signal);
  await client.text(job, 'hi');
  clock.mockReturnValue(7079999);
  await client.text(job, 'hi');
  clock.mockReturnValue(7080000);
  await client.text(job, 'hi');
  expect(mock).toHaveBeenCalledTimes(5);
  expect(mock.mock.calls[4][1]?.headers).toMatchObject({
    Authorization: 'QQBot second'
  });
});

test.each([11200, 11241, 11242, 11243, 11244])(
  'QQ REST code %i refreshes credentials',
  async (code) => {
    const mock = vi
      .spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(Response.json({ access_token: 'first' }))
      .mockResolvedValueOnce(Response.json({ code }))
      .mockResolvedValueOnce(Response.json({ access_token: 'second' }))
      .mockResolvedValueOnce(Response.json({}));
    await new QQClient(env, new AbortController().signal).text(job, 'hi');
    expect(mock.mock.calls[3][1]?.headers).toMatchObject({
      Authorization: 'QQBot second'
    });
  }
);

test('a late 401 cancels its body and reuses the token refreshed by another request', async () => {
  let finish!: (value: Response) => void;
  const delayed = new Promise<Response>((resolve) => {
    finish = resolve;
  });
  const mock = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ access_token: 'first' }))
    .mockResolvedValueOnce(Response.json({}))
    .mockReturnValueOnce(delayed)
    .mockResolvedValueOnce(new Response(null, { status: 401 }))
    .mockResolvedValueOnce(Response.json({ access_token: 'second' }))
    .mockResolvedValueOnce(Response.json({}))
    .mockResolvedValueOnce(Response.json({}));
  const client = new QQClient(env, new AbortController().signal);
  await client.text(job, 'warm');
  const pending = client.text(job, 'slow');
  await client.text(job, 'fast');
  const late = new Response('expired', { status: 401 });
  finish(late);
  await pending;
  expect(late.bodyUsed).toBe(true);
  expect(mock).toHaveBeenCalledTimes(7);
  expect(mock.mock.calls[6][1]?.headers).toMatchObject({
    Authorization: 'QQBot second'
  });
});

test('webhook enqueues group membership events and parses Unix seconds as numbers and strings', async () => {
  vi.spyOn(Date, 'now').mockReturnValue(1784570612000);
  const send = vi.fn().mockResolvedValue(undefined);
  const bindings = { ...env, JOBS: { send } as unknown as Queue<Job> };
  const addBody = JSON.stringify({
    op: 0,
    t: 'GROUP_ADD_ROBOT',
    d: { group_openid: 'grp-new', timestamp: 1784570534 }
  });
  const addHeaders = signedHeaders(addBody);
  expect(
    await (
      await webhook.fetch(
        new Request('https://test/webhook', {
          method: 'POST',
          body: addBody,
          headers: addHeaders
        }),
        bindings
      )
    ).json()
  ).toEqual({ op: 12 });
  expect(send).toHaveBeenCalledWith({
    kind: 'group_add',
    groupId: 'grp-new',
    timestamp: 1784570534_000
  });

  const delBody = JSON.stringify({
    op: 0,
    t: 'GROUP_DEL_ROBOT',
    d: { group_openid: 'grp-new', timestamp: '1784570600' }
  });
  const delHeaders = signedHeaders(delBody);
  expect(
    await (
      await webhook.fetch(
        new Request('https://test/webhook', {
          method: 'POST',
          body: delBody,
          headers: delHeaders
        }),
        bindings
      )
    ).json()
  ).toEqual({ op: 12 });
  expect(send).toHaveBeenCalledWith({
    kind: 'group_del',
    groupId: 'grp-new',
    timestamp: 1784570600_000
  });
});

test('consumer persists discovered groups in D1 and ignores stale out-of-order updates', async () => {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
    const path = url instanceof Request ? url.url : String(url);
    return Response.json(
      path.includes('getAppAccessToken')
        ? { access_token: 'token', expires_in: 7200 }
        : path.includes('zh-names')
          ? { heroes: {}, names: {} }
          : { id: 'sent' }
    );
  });

  const t1 = Date.now() - 10_000;
  const t2 = t1 + 5_000;
  const t3 = t2 + 5_000;

  await handleJob({ ...job, groupId: 'grp-4', timestamp: t2 }, env);
  const afterAt = await env.DB.prepare(
    'SELECT group_openid, active, first_seen_at_ms, last_seen_at_ms FROM groups WHERE group_openid=?1'
  )
    .bind('grp-4')
    .first<{
      group_openid: string;
      active: number;
      first_seen_at_ms: number;
      last_seen_at_ms: number;
    }>();
  expect(afterAt).toEqual({
    group_openid: 'grp-4',
    active: 1,
    first_seen_at_ms: t2,
    last_seen_at_ms: t2
  });

  await handleJob({ kind: 'group_del', groupId: 'grp-4', timestamp: t3 }, env);
  // A stale earlier @mention retry must not flip a newer removal back to active.
  await handleJob({ ...job, groupId: 'grp-4', timestamp: t1 }, env);
  const afterDel = await env.DB.prepare(
    'SELECT active, first_seen_at_ms, last_seen_at_ms FROM groups WHERE group_openid=?1'
  )
    .bind('grp-4')
    .first<{
      active: number;
      first_seen_at_ms: number;
      last_seen_at_ms: number;
    }>();
  expect(afterDel).toEqual({
    active: 0,
    first_seen_at_ms: t2,
    last_seen_at_ms: t3
  });

  // Re-adding the bot at a newer timestamp restores active=1.
  await handleJob(
    { kind: 'group_add', groupId: 'grp-4', timestamp: t3 + 1000 },
    env
  );
  const afterReadd = await env.DB.prepare(
    'SELECT active, last_seen_at_ms FROM groups WHERE group_openid=?1'
  )
    .bind('grp-4')
    .first<{ active: number; last_seen_at_ms: number }>();
  expect(afterReadd).toEqual({ active: 1, last_seen_at_ms: t3 + 1000 });
});

function webhookHarness() {
  const send = vi.fn();
  const bindings = { ...env, JOBS: { send } as unknown as Queue<Job> };
  return {
    send,
    request: (init: RequestInit, path = '/webhook') =>
      webhook.fetch(new Request('https://test' + path, init), bindings)
  };
}
test('challenge requires this app ID and returns the official Ed25519 vector', async () => {
  vi.spyOn(Date, 'now').mockReturnValue(1725442341000);
  const { request, send } = webhookHarness();
  const body = JSON.stringify({
    op: 13,
    d: { plain_token: 'Arq0D5A61EgUu4OxUvOp', event_ts: '1725442341' }
  });
  const challenge = (id?: string) =>
    request({ method: 'POST', body, headers: id ? { 'X-Bot-Appid': id } : {} });
  expect((await challenge()).status).toBe(401);
  expect((await challenge('wrong')).status).toBe(401);
  const response = await challenge(env.QQ_BOT_APP_ID);
  expect(response.status).toBe(200);
  expect(await response.json()).toEqual({
    plain_token: 'Arq0D5A61EgUu4OxUvOp',
    signature:
      '87befc99c42c651b3aac0278e71ada338433ae26fcb24307bdc5ad38c1adc2d01bcfcadc0842edac85e85205028a1132afe09280305f13aa6909ffc2d652c706'
  });
  expect(send).not.toHaveBeenCalled();
});
test.each([
  [-280000, 0],
  [-279999, 1],
  [30000, 1],
  [30001, 0]
])('message offset %i ms queues %i jobs', async (offset, count) => {
  const now = Date.now();
  vi.spyOn(Date, 'now').mockReturnValue(now);
  const { request, send } = webhookHarness();
  const body = JSON.stringify({
    op: 0,
    t: 'GROUP_AT_MESSAGE_CREATE',
    d: {
      id: 'm',
      group_openid: 'g',
      author: { member_openid: 'u' },
      timestamp: new Date(now + offset).toISOString()
    }
  });
  const response = await request({
    method: 'POST',
    body,
    headers: signedHeaders(body)
  });
  expect(response.status).toBe(200);
  expect(await response.json()).toEqual({ op: 12 });
  expect(send).toHaveBeenCalledTimes(count);
});
test('rejects unknown paths, non-POST requests and malformed JSON', async () => {
  const { request, send } = webhookHarness();
  expect((await request({ method: 'POST' }, '/wrong')).status).toBe(404);
  expect((await request({ method: 'GET' })).status).toBe(405);
  expect((await request({ method: 'POST', body: '{' })).status).toBe(400);
  expect(send).not.toHaveBeenCalled();
});
test.each([269999, 270000])(
  'transient delivery failure at age %i ms',
  async (age) => {
    const now = Date.now();
    vi.spyOn(Date, 'now').mockReturnValue(now);
    const fetch = vi
      .spyOn(globalThis, 'fetch')
      .mockRejectedValue(new Error('offline'));
    const message = {
      body: { ...job, timestamp: now - age },
      ack: vi.fn(),
      retry: vi.fn()
    };
    await consumer.queue(
      { messages: [message] } as unknown as MessageBatch<Job>,
      env
    );
    expect(fetch).toHaveBeenCalled();
    if (age === 269999) {
      expect(message.retry).toHaveBeenCalledWith({ delaySeconds: 5 });
      expect(message.ack).not.toHaveBeenCalled();
    } else {
      expect(message.ack).toHaveBeenCalledOnce();
      expect(message.retry).not.toHaveBeenCalled();
    }
  }
);
test('oversized images fail before token acquisition', async () => {
  const fetch = vi
    .spyOn(globalThis, 'fetch')
    .mockRejectedValue(new Error('unexpected network'));
  await expect(
    new QQClient(env, AbortSignal.timeout(5000)).image(
      job,
      new Uint8Array(5 * 1024 * 1024 + 1)
    )
  ).rejects.toThrow('Report image exceeds QQ upload limit');
  expect(fetch).not.toHaveBeenCalled();
});
test.each([{}, { file_info: 42 }])(
  'invalid upload metadata %j prevents sending a message',
  async (metadata) => {
    const fetch = vi
      .spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(Response.json({ access_token: 'token' }))
      .mockResolvedValueOnce(Response.json(metadata))
      .mockRejectedValue(new Error('unexpected message'));
    await expect(
      new QQClient(env, AbortSignal.timeout(5000)).image(
        job,
        new Uint8Array([42])
      )
    ).rejects.toThrow('QQ upload returned no image');
    expect(fetch).toHaveBeenCalledTimes(2);
  }
);

test('an image at the upload limit sends the returned file_info to the group', async () => {
  const fetch = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ access_token: 'token' }))
    .mockResolvedValueOnce(Response.json({ file_info: 'uploaded-media' }))
    .mockResolvedValueOnce(Response.json({}));
  await new QQClient(env, AbortSignal.timeout(5000)).image(
    job,
    new Uint8Array(5 * 1024 * 1024)
  );
  expect(fetch).toHaveBeenCalledTimes(3);
  const [url, init] = fetch.mock.calls[2];
  expect(url).toBe('https://api.sgroup.qq.com/v2/groups/group/messages');
  expect(JSON.parse(init?.body as string)).toEqual({
    msg_id: 'msg',
    msg_seq: 1,
    msg_type: 7,
    media: { file_info: 'uploaded-media' }
  });
});

test('HTTP 500 with QQ code 11200 refreshes once before retrying the upload', async () => {
  const mock = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ access_token: 'previous' }))
    .mockResolvedValueOnce(
      Response.json(
        { code: 11200, message: '鉴权失败，请稍后重试' },
        { status: 500 }
      )
    )
    .mockResolvedValueOnce(Response.json({ access_token: 'new' }))
    .mockResolvedValueOnce(Response.json({ file_info: 'image' }))
    .mockResolvedValueOnce(Response.json({}));
  await new QQClient(env, new AbortController().signal).image(
    job,
    new Uint8Array([17])
  );
  expect(mock).toHaveBeenCalledTimes(5);
  expect(mock.mock.calls[3][0]).toBe(
    'https://api.sgroup.qq.com/v2/groups/group/files'
  );
  expect(mock.mock.calls[3][1]?.headers).toMatchObject({
    Authorization: 'QQBot new'
  });
});

test.each([502, 503])(
  'QQ gateway HTML produces a QQError with status %i',
  async (status) => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(Response.json({ access_token: 'valid' }))
      .mockResolvedValueOnce(
        new Response('<html>gateway error</html>', { status })
      );
    const result = new QQClient(env, new AbortController().signal).text(
      job,
      'hi'
    );
    await expect(result).rejects.toBeInstanceOf(QQError);
    await expect(result).rejects.toMatchObject({ code: 0, status });
  }
);
