import {
  isZeroUuid,
  type ValidatedBattleProjection,
  type ValidatedBundleDescriptor
} from '../bundle/manifest';
import type { Env } from '../env';
import { GHOST_LOOKBACK_MS } from '../limits';
import { requireCodeSecret } from './account-service';
import { enqueueGhostNotification } from './ghost-push';
import { parseBearerToken, verifyGhostSessionToken } from './ghost-session';

const MAX_GHOST_NOTIFICATIONS_PER_BUNDLE = 15;
const GHOST_PUSH_PAIR_COOLDOWN_MS = 6 * 60 * 60 * 1000;
const MAX_FUTURE_SKEW_MS = 5 * 60 * 1000;

type UploadSession =
  | { verified: true; accountId: string }
  | {
      verified: false;
      reason:
        | 'unauthenticated'
        | 'invalid_session'
        | 'account_mismatch'
        | 'secret_unconfigured';
    };

export async function verifyOptionalUploadSession(
  request: Request,
  env: Env,
  expectedUploaderAccountId: string,
  nowMs: number
): Promise<UploadSession> {
  const bearer = parseBearerToken(request);
  if (!bearer.present) return { verified: false, reason: 'unauthenticated' };
  let secret: string;
  try {
    secret = requireCodeSecret(env);
  } catch {
    return { verified: false, reason: 'secret_unconfigured' };
  }
  const session =
    bearer.token === null
      ? null
      : await verifyGhostSessionToken(secret, bearer.token, nowMs).catch(
          () => null
        );
  if (!session || isZeroUuid(session.gameAccountId))
    return { verified: false, reason: 'invalid_session' };
  if (session.gameAccountId !== expectedUploaderAccountId)
    return { verified: false, reason: 'account_mismatch' };
  return { verified: true, accountId: session.gameAccountId };
}

type Battle = ValidatedBattleProjection;

function newestFirst(a: Battle, b: Battle): number {
  return (
    b.recorded_at_ms - a.recorded_at_ms ||
    (a.battle_id > b.battle_id ? -1 : a.battle_id < b.battle_id ? 1 : 0)
  );
}

function latestRoundFirst(a: Battle, b: Battle): number {
  return b.day - a.day || b.hour - a.hour || newestFirst(a, b);
}

export async function enqueueApprovedBundleNotifications(
  db: D1Database,
  descriptor: ValidatedBundleDescriptor,
  insertedBattleIds: readonly string[],
  nowMs: number
) {
  const inserted = new Set(insertedBattleIds);
  const byOpponent = new Map<string, Battle>();
  for (const battle of descriptor.battles) {
    const opponent = battle.opponent.account_id;
    if (
      !inserted.has(battle.battle_id) ||
      isZeroUuid(opponent) ||
      opponent === descriptor.uploaderAccountId ||
      battle.recorded_at_ms > nowMs + MAX_FUTURE_SKEW_MS ||
      battle.recorded_at_ms + GHOST_LOOKBACK_MS <= nowMs
    )
      continue;
    const previous = byOpponent.get(opponent);
    if (!previous || latestRoundFirst(battle, previous) < 0)
      byOpponent.set(opponent, battle);
  }

  const approved = [...byOpponent.values()]
    .sort(newestFirst)
    .slice(0, MAX_GHOST_NOTIFICATIONS_PER_BUNDLE);
  const counts = {
    enqueued: 0,
    duplicate: 0,
    cooledDown: 0,
    rejected: inserted.size - approved.length
  };
  for (const battle of approved) {
    const recent = await db
      .prepare(
        `SELECT 1 FROM ghost_inbox
       WHERE receiver_account_id = ?1
         AND uploader_account_id = ?2
         AND created_at_ms > ?3
       LIMIT 1`
      )
      .bind(
        battle.opponent.account_id,
        descriptor.uploaderAccountId,
        nowMs - GHOST_PUSH_PAIR_COOLDOWN_MS
      )
      .first();
    if (recent !== null) {
      counts.cooledDown++;
      continue;
    }
    const result = await enqueueGhostNotification(
      db,
      {
        source: 'bundle_ingest',
        eventKey: `bundle:${descriptor.bundleId}:${battle.battle_id}`,
        uploaderAccountId: descriptor.uploaderAccountId,
        battleId: battle.battle_id,
        bundleId: descriptor.bundleId
      },
      nowMs
    );
    counts[result.status]++;
  }
  return counts;
}
