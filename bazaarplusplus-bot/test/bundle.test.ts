import { gzipSync, gunzipSync } from 'node:zlib';
import { Data } from '../src/data';
import { Buffer } from 'node:buffer';
import { env } from 'cloudflare:test';
import { afterEach, expect, test, vi } from 'vitest';
import encoded from '../../bazaarplusplus-mod/tests/BundleV6Codec.Tests/fixtures/run-payload-v6.fixture.b64?raw';
import { decodeBundle, digest } from '../src/bundle';
import { replyFor, handleJob } from '../src/consumer';
import type { BundleRef } from '../src/model';
import type { Browser } from '@cloudflare/puppeteer';
import { openBrowser, render } from '../src/render';
vi.mock('../src/render', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../src/render')>()),
  openBrowser: vi.fn(async () => ({ close: vi.fn() })),
  render: vi.fn(async () => new Uint8Array([1, 2, 3]))
}));
afterEach(() => {
  vi.restoreAllMocks();
  vi.mocked(render).mockReset();
  vi.mocked(openBrowser).mockClear();
});
async function fixture(
  account = 'golden-account',
  index = 902,
  screenshot = new Uint8Array()
) {
  let payload = Buffer.from(encoded.trim(), 'base64');
  if (account !== 'golden-account') {
    // Replace the MessagePack fixstr in Run slot 2, including its length prefix.
    const raw = gunzipSync(payload);
    const pos = raw.indexOf('golden-account');
    const prefix =
      account.length < 32 ? [0xa0 + account.length] : [0xd9, account.length];
    payload = Buffer.from(
      gzipSync(
        Buffer.concat([
          raw.subarray(0, pos - 1),
          Buffer.from(prefix),
          Buffer.from(account),
          raw.subarray(pos + 'golden-account'.length)
        ])
      )
    );
  }
  const manifest = {
    ...(screenshot.length
      ? {
          screenshot: {
            offset: payload.length,
            length: screenshot.length,
            content_type: 'image/jpeg',
            sha256: await digest(screenshot)
          }
        }
      : {}),
    bundle_version: 6,
    bundle_id: `01J${String(index).padStart(23, '0')}`,
    run: {
      run_id: 'payload-run',
      player_account_id: account,
      run_format_version: 6,
      payload: {
        offset: 0,
        length: payload.length,
        sha256: await digest(payload),
        content_type: 'application/x-bpp-run-v6'
      }
    }
  };
  const header = new TextEncoder().encode(JSON.stringify(manifest));
  const bytes = new Uint8Array(
    16 + header.length + payload.length + screenshot.length
  );
  bytes.set(new TextEncoder().encode('BPPBNDL6'));
  const view = new DataView(bytes.buffer);
  view.setUint32(8, 6);
  view.setUint32(12, header.length);
  bytes.set(header, 16);
  bytes.set(payload, 16 + header.length);
  bytes.set(screenshot, 16 + header.length + payload.length);
  const ref: BundleRef = {
    bundle_id: manifest.bundle_id,
    run_id: 'payload-run',
    sha256: await digest(bytes),
    download_url: 'https://r2.example.test/bundle',
    stored_at_ms: Date.now()
  };
  return { bytes, ref };
}
test('validates the complete Bundle, segment digests, bounds and identities before projecting', async () => {
  const f = await fixture();
  expect((await decodeBundle(f.bytes, f.ref, 'golden-account')).hero).toBe(
    'Vanessa'
  );
  await expect(decodeBundle(f.bytes, f.ref, 'other')).rejects.toThrow(
    'identity'
  );
  const corrupt = f.bytes.slice();
  corrupt[corrupt.length - 1] ^= 1;
  await expect(decodeBundle(corrupt, f.ref, 'golden-account')).rejects.toThrow(
    'digest'
  );
  await expect(
    decodeBundle(
      corrupt,
      { ...f.ref, sha256: await digest(corrupt) },
      'golden-account'
    )
  ).rejects.toThrow('Segment');
});
test('selects Runs by end time even when their Bundle was uploaded later', async () => {
  const now = Date.parse('2026-08-04T04:00:00Z');
  vi.spyOn(Date, 'now').mockReturnValue(now);
  const f = await fixture();
  await env.DB.prepare(
    "INSERT INTO bindings VALUES ('user','golden-account','玩家')"
  ).run();
  let candidateEnd = '';
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
    const address =
      typeof url === 'string' ? url : url instanceof URL ? url.href : url.url;
    if (address.includes('/bot/bundles')) {
      candidateEnd =
        new URL(address).searchParams.get('stored_before_ms') ?? '';
      return Response.json({ items: [f.ref], next_after: null });
    }
    if (address === f.ref.download_url)
      return new Response(f.bytes.slice().buffer);
    if (address.includes('zh-names'))
      return Response.json({ heroes: {}, names: {} });
    return new Response('Unavailable', { status: 503 });
  });
  const reply = await replyFor(
    {
      messageId: 'm',
      groupId: 'g',
      memberId: 'user',
      content: '战绩',
      timestamp: now
    },
    env,
    AbortSignal.timeout(10_000)
  );
  expect(candidateEnd).toBe(String(now));
  expect(reply.text).toContain('完成 1 局');
  expect(reply.html).toContain('玩家');
});
test('a failed image upload falls back to text with the same message ID and sequence', async () => {
  vi.mocked(render).mockResolvedValue(new Uint8Array([1, 2, 3]));
  const bodies: Record<string, unknown>[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => {
    const address =
      typeof url === 'string' ? url : url instanceof URL ? url.href : url.url;
    if (address.includes('zh-names'))
      return Response.json({ heroes: { Vanessa: '瓦内莎' }, names: {} });
    if (address.includes('heroes/latest'))
      return Response.json({
        window: { start: '2026-08-01', end: '2026-08-03' },
        days: []
      });
    if (address.includes('builds/latest'))
      return new Response('', { status: 503 });
    if (address.includes('getAppAccessToken'))
      return Response.json({ access_token: 'token', expires_in: 7200 });
    if (address.endsWith('/files'))
      return Response.json({ code: 40093002 }, { status: 429 });
    bodies.push(JSON.parse(init?.body as string));
    return Response.json({ id: 'sent' });
  });
  await handleJob(
    {
      messageId: 'm',
      groupId: 'g',
      memberId: 'u',
      content: '英雄 Vanessa',
      timestamp: Date.now()
    },
    env
  );
  expect(render).toHaveBeenCalledOnce();
  expect(
    await env.DB.prepare(
      "SELECT state FROM seen_messages WHERE message_id='m'"
    ).first('state')
  ).toBe('done');
  expect(bodies).toEqual([
    expect.objectContaining({ msg_id: 'm', msg_seq: 1, msg_type: 0 })
  ]);
});
test('a query that fails after the browser started still closes it', async () => {
  const close = vi.fn();
  vi.mocked(openBrowser).mockResolvedValueOnce({
    close
  } as unknown as Browser);
  await env.DB.prepare(
    "INSERT INTO bindings VALUES ('bound','golden-account','玩家')"
  ).run();
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
    const address =
      typeof url === 'string' ? url : url instanceof URL ? url.href : url.url;
    if (address.includes('zh-names'))
      return Response.json({ heroes: {}, names: {} });
    if (address.includes('getAppAccessToken'))
      return Response.json({ access_token: 'token', expires_in: 7200 });
    if (address.includes('/bot/bundles'))
      return Response.json({ items: [], next_after: null });
    if (address.includes('card-art')) return new Response('', { status: 503 });
    return Response.json({ id: 'sent' });
  });
  await handleJob(
    {
      messageId: 'query-failed',
      groupId: 'g',
      memberId: 'bound',
      content: '',
      timestamp: Date.now()
    },
    env
  );
  expect(openBrowser).toHaveBeenCalledOnce();
  expect(render).not.toHaveBeenCalled();
  expect(close).toHaveBeenCalledOnce();
});

test('seven-day reports download only the latest 60 uploads across pages', async () => {
  const now = Date.parse('2026-08-04T04:00:00Z');
  vi.spyOn(Date, 'now').mockReturnValue(now);
  const files = await Promise.all(
    Array.from({ length: 62 }, (_, i) => fixture('golden-account', i))
  );
  const base = files[0].ref.download_url;
  await env.DB.prepare(
    "INSERT INTO bindings VALUES ('heavy','golden-account','玩家')"
  ).run();
  const downloaded: number[] = [];
  const items = Array.from({ length: 62 }, (_, i) => ({
    ...files[i].ref,
    stored_at_ms: now - 62 + i,
    download_url: `${base}/${i}`
  }));
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
    const address = url instanceof Request ? url.url : String(url);
    if (address.includes('/bot/bundles')) {
      const query = new URL(address).searchParams;
      expect(query.get('stored_from_ms')).toBe(
        String(Date.parse('2026-07-29T00:00:00+08:00'))
      );
      return Response.json(
        query.has('after_bundle_id')
          ? { items: items.slice(30), next_after: null }
          : { items: items.slice(0, 30), next_after: items[29] }
      );
    }
    if (address.startsWith(base)) {
      const index = Number(address.split('/').at(-1));
      downloaded.push(index);
      return new Response(files[index].bytes.slice().buffer);
    }
    return Response.json({ heroes: {}, names: {} });
  });
  const reply = await replyFor(
    {
      messageId: 'm',
      groupId: 'g',
      memberId: 'heavy',
      content: '周报',
      timestamp: now
    },
    env,
    AbortSignal.timeout(10000)
  );
  expect(downloaded).toEqual(Array.from({ length: 60 }, (_, i) => i + 2));
  expect(reply.text).toContain('仅统计最近 60 份上传');
  expect(reply.html).toContain('仅统计最近 60 份上传');
});

test('unbounded pagination stops before claiming old uploads are the latest', async () => {
  await env.DB.prepare(
    "INSERT INTO bindings VALUES ('pages','golden-account','玩家')"
  ).run();
  let pages = 0;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
    if (typeof url === 'string' && url.includes('/bot/bundles')) {
      pages++;
      return Response.json({
        items: [],
        next_after: { stored_at_ms: pages, bundle_id: 'id' }
      });
    }
    return Response.json({ heroes: {}, names: {} });
  });
  await expect(
    replyFor(
      {
        messageId: 'm',
        groupId: 'g',
        memberId: 'pages',
        content: '周报',
        timestamp: Date.now()
      },
      env,
      new AbortController().signal
    )
  ).rejects.toThrow('缩短查询时间');
  expect(pages).toBe(10);
});

test.each([
  'bridge',
  'bridge UUID',
  'bridge placeholder',
  'bridge empty',
  'bridge offline',
  'self and SDK',
  'other UUID',
  'self and other UUID',
  'overflow',
  'inactive',
  'recent',
  'short report',
  'ambiguous',
  'truncated',
  'placeholder',
  'lookup failure',
  'write failure',
  'page limit'
])('legacy reports handle %s', async (mode) => {
  const now = Date.parse('2026-08-04T04:00:00Z');
  vi.spyOn(Date, 'now').mockReturnValue(now);
  const uuid = '12345678-1234-1234-1234-123456789abc';
  const sdk = '1000000928218';
  const memberId = 'legacy-' + mode;
  const bridged = mode.startsWith('bridge');
  const stale = bridged && mode !== 'bridge';
  const display =
    mode === 'placeholder' || mode === 'bridge placeholder'
      ? 'account:' + uuid
      : stale
        ? uuid
        : 'S1eep';
  const other = uuid.replace('1', '2');
  const candidates: Record<string, string[]> = {
    ambiguous: [sdk, '456'],
    'other UUID': [other, sdk],
    'self and other UUID': [uuid, other, sdk],
    'self and SDK': [uuid.toUpperCase(), sdk],
    overflow: [sdk, '9223372036854775808'],
    'bridge empty': []
  };
  let lookupId: string | null = null;
  await env.DB.prepare('INSERT INTO bindings VALUES (?1,?2,?3)')
    .bind(memberId, uuid, display)
    .run();
  if (mode === 'write failure')
    vi.spyOn(Data.prototype, 'upgradeLegacyBinding').mockRejectedValue(
      new Error('unavailable')
    );
  const old = await fixture(uuid, 1);
  const current = await fixture(sdk, 2);
  old.ref.stored_at_ms = now - (mode === 'recent' ? 3 : 4) * 86400000;
  if (mode === 'short report') old.ref.stored_at_ms = now - 2 * 86_400_000;
  current.ref.stored_at_ms = now - 1;
  current.ref.download_url += '/sdk';
  let lookups = 0;
  const accounts: string[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input) => {
    const url = new URL(input instanceof Request ? input.url : String(input));
    if (url.pathname === '/bot/players') {
      lookups++;
      lookupId = url.searchParams.get('account_id');
      if (mode === 'lookup failure' || mode === 'bridge offline')
        throw new Error('offline');
      const ids = candidates[mode] ?? [sdk];
      return Response.json({
        players: ids.map((account_id) => ({
          account_id,
          display_name: 'S1eep'
        })),
        has_more: mode === 'truncated'
      });
    }
    if (url.pathname === '/bot/bundles') {
      const id = url.searchParams.get('account_id')!;
      accounts.push(id);
      if (mode === 'short report')
        expect(url.searchParams.get('stored_from_ms')).toBe(
          String(now - 3 * 86_400_000)
        );
      if (bridged)
        return Response.json({
          items: [
            { ...old.ref, uploader_account_id: uuid },
            { ...current.ref, uploader_account_id: sdk }
          ],
          next_after: null
        });
      return Response.json({
        items: id === uuid ? [old.ref] : [old.ref, current.ref],
        next_after:
          mode === 'page limit' && (accounts.length < 9 || id === sdk)
            ? old.ref
            : null
      });
    }
    if (url.href === old.ref.download_url)
      return new Response(old.bytes.slice().buffer);
    if (url.href === current.ref.download_url)
      return new Response(current.bytes.slice().buffer);
    return Response.json({ heroes: {}, names: {} });
  });
  const reply = replyFor(
    {
      messageId: 'm',
      groupId: 'g',
      memberId,
      content: mode === 'short report' ? '今日' : '周报',
      timestamp: now
    },
    env,
    AbortSignal.timeout(10000)
  );
  if (mode === 'short report') {
    await expect(reply).rejects.toThrow('没有符合条件');
    expect(lookups).toBe(0);
    return;
  }
  if (mode === 'page limit') {
    await expect(reply).rejects.toThrow('缩短查询时间');
    expect(accounts).toHaveLength(10);
    expect(accounts.at(-1)).toBe(sdk);
    return;
  }
  const result = await reply;
  const merged = ['inactive', 'self and SDK', 'write failure'].includes(mode);
  expect(accounts).toEqual(merged ? [uuid, sdk] : [uuid]);
  expect(lookups).toBe(
    ['bridge', 'recent', 'placeholder'].includes(mode) ? 0 : 1
  );
  expect(result.text).toContain(merged || bridged ? '完成 2 局' : '完成 1 局');
  expect(result.html).not.toContain('account:' + uuid);
  const binding = await new Data(env, new AbortController().signal).resolve(
    memberId
  );
  expect(binding.account_id).toBe(
    bridged || (merged && mode !== 'write failure') ? sdk : uuid
  );
  if (stale) {
    expect(lookupId).toBe(sdk);
    const expected = ['bridge empty', 'bridge offline'].includes(mode)
      ? sdk
      : 'S1eep';
    expect(binding.display_name).toBe(expected);
    expect(result.html).toContain(expected);
    expect(result.text).toContain(expected);
    expect(result.html).not.toContain(uuid);
  }
  await env.DB.prepare('DELETE FROM bindings WHERE member_openid=?1')
    .bind(memberId)
    .run();
});

test('checks screenshot integrity even when the outer digest matches', async () => {
  const { bytes, ref } = await fixture(
    'golden-account',
    903,
    new Uint8Array([255, 216, 255, 217])
  );
  expect((await decodeBundle(bytes, ref, 'golden-account')).hero).toBe(
    'Vanessa'
  );
  bytes[bytes.length - 1] ^= 1;
  await expect(
    decodeBundle(
      bytes,
      { ...ref, sha256: await digest(bytes) },
      'golden-account'
    )
  ).rejects.toThrow('Segment digest mismatch');
});
test('rejects unclaimed bytes after valid segments', async () => {
  const { bytes, ref } = await fixture();
  const longer = new Uint8Array([...bytes, 42]);
  await expect(
    decodeBundle(
      longer,
      { ...ref, sha256: await digest(longer) },
      'golden-account'
    )
  ).rejects.toThrow('Trailing Bundle bytes');
});
