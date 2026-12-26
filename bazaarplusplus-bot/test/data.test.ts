import { UserError } from '../src/commands';
import { releaseMessage } from '../src/releases';
import { env } from 'cloudflare:test';
import { afterEach, expect, test, vi } from 'vitest';
import { clearDataCache, Data, names } from '../src/data';

const signal = () => new AbortController().signal;

afterEach(() => {
  clearDataCache();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

test('cached CDN JSON is reused for five minutes and then expires', async () => {
  const fetchImpl = vi.fn(async () =>
    Response.json({ heroes: {}, names: { item: '物品' } })
  );
  vi.stubGlobal('fetch', fetchImpl);
  vi.spyOn(Date, 'now').mockReturnValue(0);

  await expect(names(signal())).resolves.toMatchObject({
    names: { item: '物品' }
  });
  await names(signal());
  expect(fetchImpl).toHaveBeenCalledTimes(1);

  vi.mocked(Date.now).mockReturnValue(5 * 60 * 1000);
  await names(signal());
  expect(fetchImpl).toHaveBeenCalledTimes(2);
});

test('failed CDN JSON responses are never cached', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValue(new Response('unavailable', { status: 503 }));
  vi.stubGlobal('fetch', fetchImpl);

  await expect(names(signal())).rejects.toThrow('Data request failed (503)');
  await expect(names(signal())).rejects.toThrow('Data request failed (503)');
  expect(fetchImpl).toHaveBeenCalledTimes(2);
});

test('JSON parse failures are retried instead of cached', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValueOnce(new Response('{'))
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }));
  vi.stubGlobal('fetch', fetchImpl);

  await expect(names(signal())).rejects.toThrow();
  await expect(names(signal())).resolves.toEqual({ heroes: {}, names: {} });
  expect(fetchImpl).toHaveBeenCalledTimes(2);
});

test('concurrent CDN JSON requests keep independent abort signals', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }))
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }));
  vi.stubGlobal('fetch', fetchImpl);

  const first = names(signal());
  const second = names(signal());
  expect(fetchImpl).toHaveBeenCalledTimes(2);
  await expect(Promise.all([first, second])).resolves.toHaveLength(2);
});

test('an aborted caller does not poison a later request', async () => {
  const fetchImpl = vi
    .fn()
    .mockRejectedValueOnce(new DOMException('aborted', 'AbortError'))
    .mockResolvedValueOnce(Response.json({ heroes: {}, names: {} }));
  vi.stubGlobal('fetch', fetchImpl);
  const firstController = new AbortController();
  const first = names(firstController.signal);
  firstController.abort();
  await expect(first).rejects.toMatchObject({ name: 'AbortError' });
  await expect(names(signal())).resolves.toEqual({ heroes: {}, names: {} });
  expect(fetchImpl).toHaveBeenCalledTimes(2);
});

test('Data.resolve prefers the only recent bound player over a stale name while batching visibility', async () => {
  await env.DB.batch([
    env.DB.prepare(
      'INSERT INTO bindings(member_openid, account_id, display_name) VALUES (?1, ?2, ?3)'
    ).bind('m-saved', 'acc-saved', '同名玩家'),
    env.DB.prepare(
      'INSERT INTO bindings(member_openid, account_id, display_name) VALUES (?1, ?2, ?3)'
    ).bind('m-recent', 'acc-recent-bound', '旧名字')
  ]);

  let resolvePlayersFetch!: (response: Response) => void;
  const playersFetch = new Promise<Response>((resolve) => {
    resolvePlayersFetch = resolve;
  });
  let dbQueriedWhileFetchPending = false;
  const preparedSql: string[] = [];
  const origPrepare = env.DB.prepare.bind(env.DB);
  vi.spyOn(env.DB, 'prepare').mockImplementation((sql: string) => {
    preparedSql.push(sql);
    if (sql.includes('WHERE display_name=?1')) {
      dbQueriedWhileFetchPending = true;
    }
    return origPrepare(sql);
  });

  vi.stubGlobal(
    'fetch',
    vi.fn(async () => playersFetch)
  );

  const data = new Data(env, signal());
  const pending = data.resolve('caller', '同名玩家');
  // Flush microtasks so Promise.all kicks off both the HTTP fetch and the DB query.
  await Promise.resolve();
  expect(dbQueriedWhileFetchPending).toBe(true);

  resolvePlayersFetch(
    Response.json({
      players: [
        { account_id: 'acc-unbound-1', display_name: '同名玩家' },
        { account_id: 'acc-recent-bound', display_name: '同名玩家' },
        { account_id: 'acc-unbound-2', display_name: '同名玩家' }
      ]
    })
  );

  await expect(pending).resolves.toEqual({
    account_id: 'acc-recent-bound',
    display_name: '同名玩家'
  });
  const inQueries = preparedSql.filter((sql) =>
    sql.includes('WHERE account_id IN (')
  );
  expect(inQueries).toHaveLength(1);
});

test.each([0, 2])(
  'Data.resolve keeps duplicate bound names ambiguous with %i recent players',
  async (count) => {
    const name = `同名玩家-${count}`;
    const players = ['acc-a', 'acc-b'].map((account_id) => ({
      account_id,
      display_name: name
    }));
    await env.DB.batch(
      players.map((p) =>
        env.DB.prepare(
          'INSERT INTO bindings(member_openid, account_id, display_name) VALUES (?1, ?2, ?3)'
        ).bind(`member-${count}-${p.account_id}`, p.account_id, p.display_name)
      )
    );
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => Response.json({ players: players.slice(0, count) }))
    );

    const result = new Data(env, signal()).resolve('caller', name);
    await expect(result).rejects.toBeInstanceOf(UserError);
    await expect(result).rejects.toThrow(
      '有多个已绑定的同名玩家，请使用「战绩 account:账号ID」：\nacc-a\nacc-b'
    );
  }
);

test('Data.resolve handles empty candidates without issuing an IN query', async () => {
  const preparedSql: string[] = [];
  const origPrepare = env.DB.prepare.bind(env.DB);
  vi.spyOn(env.DB, 'prepare').mockImplementation((sql: string) => {
    preparedSql.push(sql);
    return origPrepare(sql);
  });
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => Response.json({ players: [] }))
  );

  const data = new Data(env, signal());
  await expect(data.resolve('caller', '不存在的玩家')).rejects.toThrow(
    '没有绑定'
  );
  expect(
    preparedSql.filter((sql) => sql.includes('WHERE account_id IN ('))
  ).toHaveLength(0);
});

test('Data.resolve chunks IN queries safely past SQLite parameter limits', async () => {
  await env.DB.prepare(
    'INSERT INTO bindings(member_openid, account_id, display_name) VALUES (?1, ?2, ?3)'
  )
    .bind('m-115', 'acc-115', '旧名')
    .run();

  const players = Array.from({ length: 120 }, (_, i) => ({
    account_id: `acc-${i}`,
    display_name: '大批候选'
  }));
  const inQueries: string[] = [];
  const origPrepare = env.DB.prepare.bind(env.DB);
  vi.spyOn(env.DB, 'prepare').mockImplementation((sql: string) => {
    if (sql.includes('WHERE account_id IN (')) inQueries.push(sql);
    return origPrepare(sql);
  });
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => Response.json({ players }))
  );

  const data = new Data(env, signal());
  await expect(data.resolve('caller', '大批候选')).resolves.toEqual({
    account_id: 'acc-115',
    display_name: '大批候选'
  });
  expect(inQueries).toHaveLength(2);
});

test('status and downloads share manifests for two minutes', async () => {
  const clock = vi.spyOn(Date, 'now').mockReturnValue(0);
  const mock = vi
    .spyOn(globalThis, 'fetch')
    .mockImplementation(async () => Response.json({}));
  await releaseMessage(true, signal());
  await releaseMessage(false, signal());
  await releaseMessage(true, signal());
  expect(mock).toHaveBeenCalledTimes(5);
  clock.mockReturnValue(120000);
  await releaseMessage(true, signal());
  expect(mock).toHaveBeenCalledTimes(10);
});

const uuid = '12345678-1234-1234-1234-123456789abc';
const sdkId = '1000000928218';
const player = (account_id: string) => ({ account_id, display_name: 'S1eep' });

test.each([
  { ids: [sdkId, uuid], more: false, accepted: true },
  { ids: [sdkId, '123'], more: false, accepted: false },
  { ids: [uuid, uuid.replace('1', '2')], more: false, accepted: false },
  { ids: [sdkId, uuid], more: true, accepted: false },
  { ids: [sdkId, '9223372036854775808'], more: false, accepted: false }
])(
  'bind disambiguates $ids with has_more=$more',
  async ({ ids, more, accepted }) => {
    vi.stubGlobal('fetch', async () =>
      Response.json({ players: ids.map(player), has_more: more })
    );
    const data = new Data(env, signal());
    const binding = data.bind('bind-name', 'S1eep', 1, 2);
    if (!accepted) return expect(binding).rejects.toThrow('多个同名');
    await binding;
    expect(await data.resolve('bind-name')).toEqual(player(sdkId));
    await data.unbind('bind-name');
  }
);

test.each(['indexed', 'unindexed', 'unavailable', 'canonical'])(
  'explicit binding uses clean names and checks uploads (%s)',
  async (mode) => {
    const id = mode === 'canonical' ? uuid : sdkId;
    const urls: URL[] = [];
    vi.stubGlobal('fetch', async (url: string) => {
      const request = new URL(url);
      urls.push(request);
      if (request.pathname === '/bot/players') {
        if (mode === 'unavailable') throw new Error('offline');
        return Response.json({
          players: mode === 'unindexed' ? [] : [player(sdkId)],
          has_more: false
        });
      }
      return Response.json({ items: [{}] });
    });
    const data = new Data(env, signal());
    await data.bind('explicit', 'account:' + id, 1, 2);
    expect(
      urls.map((url) => [url.pathname, url.searchParams.get('account_id')])
    ).toEqual([
      ['/bot/players', id],
      ['/bot/bundles', sdkId]
    ]);
    expect(await data.resolve('explicit')).toEqual({
      account_id: sdkId,
      display_name: ['indexed', 'canonical'].includes(mode) ? 'S1eep' : sdkId
    });
    await data.unbind('explicit');
  }
);

test('explicit binding rejects zero UUID before lookup', async () => {
  const fetchImpl = vi.fn();
  vi.stubGlobal('fetch', fetchImpl);
  await expect(
    new Data(env, signal()).bind(
      'zero',
      'account:00000000-0000-0000-0000-000000000000',
      1,
      2
    )
  ).rejects.toThrow('游戏账号 ID 格式不正确。');
  expect(fetchImpl).not.toHaveBeenCalled();
});

test.each([[], [uuid, sdkId], [uuid]].map((ids) => ({ ids })))(
  'resolve prefers the only active binding then the unique visible SDK with $ids active',
  async ({ ids }) => {
    const data = new Data(env, signal());
    for (const id of [uuid, sdkId])
      await env.DB.prepare("INSERT INTO bindings VALUES (?1,?1,'S1eep')")
        .bind(id)
        .run();
    vi.stubGlobal('fetch', async () =>
      Response.json({ players: ids.map(player), has_more: false })
    );
    expect(await data.resolve('caller', 'S1eep')).toEqual(
      player(ids.length === 1 ? uuid : sdkId)
    );
    for (const id of [uuid, sdkId]) await data.unbind(id);
  }
);
