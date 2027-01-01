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
import {
  cardArt,
  claimMessage,
  completeMessage,
  Data,
  releaseMessage
} from '../src/data';
import consumer, { handleJob } from '../src/consumer';
import type { Job } from '../src/env';
import { openBrowser, render } from '../src/render';

vi.mock('../src/render', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../src/render')>()),
  openBrowser: vi.fn(async () => ({ close: vi.fn() })),
  render: vi.fn(async () => new Uint8Array([21, 43]))
}));
const job: Job = {
  messageId: 'msg',
  groupId: 'group',
  memberId: 'member',
  content: '帮助',
  timestamp: Date.now()
};
afterEach(async () => {
  clearTokenCache();
  vi.restoreAllMocks();
  await env.DB.prepare('DELETE FROM seen_messages').run();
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
  const now = Date.now();
  vi.spyOn(Date, 'now').mockReturnValue(now);
  const prepare = vi.spyOn(env.DB, 'prepare');
  await handleJob(
    { ...job, messageId: 'expired', timestamp: now - 280_000 },
    env
  );
  expect(prepare).not.toHaveBeenCalled();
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

test('delayed membership updates still apply after the passive reply cutoff', async () => {
  const now = Date.now();
  const groupId = 'delayed-membership';
  const membership = () =>
    env.DB.prepare(
      'SELECT active, last_seen_at_ms FROM groups WHERE group_openid = ?1'
    )
      .bind(groupId)
      .first();
  await handleJob(
    { kind: 'group_add', groupId, timestamp: now - 317_401 },
    env
  );
  expect(await membership()).toEqual({
    active: 1,
    last_seen_at_ms: now - 317_401
  });
  await handleJob(
    { kind: 'group_del', groupId, timestamp: now - 285_209 },
    env
  );
  expect(await membership()).toEqual({
    active: 0,
    last_seen_at_ms: now - 285_209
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

  await handleJob(
    { ...job, messageId: 'later', groupId: 'grp-4', timestamp: t2 },
    env
  );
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
  await handleJob(
    { ...job, messageId: 'earlier', groupId: 'grp-4', timestamp: t1 },
    env
  );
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

function seen(id: string) {
  return env.DB.prepare(
    'SELECT state, expires_at_ms FROM seen_messages WHERE message_id = ?1'
  )
    .bind(id)
    .first<{ state: string; expires_at_ms: number }>();
}

test('a duplicate mention skips group discovery, rendering and all network calls', async () => {
  const now = 1_798_742_513_621;
  vi.spyOn(Date, 'now').mockReturnValue(now);
  const mention = { ...job, content: '英雄 Vanessa', timestamp: now - 3700 };
  const fetch = vi
    .spyOn(globalThis, 'fetch')
    .mockImplementation(async (url) => {
      const path = url instanceof Request ? url.url : String(url);
      if (path.includes('getAppAccessToken'))
        return Response.json({ access_token: 'token' });
      if (path.includes('zh-names'))
        return Response.json({ heroes: { Vanessa: '瓦内莎' }, names: {} });
      if (path.includes('heroes/latest'))
        return Response.json({
          window: { start: '2026-08-01', end: '2026-08-03' },
          days: []
        });
      if (path.endsWith('/files')) return Response.json({ file_info: 'image' });
      if (path.endsWith('/messages')) return Response.json({ id: 'sent' });
      return new Response('', { status: 503 });
    });
  await handleJob(mention, env);
  expect(openBrowser).toHaveBeenCalledOnce();
  expect(vi.mocked(render).mock.calls[0][3]).toBeInstanceOf(AbortSignal);
  expect(JSON.parse(fetch.mock.calls.at(-1)![1]!.body as string)).toMatchObject(
    { msg_type: 7, msg_id: 'msg' }
  );
  expect(await seen('msg')).toEqual({
    state: 'done',
    expires_at_ms: now + 600_000
  });
  await env.DB.prepare('DELETE FROM groups').run();
  fetch.mockClear();
  vi.mocked(openBrowser).mockClear();
  vi.mocked(render).mockClear();
  const log = vi.spyOn(console, 'log');
  await handleJob(mention, env);
  expect(log.mock.calls).toEqual([['{"event":"bot.duplicate_dropped"}']]);
  expect(await env.DB.prepare('SELECT * FROM groups').first()).toBeNull();
  expect(fetch).not.toHaveBeenCalled();
  expect(openBrowser).not.toHaveBeenCalled();
  expect(render).not.toHaveBeenCalled();
});

test('queue retry reclaims a failed delivery and completes the same message', async () => {
  const fetch = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }))
    .mockResolvedValueOnce(Response.json({ access_token: 'token' }))
    .mockRejectedValueOnce(new Error('offline'))
    .mockResolvedValueOnce(Response.json({ id: 'sent' }));
  const message = { body: job, ack: vi.fn(), retry: vi.fn() };
  const batch = { messages: [message] } as unknown as MessageBatch<Job>;
  await consumer.queue(batch, env);
  expect(message.retry).toHaveBeenCalledWith({ delaySeconds: 5 });
  expect(message.ack).not.toHaveBeenCalled();
  expect(await seen('msg')).toBeNull();
  await consumer.queue(batch, env);
  expect(message.ack).toHaveBeenCalledOnce();
  expect(message.retry).toHaveBeenCalledOnce();
  expect(fetch).toHaveBeenCalledTimes(4);
  expect(fetch.mock.calls[3][0]).toBe(
    'https://api.sgroup.qq.com/v2/groups/group/messages'
  );
  expect(JSON.parse(fetch.mock.calls[3][1]?.body as string)).toMatchObject({
    msg_id: 'msg',
    msg_type: 0
  });
  expect((await seen('msg'))?.state).toBe('done');
});

test('QQ 40054005 completes the claim without retrying', async () => {
  const fetch = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }))
    .mockResolvedValueOnce(Response.json({ access_token: 'token' }))
    .mockResolvedValueOnce(Response.json({ code: 40054005 }, { status: 400 }));
  await handleJob(job, env);
  expect(fetch).toHaveBeenCalledTimes(3);
  expect((await seen('msg'))?.state).toBe('done');
});

test('a query that runs past the reply deadline completes without sending', async () => {
  const clock = vi.spyOn(Date, 'now').mockReturnValue(job.timestamp);
  const fetch = vi
    .spyOn(globalThis, 'fetch')
    .mockImplementationOnce(async () => {
      clock.mockReturnValue(job.timestamp + 290_000);
      return Response.json({ heroes: {}, names: {} });
    })
    .mockRejectedValue(new Error('unexpected QQ request'));
  await handleJob(job, env);
  expect(fetch).toHaveBeenCalledOnce();
  expect(await seen('msg')).toEqual({
    state: 'done',
    expires_at_ms: job.timestamp + 890_000
  });
});

test('failed completion after a successful send leaves the claim in place', async () => {
  const batch = vi
    .spyOn(env.DB, 'batch')
    .mockRejectedValueOnce(new Error('D1 unavailable'));
  const fetch = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }))
    .mockResolvedValueOnce(Response.json({ access_token: 'token' }))
    .mockResolvedValueOnce(Response.json({ id: 'sent' }));
  await handleJob(job, env);
  expect(batch).toHaveBeenCalledOnce();
  expect((await seen('msg'))?.state).toBe('processing');
  await handleJob(job, env);
  expect(fetch).toHaveBeenCalledTimes(3);
});

test('processing and completed claims can be reclaimed exactly at expiry', async () => {
  const now = 1_794_287_359_123;
  const claim = (at: number) => claimMessage(env.DB, 'lease', at);
  expect(await Promise.all([claim(now), claim(now)])).toEqual(
    expect.arrayContaining([true, false])
  );
  expect(await seen('lease')).toEqual({
    state: 'processing',
    expires_at_ms: now + 300_000
  });
  expect(await claim(now + 299_999)).toBe(false);
  expect(await claim(now + 300_000)).toBe(true);
  const sent = now + 301_452;
  await completeMessage(env.DB, 'lease', sent);
  await releaseMessage(env.DB, 'lease');
  expect(await seen('lease')).toEqual({
    state: 'done',
    expires_at_ms: sent + 600_000
  });
  expect(await claim(sent + 599_999)).toBe(false);
  expect(await claim(sent + 600_000)).toBe(true);
  expect(await seen('lease')).toEqual({
    state: 'processing',
    expires_at_ms: sent + 900_000
  });
});

test('completion prunes at most 50 expired messages, oldest first', async () => {
  const now = 1_791_372_845_228;
  await env.DB.batch(
    Array.from({ length: 52 }, (_, i) =>
      env.DB.prepare("INSERT INTO seen_messages VALUES (?1, 'done', ?2)").bind(
        'row' + i,
        now + 1 - i
      )
    )
  );
  await claimMessage(env.DB, 'fresh', now);
  await completeMessage(env.DB, 'fresh', now);
  const remaining = async () =>
    (
      await env.DB.prepare(
        'SELECT message_id FROM seen_messages ORDER BY expires_at_ms'
      ).raw()
    ).flat();
  expect(await remaining()).toEqual(['row1', 'row0', 'fresh']);
  await claimMessage(env.DB, 'other', now);
  await completeMessage(env.DB, 'other', now);
  expect(await seen('row1')).toBeNull();
  expect(await seen('row0')).not.toBeNull();
});

test('QQ cancels an advertised oversized response before reading any bytes', async () => {
  const cancel = vi.fn();
  const pull = vi.fn(
    (controller: ReadableStreamDefaultController<Uint8Array>) => {
      controller.enqueue(new TextEncoder().encode('{}'));
      controller.close();
    }
  );
  const body = new ReadableStream<Uint8Array>(
    { pull, cancel },
    { highWaterMark: 0 }
  );
  const response = new Response(body, {
    status: 206,
    headers: { 'Content-Length': '65537' }
  });
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ access_token: 'token' }))
    .mockResolvedValueOnce(response);
  const result = new QQClient(env, new AbortController().signal).text(
    job,
    'hi'
  );
  await expect(result).rejects.toBeInstanceOf(QQError);
  await expect(result).rejects.toMatchObject({ code: 0, status: 206 });
  expect(pull).not.toHaveBeenCalled();
  expect(cancel).toHaveBeenCalledOnce();
});

test('QQ cancels a streamed response one byte over 64 KiB and preserves the status', async () => {
  const cancel = vi.fn();
  const body = new ReadableStream<Uint8Array>({
    start(controller) {
      controller.enqueue(new Uint8Array(65_534));
      controller.enqueue(new TextEncoder().encode('界'));
    },
    cancel
  });
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ access_token: 'token' }))
    .mockResolvedValueOnce(new Response(body, { status: 502 }));
  const result = new QQClient(env, new AbortController().signal).text(
    job,
    'hi'
  );
  await expect(result).rejects.toBeInstanceOf(QQError);
  await expect(result).rejects.toMatchObject({ code: 0, status: 502 });
  expect(cancel).toHaveBeenCalledOnce();
  expect(body.locked).toBe(false);
});

test('QQ accepts exactly 64 KiB of JSON', async () => {
  const reply = new Response('{}'.padEnd(65_536), {
    headers: { 'Content-Length': '65536' }
  });
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(
      new Response('{"access_token":"token"}'.padEnd(65_536))
    )
    .mockResolvedValueOnce(reply);
  await expect(
    new QQClient(env, new AbortController().signal).text(job, 'hi')
  ).resolves.toBeUndefined();
  expect(reply.body?.locked).toBe(false);
});
