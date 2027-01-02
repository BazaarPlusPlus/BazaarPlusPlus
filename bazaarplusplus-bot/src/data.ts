import {
  publishedCardSource,
  readCatalogIndex
} from '../../packages/ui/catalog';
import { UserError, type Names } from './commands';
import type { Env } from './env';
import type { BuildSnapshot, BundleRef, HeroSnapshot } from './model';

const CDN = 'https://cdn.bazaarplusplus.com';
const METRICS = `${CDN}/metrics/v6`;
const JSON_CACHE_TTL_MS = 5 * 60 * 1000;
const JSON_CACHE_MAX_ENTRIES = 9;
const SQLITE_IN_CHUNK_SIZE = 90;
const jsonCache = new Map<string, { expiresAt: number; value: unknown }>();
let cacheFetch: typeof fetch | undefined;
let cacheEpoch = 0;

function resetJsonCacheIfFetchChanged() {
  if (cacheFetch === globalThis.fetch) return;
  clearDataCache();
  cacheFetch = globalThis.fetch;
}

export function clearDataCache() {
  jsonCache.clear();
  cacheEpoch++;
}

function abortReason(signal: AbortSignal): unknown {
  return (
    signal.reason ?? new DOMException('The operation was aborted', 'AbortError')
  );
}

export async function json<T>(
  url: string,
  signal: AbortSignal,
  token?: string
): Promise<T> {
  const response = await fetch(url, {
    signal,
    headers: token ? { Authorization: `Bearer ${token}` } : undefined
  });
  if (!response.ok) throw new Error(`Data request failed (${response.status})`);
  return response.json<T>();
}

export async function cachedJson<T>(
  url: string,
  signal: AbortSignal,
  ttlMs = JSON_CACHE_TTL_MS,
  transform: (value: unknown) => T = (value) => value as T
): Promise<T> {
  resetJsonCacheIfFetchChanged();
  if (signal.aborted) throw abortReason(signal);
  const key = url;
  const now = Date.now();
  const cached = jsonCache.get(key);
  if (cached && cached.expiresAt > now) {
    jsonCache.delete(key);
    jsonCache.set(key, cached);
    return cached.value as T;
  }
  if (cached) jsonCache.delete(key);
  const epoch = cacheEpoch;
  return json<unknown>(url, signal)
    .then(transform)
    .then((value) => {
      if (epoch !== cacheEpoch) return value;
      jsonCache.delete(key);
      jsonCache.set(key, {
        value,
        expiresAt: Date.now() + ttlMs
      });
      while (jsonCache.size > JSON_CACHE_MAX_ENTRIES)
        jsonCache.delete(jsonCache.keys().next().value as string);
      return value;
    });
}

export const names = (signal: AbortSignal) =>
  cachedJson<Names>(`${CDN}/mod-data/zh-names/zh-names.json`, signal);
export const heroes = (signal: AbortSignal) =>
  cachedJson<HeroSnapshot>(`${METRICS}/heroes/latest.json`, signal);
export type CardArt = ReturnType<typeof readCatalogIndex>['cards'];
export const CARD_ART = publishedCardSource.base.slice(0, -1);
export const cardArt = (signal: AbortSignal) =>
  cachedJson(
    `${CARD_ART}/index.json`,
    signal,
    undefined,
    (index) => readCatalogIndex(index).cards
  );
export const builds = (signal: AbortSignal) =>
  cachedJson<BuildSnapshot>(`${METRICS}/builds/latest.json`, signal);
interface Player {
  account_id: string;
  display_name: string;
}
export function isLegacyUuid(id: string) {
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(
    id
  );
}
export function isSdkAccountId(id: string) {
  return (
    /^[1-9][0-9]{0,18}$/.test(id) && BigInt(id) <= 9_223_372_036_854_775_807n
  );
}
export function isZeroUuid(id: string) {
  return id.toLowerCase() === '00000000-0000-0000-0000-000000000000';
}
function preferUniqueSdk(candidates: readonly Player[]): Player | null {
  if (candidates.length < 2) return null;
  const others = candidates.filter((p) => !isLegacyUuid(p.account_id));
  return others.length === 1 && isSdkAccountId(others[0].account_id)
    ? others[0]
    : null;
}

interface BundlePage {
  window: { stored_from_ms: number; stored_before_ms: number };
  items: BundleRef[];
  next_after: { stored_at_ms: number; bundle_id: string } | null;
}

const PROCESSING_TTL_MS = 5 * 60 * 1000;
// Cover both the webhook signature window and the queue lifetime.
const DONE_TTL_MS = 10 * 60 * 1000;

export async function claimMessage(
  db: D1Database,
  messageId: string,
  nowMs: number
): Promise<boolean> {
  const row = await db
    .prepare(`
      INSERT INTO seen_messages(message_id, state, expires_at_ms)
      VALUES (?1, 'processing', ?2)
      ON CONFLICT(message_id) DO UPDATE
        SET state = 'processing', expires_at_ms = excluded.expires_at_ms
        WHERE seen_messages.expires_at_ms <= ?3
      RETURNING message_id
    `)
    .bind(messageId, nowMs + PROCESSING_TTL_MS, nowMs)
    .first();
  return row !== null;
}

export async function completeMessage(
  db: D1Database,
  messageId: string,
  nowMs: number
): Promise<void> {
  await db.batch([
    db
      .prepare(
        "UPDATE seen_messages SET state = 'done', expires_at_ms = ?2 WHERE message_id = ?1"
      )
      .bind(messageId, nowMs + DONE_TTL_MS),
    db
      .prepare(`
        DELETE FROM seen_messages
        WHERE message_id IN (
          SELECT message_id FROM seen_messages
          WHERE expires_at_ms <= ?1
          ORDER BY expires_at_ms ASC
          LIMIT 50
        )
      `)
      .bind(nowMs)
  ]);
}

export async function releaseMessage(
  db: D1Database,
  messageId: string
): Promise<void> {
  await db
    .prepare(
      "DELETE FROM seen_messages WHERE message_id = ?1 AND state = 'processing'"
    )
    .bind(messageId)
    .run();
}

export async function recordGroup(
  db: D1Database,
  groupOpenid: string,
  active: boolean,
  atMs: number
): Promise<void> {
  await db
    .prepare(
      'INSERT INTO groups(group_openid, active, first_seen_at_ms, last_seen_at_ms) VALUES (?1, ?2, ?3, ?3) ON CONFLICT(group_openid) DO UPDATE SET active = CASE WHEN excluded.last_seen_at_ms >= groups.last_seen_at_ms THEN excluded.active ELSE groups.active END, last_seen_at_ms = MAX(groups.last_seen_at_ms, excluded.last_seen_at_ms)'
    )
    .bind(groupOpenid, active ? 1 : 0, atMs)
    .run();
}
export class Data {
  constructor(
    private readonly env: Env,
    private readonly signal: AbortSignal
  ) {}
  private get<T>(path: string, parameters: Record<string, string | number>) {
    const url = new URL(path, this.env.SERVER_ORIGIN);
    for (const [k, v] of Object.entries(parameters))
      url.searchParams.set(k, String(v));
    return json<T>(url.href, this.signal, this.env.BOT_STATS_TOKEN);
  }
  page(
    account: string,
    from: number,
    before: number,
    cursor?: BundlePage['next_after']
  ) {
    return this.get<BundlePage>('/bot/bundles', {
      account_id: account,
      stored_from_ms: from,
      stored_before_ms: before,
      ...(cursor
        ? {
            after_stored_at_ms: cursor.stored_at_ms,
            after_bundle_id: cursor.bundle_id
          }
        : {})
    });
  }
  players(query: { name: string } | { account_id: string }) {
    return this.get<{ players: Player[]; has_more: boolean }>(
      '/bot/players',
      query
    );
  }
  async upgradeLegacyBinding(
    oldId: string,
    newId: string,
    displayName?: string
  ) {
    await this.env.DB.prepare(
      'UPDATE bindings SET account_id=?2, display_name=COALESCE(?3, display_name) WHERE account_id=?1'
    )
      .bind(oldId, newId, displayName ?? null)
      .run();
  }
  async bind(
    member: string,
    name: string,
    from: number,
    before: number
  ): Promise<string> {
    let player: Player;
    if (name.startsWith('account:')) {
      const id = name.slice(8);
      if (isZeroUuid(id) || !/^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$/.test(id))
        throw new UserError('游戏账号 ID 格式不正确。');
      const found = await this.players({ account_id: id }).catch(() => null);
      player = found?.players?.[0] ?? { account_id: id, display_name: id };
      if (!(await this.page(player.account_id, from, before)).items.length)
        throw new UserError('这个账号最近7天没有上传记录，请先完成一局。');
    } else {
      const found = await this.players({ name });
      if (!found.players.length)
        throw new UserError(
          '最近7天没有找到这个游戏名。请确认拼写并完成一局；名字索引未收录时，可用「绑定 account:游戏账号ID」。'
        );
      const choice =
        found.players.length === 1
          ? found.players[0]
          : preferUniqueSdk(found.players);
      if (found.has_more || !choice)
        throw new UserError(
          `有多个同名账号，请用「绑定 account:账号ID」选择：\n${found.players.map((p) => p.account_id).join('\n')}`
        );
      player = choice;
    }
    await this.env.DB.prepare(
      'INSERT INTO bindings(member_openid, account_id, display_name) VALUES (?1, ?2, ?3) ON CONFLICT(member_openid) DO UPDATE SET account_id=excluded.account_id, display_name=excluded.display_name'
    )
      .bind(member, player.account_id, player.display_name)
      .run();
    return `已绑定 ${player.display_name}。其他人现在可以查询这个账号。发送「战绩」查看，发送「解绑」解除。`;
  }
  async unbind(member: string): Promise<string> {
    await this.env.DB.prepare('DELETE FROM bindings WHERE member_openid=?1')
      .bind(member)
      .run();
    return '已解除你的绑定。';
  }
  async resolve(member: string, name?: string): Promise<Player> {
    if (!name) {
      const player = await this.env.DB.prepare(
        'SELECT account_id, display_name FROM bindings WHERE member_openid=?1'
      )
        .bind(member)
        .first<Player>();
      if (!player)
        throw new UserError(
          '先 @我 发送「绑定 游戏名」，之后 @我 就能查战绩。'
        );
      return player;
    }
    let candidates: Player[];
    let recentIds = new Set<string>();
    if (name.startsWith('account:'))
      candidates = [{ account_id: name.slice(8), display_name: name }];
    else {
      const [recent, saved] = await Promise.all([
        this.players({ name }),
        this.env.DB.prepare(
          'SELECT DISTINCT account_id, display_name FROM bindings WHERE display_name=?1'
        )
          .bind(name)
          .all<Player>()
      ]);
      recentIds = new Set(recent.players.map((p) => p.account_id));
      candidates = [
        ...new Map(
          [...saved.results, ...recent.players].map((p) => [p.account_id, p])
        ).values()
      ];
    }
    if (!candidates.length) throw new UserError('这个玩家没有绑定，不能查询。');
    const chunks: string[][] = [];
    for (let i = 0; i < candidates.length; i += SQLITE_IN_CHUNK_SIZE) {
      chunks.push(
        candidates.slice(i, i + SQLITE_IN_CHUNK_SIZE).map((p) => p.account_id)
      );
    }
    const results = await Promise.all(
      chunks.map((chunk) => {
        const placeholders = chunk.map((_, idx) => `?${idx + 1}`).join(', ');
        return this.env.DB.prepare(
          `SELECT DISTINCT account_id FROM bindings WHERE account_id IN (${placeholders})`
        )
          .bind(...chunk)
          .all<{ account_id: string }>();
      })
    );
    const boundIds = new Set<string>();
    for (const rows of results) {
      for (const row of rows.results) boundIds.add(row.account_id);
    }
    const visible = candidates.filter((p) => boundIds.has(p.account_id));
    if (!visible.length) throw new UserError('这个玩家没有绑定，不能查询。');
    if (visible.length > 1) {
      const active = visible.filter((p) => recentIds.has(p.account_id));
      if (active.length === 1) return active[0];
      const sdk = preferUniqueSdk(active.length ? active : visible);
      if (sdk) return sdk;
      throw new UserError(
        `有多个已绑定的同名玩家，请使用「战绩 account:账号ID」：\n${visible.map((p) => p.account_id).join('\n')}`
      );
    }
    return visible[0];
  }
}
