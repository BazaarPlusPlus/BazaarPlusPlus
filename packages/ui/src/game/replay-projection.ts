import type { ReplayBattle } from './Decisions';
import type { ReplayCardRef, ReplayStep, ReplayVisit } from './replay-types';
import { cardTiers, enchantments } from './types';

export function tierRank(tier: string | null): number {
  return tier == null
    ? -1
    : cardTiers.indexOf(tier as (typeof cardTiers)[number]);
}

export function recordedEnchantment(step: ReplayStep): ReplayCardRef | null {
  const before = step.card;
  if (step.verb !== 'enchanted' || step.status !== null || !before) return null;

  const snapshot = step.moment?.snapshot;
  const sameCard = (card: ReplayCardRef) =>
    card.instanceId === before.instanceId;
  const after =
    snapshot?.board?.find(sameCard) ?? snapshot?.stash?.find(sameCard);
  const enchant =
    enchantments.find((name) => name === step.result) ??
    enchantments.find(
      (name) => name === after?.enchant && name !== before.enchant
    );
  return enchant ? { ...(after ?? before), enchant } : null;
}

/** Group visits chronologically by Day, attaching leading/mid-run `day === null` visits to their adjacent Day. */
export function groupVisitsByDay(replay: readonly ReplayVisit[]) {
  const firstNumbered =
    replay.find((r) => r.visit.day !== null)?.visit.day ?? null;
  if (firstNumbered === null) return null;
  const order: number[] = [];
  const byDay = new Map<number, number[]>();
  let currentDay = firstNumbered;
  replay.forEach((rv, index) => {
    if (rv.visit.day !== null) currentDay = rv.visit.day;
    let bucket = byDay.get(currentDay);
    if (!bucket) {
      bucket = [];
      byDay.set(currentDay, bucket);
      order.push(currentDay);
    }
    bucket.push(index);
  });
  return order.map((day) => ({ day, visitIndices: byDay.get(day) ?? [] }));
}

export function playbackSteps({ visit, steps }: ReplayVisit) {
  if (visit.kind !== 'pvp') return steps;
  const battle = steps.findIndex(
    (step) => step.verb === 'pvp' && step.status === null
  );
  if (battle < 0) return steps;
  return steps.filter(
    (step, index) =>
      index >= battle ||
      step.verb !== 'chose' ||
      step.card?.type !== 'PvpEncounter' ||
      step.status !== null ||
      step.result !== null ||
      step.amount !== null
  );
}

export type ProjectedDay = {
  day: number;
  visitIndices: readonly number[];
  pvpBattleId: string | null;
  pvpBattle?: ReplayBattle;
  wins: number;
  losses: number;
  record: string | null;
  level: number | null;
  health: number | null;
  added: readonly ReplayCardRef[];
  upgraded: readonly ReplayCardRef[];
  enchanted: readonly ReplayCardRef[];
  skills: readonly ReplayCardRef[];
  removed: readonly ReplayCardRef[];
};

/** Pure non-JSX projection of Day tabs, W–L records, and end-of-day board/skill diffs. */
export function projectDayViews(
  replay: readonly ReplayVisit[],
  battles: ReadonlyMap<string, ReplayBattle>
): ProjectedDay[] | null {
  const groups = groupVisitsByDay(replay);
  if (!groups) return null;

  let wins = 0;
  let losses = 0;
  let prevBoard: Map<string, ReplayCardRef> | null = null;
  let prevBoardDay: number | null = null;
  let prevSkills: Map<string, ReplayCardRef> | null = null;
  const out: ProjectedDay[] = [];

  for (const { day, visitIndices } of groups) {
    let pvpBattleId: string | null = null;
    let pvpBattle: ReplayBattle | undefined;
    for (const vi of visitIndices) {
      const v = replay[vi].visit;
      if (!v.battleId) continue;
      const b = battles.get(v.battleId);
      if (b && (v.kind === 'pvp' || b.pvp)) {
        pvpBattleId = v.battleId;
        pvpBattle = b;
      }
    }
    if (!pvpBattle) {
      for (const [id, b] of battles) {
        if (b.day === day && b.pvp !== false) {
          pvpBattleId = id;
          pvpBattle = b;
          break;
        }
      }
    }

    if (pvpBattle?.outcome === 'win') wins += 1;
    else if (pvpBattle?.outcome === 'loss') losses += 1;

    let lastLevel: number | null = pvpBattle?.playerLevel ?? null;
    let lastHealth: number | null = null;
    let endBoard: readonly ReplayCardRef[] | null =
      pvpBattle?.playerBoard ?? null;
    let endSkills: readonly ReplayCardRef[] | null =
      pvpBattle?.playerSkills ?? null;
    const enchantChanges = new Map<string, ReplayCardRef>();

    for (const vi of visitIndices) {
      for (const s of replay[vi].steps) {
        const enchanted = recordedEnchantment(s);
        if (enchanted) enchantChanges.set(enchanted.instanceId, enchanted);
        const snap = s.moment?.snapshot;
        if (!snap) continue;
        if (snap.level !== null) lastLevel = snap.level;
        if (snap.health !== null) lastHealth = snap.health;
        if (!pvpBattle?.playerBoard && snap.board) endBoard = snap.board;
        if (!pvpBattle?.playerSkills && snap.skills) endSkills = snap.skills;
      }
    }

    const added: ReplayCardRef[] = [];
    const upgraded: ReplayCardRef[] = [];
    const skillsGained: ReplayCardRef[] = [];
    const removed: ReplayCardRef[] = [];

    if (endBoard) {
      const currMap = new Map<string, ReplayCardRef>();
      for (const c of endBoard) {
        currMap.set(c.instanceId, c);
        if (prevBoard !== null) {
          const prior = prevBoard.get(c.instanceId);
          if (!prior) {
            added.push(c);
          } else {
            if (tierRank(c.tier) > tierRank(prior.tier)) {
              upgraded.push(c);
            }
            if (
              prevBoardDay === day - 1 &&
              c.enchant !== prior.enchant &&
              enchantments.some((name) => name === c.enchant) &&
              !enchantChanges.has(c.instanceId)
            ) {
              enchantChanges.set(c.instanceId, c);
            }
          }
        }
      }
      if (prevBoard !== null) {
        for (const [id, prior] of prevBoard) {
          if (!currMap.has(id)) {
            removed.push(prior);
          }
        }
      }
      prevBoard = currMap;
      prevBoardDay = day;
    }

    if (endSkills) {
      const currSkills = new Map<string, ReplayCardRef>();
      for (const c of endSkills) {
        currSkills.set(c.instanceId, c);
        if (prevSkills === null || !prevSkills.has(c.instanceId)) {
          skillsGained.push(c);
        }
      }
      prevSkills = currSkills;
    }

    out.push({
      day,
      visitIndices,
      pvpBattleId,
      pvpBattle,
      wins,
      losses,
      record: wins + losses > 0 ? `${wins}–${losses}` : null,
      level: lastLevel,
      health: lastHealth,
      added,
      upgraded,
      enchanted: Array.from(enchantChanges.values()),
      skills: skillsGained,
      removed
    });
  }

  return out;
}
