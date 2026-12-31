import {
  isZeroUuid,
  ZERO_UUID,
  type ValidatedBundleDescriptor
} from '../bundle/manifest';
import { BUNDLE_PREFIX_BYTES } from '../bundle/prefix';
import { apiError, type HttpError } from '../errors';
import type { BundleReceipt } from '../http/schemas';
import { logEvent } from '../observability';

export type CommitOutcome =
  | {
      kind: 'stored';
      insertedBattleIds: readonly string[];
      receipt: BundleReceipt;
    }
  | { kind: 'duplicate'; receipt: BundleReceipt }
  | { kind: 'conflict'; reason: ConflictReason };

type ConflictReason = 'bundle_id_conflict' | 'run_already_bundled';

export interface CommitTimes {
  availableAtMs: number;
  storedAtMs: number;
}

interface ExistingBundleRow {
  bundle_id: string;
  run_id: string;
  bundle_sha256: string;
}

type StatementName =
  | 'insert_bundle'
  | 'insert_ghost'
  | 'eligible_uploaders'
  | 'insert_uploader';

interface NamedStatement {
  name: StatementName;
  statement: D1PreparedStatement;
  read?: 'inserted' | 'eligible_uploaders';
}

interface EligibilityPlan {
  selfEligibleCount: number;
  otherOpponentCounts: Map<string, number>;
  otherOpponentIds: string[];
}

const SQLITE_IN_CHUNK_SIZE = 90;

const ELIGIBILITY_PREDICATE = `
  lower(json_extract(value, '$.opponent.account_id')) != '${ZERO_UUID}'
  AND (
    json_extract(value, '$.opponent.account_id') = ?2
    OR EXISTS (
      SELECT 1 FROM bundle_uploaders
      WHERE player_account_id = json_extract(value, '$.opponent.account_id')
    )
  )`;

function planEligibility(
  descriptor: ValidatedBundleDescriptor
): EligibilityPlan {
  let selfEligibleCount = 0;
  const otherOpponentCounts = new Map<string, number>();
  for (const battle of descriptor.battles) {
    const opponentId = battle.opponent.account_id;
    if (isZeroUuid(opponentId)) continue;
    if (opponentId === descriptor.uploaderAccountId) {
      selfEligibleCount += 1;
    } else {
      otherOpponentCounts.set(
        opponentId,
        (otherOpponentCounts.get(opponentId) ?? 0) + 1
      );
    }
  }
  return {
    selfEligibleCount,
    otherOpponentCounts,
    otherOpponentIds: [...otherOpponentCounts.keys()]
  };
}

function receipt(
  outcome: BundleReceipt['outcome'],
  bundleId: string,
  runId: string
): BundleReceipt {
  return { bundle_id: bundleId, run_id: runId, outcome };
}

export function conflictError(reason: ConflictReason): HttpError {
  return reason === 'bundle_id_conflict'
    ? apiError(reason, 'Bundle ID already has different bytes')
    : apiError(reason, 'Run already belongs to another Bundle');
}

function decideFromExisting(
  descriptor: ValidatedBundleDescriptor,
  digest: string,
  bundle: ExistingBundleRow | null,
  runBundleId: string | null
): CommitOutcome | null {
  if (bundle !== null) {
    return bundle.bundle_sha256 === digest
      ? {
          kind: 'duplicate',
          receipt: receipt('duplicate', bundle.bundle_id, bundle.run_id)
        }
      : { kind: 'conflict', reason: 'bundle_id_conflict' };
  }
  if (runBundleId !== null && runBundleId !== descriptor.bundleId) {
    return { kind: 'conflict', reason: 'run_already_bundled' };
  }
  return null;
}

export async function inspectExistingBundle(
  db: D1Database,
  descriptor: ValidatedBundleDescriptor,
  digest: string
): Promise<CommitOutcome | null> {
  const [bundle, run] = await Promise.all([
    db
      .prepare(
        `SELECT bundle_id, run_id, bundle_sha256 FROM bundles WHERE bundle_id = ?1`
      )
      .bind(descriptor.bundleId)
      .first<ExistingBundleRow>(),
    db
      .prepare(`SELECT bundle_id FROM bundles WHERE run_id = ?1`)
      .bind(descriptor.runId)
      .first<{ bundle_id: string }>()
  ]);
  return decideFromExisting(
    descriptor,
    digest,
    bundle ?? null,
    run?.bundle_id ?? null
  );
}

function buildStatements(
  db: D1Database,
  descriptor: ValidatedBundleDescriptor,
  digest: string,
  times: CommitTimes,
  eligibility: EligibilityPlan,
  uploaderVerified: boolean
): NamedStatement[] {
  const battles = JSON.stringify(descriptor.battles);
  const run = descriptor.runProjection;
  const integrity = descriptor.environmentIntegrity;
  const statements: NamedStatement[] = [
    {
      name: 'insert_bundle',
      statement: db
        .prepare(
          `INSERT INTO bundles (
            bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
            object_bytes, client_created_at_ms, stored_at_ms, available_at_ms, has_screenshot,
            hero, victories, losses, prestige, final_player_rank, final_player_rating,
            final_player_rating_delta, final_player_peak_rating, ended_at_ms, run_offset, run_length, uploader_verified,
            integrity_verdict, integrity_reasons, integrity_minisign
          ) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10,
            ?11, ?12, ?13, ?14, ?15, ?16, ?17, ?18, ?19, ?20, ?21, ?22, ?23, ?24, ?25)`
        )
        .bind(
          descriptor.bundleId,
          descriptor.runId,
          descriptor.uploaderAccountId,
          descriptor.objectKey,
          digest,
          descriptor.objectBytes,
          descriptor.createdAtMs,
          times.storedAtMs,
          times.availableAtMs,
          descriptor.screenshot === null ? 0 : 1,
          run?.hero ?? null,
          run?.victories ?? null,
          run?.losses ?? null,
          run?.prestige ?? null,
          run?.final_player_rank ?? null,
          run?.final_player_rating ?? null,
          run?.final_player_rating_delta ?? null,
          run?.final_player_peak_rating ?? null,
          run?.ended_at_ms ?? null,
          BUNDLE_PREFIX_BYTES +
            descriptor.manifestBytes +
            descriptor.run.offset,
          descriptor.run.length,
          uploaderVerified ? 1 : 0,
          integrity?.verdict ?? null,
          integrity ? JSON.stringify(integrity.findings) : null,
          integrity ? Number(integrity.has_minisign_verification) : null
        )
    },
    {
      name: 'insert_ghost',
      read: 'inserted',
      statement: db
        .prepare(
          `INSERT INTO ghost_battle_summaries (
            uploader_account_id, battle_id, bundle_id, opponent_account_id,
            recorded_at_ms, is_final_battle, day, hour, result, winner_combatant_id,
            player_display_name, player_hero_name, opponent_hero_name, player_rank, player_rating,
            opponent_level, opponent_prestige, opponent_victories, object_key
          )
          SELECT ?2,
                 json_extract(value, '$.battle_id'),
                 ?3,
                 json_extract(value, '$.opponent.account_id'),
                 json_extract(value, '$.recorded_at_ms'),
                 CASE json_extract(value, '$.is_final_battle') WHEN 1 THEN 1 ELSE 0 END,
                 json_extract(value, '$.day'),
                 json_extract(value, '$.hour'),
                 json_extract(value, '$.result'),
                 json_extract(value, '$.winner_combatant_id'),
                 json_extract(value, '$.player.display_name'),
                 json_extract(value, '$.player.hero_name'),
                 json_extract(value, '$.opponent.hero_name'),
                 json_extract(value, '$.player.rank'),
                 json_extract(value, '$.player.rating'),
                 json_extract(value, '$.opponent.level'),
                 json_extract(value, '$.opponent.prestige'),
                 json_extract(value, '$.opponent.victories'),
                 ?4
          FROM json_each(?1)
          WHERE ${ELIGIBILITY_PREDICATE}
          ON CONFLICT(uploader_account_id, battle_id) DO NOTHING
          RETURNING battle_id`
        )
        .bind(
          battles,
          descriptor.uploaderAccountId,
          descriptor.bundleId,
          descriptor.objectKey
        )
    }
  ];

  for (
    let offset = 0;
    offset < eligibility.otherOpponentIds.length;
    offset += SQLITE_IN_CHUNK_SIZE
  ) {
    const chunk = eligibility.otherOpponentIds.slice(
      offset,
      offset + SQLITE_IN_CHUNK_SIZE
    );
    const placeholders = chunk.map((_, index) => `?${index + 1}`).join(', ');
    statements.push({
      name: 'eligible_uploaders',
      read: 'eligible_uploaders',
      statement: db
        .prepare(
          `SELECT player_account_id
           FROM bundle_uploaders
           WHERE player_account_id IN (${placeholders})`
        )
        .bind(...chunk)
    });
  }

  // Legacy clients can upload real runs without a known account.
  if (isZeroUuid(descriptor.uploaderAccountId)) return statements;

  statements.push({
    name: 'insert_uploader',
    statement: db
      .prepare(
        `INSERT INTO bundle_uploaders (player_account_id)
         VALUES (?1) ON CONFLICT(player_account_id) DO NOTHING`
      )
      .bind(descriptor.uploaderAccountId)
  });

  return statements;
}

function readProjection(
  statements: readonly NamedStatement[],
  results: readonly D1Result[],
  eligibility: EligibilityPlan
): { eligible: number; insertedBattleIds: string[] } {
  let eligible = eligibility.selfEligibleCount;
  const insertedBattleIds: string[] = [];
  for (const [index, definition] of statements.entries()) {
    const result = results[index];
    if (definition.read === 'eligible_uploaders') {
      for (const row of (result?.results ?? []) as Array<{
        player_account_id?: unknown;
      }>) {
        if (typeof row.player_account_id === 'string') {
          eligible +=
            eligibility.otherOpponentCounts.get(row.player_account_id) ?? 0;
        }
      }
    } else if (definition.read === 'inserted') {
      for (const row of result.results as { battle_id: string }[])
        insertedBattleIds.push(row.battle_id);
    }
  }
  return { eligible, insertedBattleIds };
}

export async function commitBundle(
  db: D1Database,
  descriptor: ValidatedBundleDescriptor,
  digest: string,
  times: CommitTimes,
  uploaderVerified = false
): Promise<CommitOutcome> {
  const eligibility = planEligibility(descriptor);
  const statements = buildStatements(
    db,
    descriptor,
    digest,
    times,
    eligibility,
    uploaderVerified
  );
  let results: D1Result[];
  try {
    results = await db.batch(statements.map(({ statement }) => statement));
  } catch {
    try {
      const existing = await inspectExistingBundle(db, descriptor, digest);
      if (existing !== null) return existing;
    } catch {
      // The stable commit failure below owns read-after-failure errors too.
    }
    throw apiError('storage_unavailable', 'Bundle index commit failed');
  }

  const projection = readProjection(statements, results, eligibility);
  if (projection.insertedBattleIds.length < projection.eligible) {
    logEvent('bundle.projection.duplicate', {
      bundle_id: descriptor.bundleId,
      dropped: projection.eligible - projection.insertedBattleIds.length
    });
  }
  return {
    kind: 'stored',
    insertedBattleIds: projection.insertedBattleIds,
    receipt: receipt('stored', descriptor.bundleId, descriptor.runId)
  };
}
