import {
  isZeroUuid,
  validBundleId,
  validIdentifier,
  ZERO_UUID
} from '../bundle/manifest';
import type { Env } from '../env';
import { apiError } from '../errors';
import { oneQueryValue } from '../http/request';
import type { BotBundlesResponse, BotPlayersResponse } from '../http/schemas';
import { createBundleDownloadSigner, signDownloadPage } from '../presigner';
import { isLegacyUuid, isSdkInt64AccountId } from './game-account-verifier';

const DAY = 86_400_000;
const PAGE_SIZE = 100;
const recentStart = (now: number, days: number) =>
  Math.floor((now + DAY / 3) / DAY) * DAY - DAY / 3 - (days - 1) * DAY;
function query(request: Request, allowed: string[]): URLSearchParams {
  const values = new URL(request.url).searchParams;
  for (const key of values.keys()) {
    if (!allowed.includes(key))
      throw apiError('invalid_query', `Unknown query parameter: ${key}`);
    oneQueryValue(values, key, false);
  }
  return values;
}
function integer(value: string | null, fallback: number): number {
  if (value === null) return fallback;
  if (
    !/^(0|[1-9][0-9]*)$/.test(value) ||
    !Number.isSafeInteger(Number(value))
  ) {
    throw apiError('invalid_query', 'Expected a non-negative safe integer');
  }
  return Number(value);
}
async function resolveLinkedGameIds(
  db: D1Database,
  gameAccountId: string
): Promise<{ canonicalId: string; linkedIds: readonly string[] }> {
  const { results } = await db
    .prepare(`
    SELECT a.game_account_id AS canonical, gi.game_account_id AS identity
    FROM bpp_accounts a
    LEFT JOIN bpp_account_game_identities gi ON gi.account_id = a.account_id
    WHERE a.account_id = COALESCE(
      (SELECT account_id FROM bpp_accounts WHERE game_account_id = ?1),
      (SELECT account_id FROM bpp_account_game_identities WHERE game_account_id = ?1)
    )
  `)
    .bind(gameAccountId)
    .all<{ canonical: string | null; identity: string | null }>();
  const canonicalId = results[0]?.canonical ?? gameAccountId;
  const ids = [
    canonicalId,
    gameAccountId,
    ...results.map((row) => row.identity)
  ];
  return {
    canonicalId,
    linkedIds: [
      ...new Set(
        ids.filter((id): id is string => id !== null && !isZeroUuid(id))
      )
    ]
  };
}

function uploaderFilter(ids: readonly string[]) {
  return ids.length === 1 ? '= ?1' : `IN (${ids.map(() => '?').join(', ')})`;
}

async function playerById(
  db: D1Database,
  id: string,
  now: number
): Promise<BotPlayersResponse> {
  const { canonicalId, linkedIds } = await resolveLinkedGameIds(db, id);
  const { results } = await db
    .prepare(`
    SELECT COALESCE(
      (SELECT g.player_display_name
       FROM bundles b INDEXED BY idx_bundles_uploader_stored
       JOIN ghost_battle_summaries g INDEXED BY idx_ghost_summaries_bundle ON g.bundle_id = b.bundle_id
       WHERE b.uploader_account_id ${uploaderFilter(linkedIds)}
         AND b.stored_at_ms >= ? AND b.stored_at_ms < ? AND g.player_display_name <> ''
       ORDER BY b.stored_at_ms DESC, b.bundle_id DESC LIMIT 1),
      (SELECT game_user_name FROM bpp_accounts WHERE game_account_id = ?)
    ) AS display_name
  `)
    .bind(...linkedIds, recentStart(now, 7), now, canonicalId)
    .all<{ display_name: string | null }>();
  const display_name = results[0]?.display_name;
  return {
    players: display_name ? [{ account_id: canonicalId, display_name }] : [],
    has_more: false
  };
}

export async function findBotPlayers(
  request: Request,
  env: Env
): Promise<BotPlayersResponse> {
  const values = query(request, ['name', 'account_id']);
  if (values.has('name') === values.has('account_id'))
    throw apiError('invalid_query', 'Supply exactly one of name or account_id');
  const id = values.get('account_id');
  if (
    id !== null &&
    (isZeroUuid(id) || !(isLegacyUuid(id) || isSdkInt64AccountId(id)))
  )
    throw apiError('invalid_query', 'Invalid account_id');
  const name = values.get('name')?.trim();
  if (id === null && (!name || name.length > 128))
    throw apiError('invalid_query', 'name must contain 1–128 characters');
  const now = Date.now();
  try {
    if (id !== null) return await playerById(env.DB, id, now);
    const rows = await env.DB.prepare(`
      SELECT COALESCE(a.game_account_id, g.uploader_account_id) AS account_id, g.player_display_name AS display_name
      FROM ghost_battle_summaries g INDEXED BY idx_ghost_player_name
      JOIN bundles b ON b.bundle_id = g.bundle_id
      LEFT JOIN bpp_account_game_identities gi ON gi.game_account_id = g.uploader_account_id
      LEFT JOIN bpp_accounts a ON a.account_id = gi.account_id
      WHERE g.player_display_name = ?1 AND b.stored_at_ms >= ?2 AND b.stored_at_ms < ?3
        AND lower(g.uploader_account_id) != '${ZERO_UUID}'
        AND COALESCE(a.game_account_id, g.uploader_account_id) != '${ZERO_UUID}'
      GROUP BY COALESCE(a.game_account_id, g.uploader_account_id) ORDER BY 1 LIMIT 21
    `)
      .bind(name, recentStart(now, 7), now)
      .all<{ account_id: string; display_name: string }>();
    return {
      players: rows.results.slice(0, 20),
      has_more: rows.results.length > 20
    };
  } catch {
    throw apiError('storage_unavailable', 'Player name index query failed');
  }
}
export async function collectBotBundles(
  request: Request,
  env: Env
): Promise<BotBundlesResponse> {
  const values = query(request, [
    'account_id',
    'stored_from_ms',
    'stored_before_ms',
    'after_stored_at_ms',
    'after_bundle_id'
  ]);
  const account = oneQueryValue(values, 'account_id', true);
  if (!account || !validIdentifier(account) || isZeroUuid(account))
    throw apiError('invalid_query', 'Invalid account_id');
  const now = Date.now();
  const from = integer(values.get('stored_from_ms'), recentStart(now, 3));
  const before = integer(values.get('stored_before_ms'), now);
  if (from < now - 7 * DAY - 5 * 60_000 || from >= before || before > now)
    throw apiError(
      'invalid_query',
      'Candidate window exceeds seven days plus five minutes of queue time'
    );
  const cursorTime = values.get('after_stored_at_ms');
  const cursorId = values.get('after_bundle_id');
  if ((cursorTime === null) !== (cursorId === null))
    throw apiError('invalid_query', 'Both keyset fields are required');
  const after = integer(cursorTime, from);
  if (
    after < from ||
    after >= before ||
    (cursorId !== null && !validBundleId(cursorId))
  )
    throw apiError('invalid_query', 'Invalid keyset position');
  let rows: {
    bundle_id: string;
    run_id: string;
    uploader_account_id: string;
    stored_at_ms: number;
    object_key: string;
    sha256: string;
  }[];
  try {
    const { linkedIds } = await resolveLinkedGameIds(env.DB, account);
    // Stored-time candidates include late uploads. The bot filters by decoded Run end time.
    const result = await env.DB.prepare(`
      SELECT bundle_id, run_id, uploader_account_id, stored_at_ms, object_key, bundle_sha256 AS sha256
      FROM bundles INDEXED BY idx_bundles_uploader_stored
      WHERE uploader_account_id ${uploaderFilter(linkedIds)} AND stored_at_ms >= ? AND stored_at_ms < ?
        AND (stored_at_ms, bundle_id) > (?, ?)
      ORDER BY stored_at_ms, bundle_id LIMIT ?
    `)
      .bind(...linkedIds, from, before, after, cursorId ?? '', PAGE_SIZE + 1)
      .all<(typeof rows)[number]>();
    rows = result.results;
  } catch {
    throw apiError('storage_unavailable', 'Player Bundle query failed');
  }
  const page = rows.slice(0, PAGE_SIZE);
  const downloads = await signDownloadPage(
    createBundleDownloadSigner(env),
    page.map((row) => row.object_key),
    now,
    'Bundle URL signing failed'
  );
  const last = page.at(-1);
  return {
    window: { stored_from_ms: from, stored_before_ms: before },
    items: page.map((row, i) => ({
      bundle_id: row.bundle_id,
      run_id: row.run_id,
      uploader_account_id: row.uploader_account_id,
      stored_at_ms: row.stored_at_ms,
      sha256: row.sha256,
      download_url: downloads[i].url,
      download_expires_at_ms: downloads[i].expiresAtMs
    })),
    next_after:
      rows.length > PAGE_SIZE && last
        ? { stored_at_ms: last.stored_at_ms, bundle_id: last.bundle_id }
        : null
  };
}
