import { legacy, sdk, linkBotIdentities } from '../fixtures/bot-identity';
import { env } from 'cloudflare:test';
import { afterEach, expect, test, vi } from 'vitest';
import worker from '../../src/index';
import { commitBundle } from '../../src/modules/bundle-commit';
import type {
  BotBundlesResponse,
  BotPlayersResponse
} from '../../src/http/schemas';
import { bundleData } from '../fixtures/bundle';
const NOW = Date.UTC(2026, 10, 16, 4);
const FROM = Date.UTC(2026, 10, 13, 16);
afterEach(() => vi.restoreAllMocks());
function request(
  path: string,
  token: string | undefined = env.BOT_STATS_TOKEN
) {
  return worker.fetch(
    new Request(`https://test.invalid${path}`, {
      headers: token ? { Authorization: `Bearer ${token}` } : {}
    }),
    env
  );
}
async function seed(
  account: string,
  id: number,
  at: number,
  opponentAccountId = account
) {
  const fixture = await bundleData({
    bundleId: `01J${String(id).padStart(23, '0')}`,
    runId: `run-${id}`,
    uploaderAccountId: account,
    opponentAccountId,
    battleId: `battle-${id}`,
    createdAtMs: NOW
  });
  await commitBundle(env.DB, fixture.descriptor, fixture.digest, {
    storedAtMs: at,
    availableAtMs: at
  });
}
test('Bot scope rejects missing and other tokens before parsing, and cannot enumerate the whole feed', async () => {
  expect((await request('/bot/players?wrong=1', '')).status).toBe(401);
  expect(
    (await request('/bot/bundles?wrong=1', env.BUNDLE_SYNC_TOKEN)).status
  ).toBe(403);
  expect(
    (await request('/bot/players?name=x', env.BAZAARDB_DELIVERY_TOKEN)).status
  ).toBe(403);
  expect((await request('/bundles?wrong=1')).status).toBe(403);
});
test('exact name lookup deduplicates accounts, returns collisions, and excludes stale uploads', async () => {
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
  await seed('a', 1, FROM);
  await seed('a', 2, NOW - 10);
  const start = FROM - 4 * 86_400_000;
  await seed('b', 3, start);
  await seed('old', 4, start - 1);
  const response = await request('/bot/players?name=Uploader');
  expect(response.status).toBe(200);
  expect(await response.json()).toEqual({
    players: [
      { account_id: 'a', display_name: 'Uploader' },
      { account_id: 'b', display_name: 'Uploader' }
    ],
    has_more: false
  } satisfies BotPlayersResponse);
  expect(await (await request('/bot/players?name=upload')).json()).toEqual({
    players: [],
    has_more: false
  });
});
test('hides legacy zero uploaders and rejects their bundle feed before querying D1', async () => {
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
  const zero = '00000000-0000-0000-0000-000000000000';
  await seed('real', 20, FROM);
  await seed(zero, 21, FROM, 'real');
  const players = await (
    await request('/bot/players?name=Uploader')
  ).json<BotPlayersResponse>();
  expect(players.players.map((player) => player.account_id)).toContain('real');
  expect(players.players.map((player) => player.account_id)).not.toContain(
    zero
  );
  const prepare = vi.spyOn(env.DB, 'prepare');
  const response = await request(`/bot/bundles?account_id=${zero}`);
  expect(response.status).toBe(400);
  expect(await response.json()).toMatchObject({
    error: { code: 'invalid_query', message: 'Invalid account_id' }
  });
  expect(prepare).not.toHaveBeenCalled();
});

test('verified account pages preserve the fixed window and equal-timestamp cursor without truncation', async () => {
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
  const legacy = 'abc12345-1234-1234-1234-123456789abc';
  const sdk = '1000000928219';
  await linkBotIdentities(env.DB, legacy, sdk);
  const values = Array.from({ length: 103 }, (_, i) => {
    const id = `01J${String(i + 100).padStart(23, '0')}`;
    return env.DB.prepare(
      `INSERT INTO bundles (
        bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
        object_bytes, client_created_at_ms, stored_at_ms, available_at_ms, has_screenshot
      ) VALUES (?, ?, ?, ?, ?, 10, ?, ?, ?, 0)`
    ).bind(
      id,
      `page-${i}`,
      i % 2 ? legacy : sdk,
      `bundles/2026-11-16/${id}.bundle`,
      'a'.repeat(64),
      NOW,
      FROM,
      FROM
    );
  });
  await env.DB.batch(values);
  await seed('elsewhere', 5, FROM);
  await seed(legacy, 6, NOW);
  await seed(legacy, 7, FROM - 1);
  const firstResponse = await request(`/bot/bundles?account_id=${sdk}`);
  expect(firstResponse.status).toBe(200);
  const first = await firstResponse.json<BotBundlesResponse>();
  expect(first.items).toHaveLength(100);
  expect(first.window).toEqual({ stored_from_ms: FROM, stored_before_ms: NOW });
  expect(first.items[0].download_url).toContain('X-Amz-Signature=');
  const last = first.next_after!;
  const second = await (
    await request(
      `/bot/bundles?account_id=${legacy}&stored_from_ms=${FROM}&stored_before_ms=${NOW}&after_stored_at_ms=${last.stored_at_ms}&after_bundle_id=${last.bundle_id}`
    )
  ).json<BotBundlesResponse>();
  expect(second.items).toHaveLength(3);
  expect(
    [...first.items, ...second.items].map((item) => item.uploader_account_id)
  ).toEqual(Array.from({ length: 103 }, (_, i) => (i % 2 ? legacy : sdk)));
  expect(second.next_after).toBeNull();
  expect(
    new Set([...first.items, ...second.items].map((i) => i.bundle_id)).size
  ).toBe(103);
});
test('verified names fold into the SDK identity and prefer recent projections over account names', async () => {
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
  await linkBotIdentities(env.DB);
  const byId = async (id: string) =>
    (await request(`/bot/players?account_id=${id}`)).json();
  expect(await byId(legacy)).toEqual({
    players: [{ account_id: sdk, display_name: 'Fallback' }],
    has_more: false
  });
  expect(await byId('987')).toEqual({ players: [], has_more: false });
  await seed(legacy, 31, FROM);
  await seed(sdk, 32, FROM + 1);
  await env.DB.prepare(
    "UPDATE ghost_battle_summaries SET player_display_name='Bridged' WHERE uploader_account_id IN (?1, ?2)"
  )
    .bind(legacy, sdk)
    .run();
  const expected = {
    players: [{ account_id: sdk, display_name: 'Bridged' }],
    has_more: false
  };
  expect(await (await request('/bot/players?name=Bridged')).json()).toEqual(
    expected
  );
  await env.DB.prepare(
    "UPDATE ghost_battle_summaries SET player_display_name='Previous' WHERE uploader_account_id=?1"
  )
    .bind(legacy)
    .run();
  expect(await byId(legacy)).toEqual(expected);
  expect(await byId(sdk)).toEqual(expected);
});

test.each([
  '/bot/players',
  '/bot/players?account_id=00000000-0000-0000-0000-000000000000',
  '/bot/players?account_id=9223372036854775808',
  '/bot/players?account_id=invalid',
  '/bot/players?name=x&account_id=123',
  '/bot/players?name=',
  '/bot/players?name=a&name=b',
  '/bot/bundles?account_id=a&extra=1',
  '/bot/bundles?account_id=a&after_bundle_id=x',
  '/bot/bundles?account_id=a&stored_from_ms=0',
  '/bot/bundles?account_id=a&stored_before_ms=9999999999999'
])('validates %s', async (path) => {
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
  const response = await request(path);
  expect(response.status).toBe(400);
  expect(await response.json()).toMatchObject({
    error: { code: 'invalid_query' }
  });
});
test('the Bot secret can be provisioned independently of the existing consumers', async () => {
  const response = await worker.fetch(
    new Request('https://test.invalid/bot/bundles?account_id=a'),
    { ...env, BOT_STATS_TOKEN: undefined }
  );
  expect(response.status).toBe(500);
  const existing = await worker.fetch(
    new Request('https://test.invalid/bundles', {
      headers: { Authorization: `Bearer ${env.BUNDLE_SYNC_TOKEN}` }
    }),
    { ...env, BOT_STATS_TOKEN: undefined }
  );
  expect(existing.status).toBe(400);
});

test('a request queued just before Beijing midnight retains its original seven-day start', async () => {
  const start = Date.parse('2026-11-10T00:00:00+08:00');
  const now = Date.parse('2026-11-17T00:02:00+08:00');
  vi.spyOn(Date, 'now').mockReturnValue(now);
  expect(
    (
      await request(
        `/bot/bundles?account_id=a&stored_from_ms=${start}&stored_before_ms=${now}`
      )
    ).status
  ).toBe(200);
});

test('rejects a start beyond seven days and the five-minute queue allowance', async () => {
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
  const start = NOW - 7 * 86_400_000 - 300_001;
  expect(
    (await request(`/bot/bundles?account_id=a&stored_from_ms=${start}`)).status
  ).toBe(400);
});
