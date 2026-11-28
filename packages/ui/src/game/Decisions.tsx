import { useMemo, type ReactNode } from 'react';
import { EnchantLabel, type GameCard } from './Card';
import { useCardCatalog } from './catalog';
import type { ReplayDayDiffCard } from './DayChanges';
import { FrameInspector } from './FrameInspector';
import { BattleOutcomeBadge } from './Decision';
import { VisitKindIcon } from './game-icons';
import type {
  MessageStreamLike,
  ReplayCardRef,
  ReplayMoment,
  ReplayPlacedCard,
  ReplayStep,
  ReplayVisit,
  StreamFrameLike
} from './replay-types';
import {
  MomentPanel,
  RunReplay,
  type MomentCombatView,
  type ReplayDayView
} from './RunReplay';
import { fillTerm } from './terms';
import { cardTiers, enchantments } from './types';

/** What a Run's own records say about one fight; display names and optional combat snapshots. */
export type ReplayBattle = {
  encounterId: string | null;
  opponentHero: string | null;
  /** Canonical hero id (e.g. `TheDragons`, `Mak`) used for hero icon lookup. */
  opponentHeroKey?: string | null;
  opponentName?: string | null;
  opponentRank?: string | null;
  opponentRankLabel?: string | null;
  opponentRating?: number | null;
  opponentLevel?: number | null;
  opponentBoard?: readonly ReplayPlacedCard[] | null;
  opponentSkills?: readonly ReplayCardRef[] | null;
  playerBoard?: readonly ReplayPlacedCard[] | null;
  playerSkills?: readonly ReplayCardRef[] | null;
  playerHero?: string | null;
  playerHeroKey?: string | null;
  playerName?: string | null;
  playerLevel?: number | null;
  day?: number | null;
  pvp?: boolean;
  outcome: 'win' | 'loss' | null;
};

function tierRank(tier: string | null): number {
  return tier == null
    ? -1
    : cardTiers.indexOf(tier as (typeof cardTiers)[number]);
}

function recordedEnchantment(step: ReplayStep): ReplayCardRef | null {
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

function presentPlaced(
  cards: readonly ReplayPlacedCard[] | null | undefined,
  display: (card: ReplayCardRef) => GameCard
) {
  return (
    cards?.map((c) => ({
      ...display(c),
      id: c.instanceId,
      slot: c.slot,
      size: c.size
    })) ?? null
  );
}

function presentSkills(
  cards: readonly ReplayCardRef[] | null | undefined,
  display: (card: ReplayCardRef) => GameCard
) {
  return (
    cards?.map((c) => ({
      ...display({ ...c, type: 'Skill' }),
      id: c.instanceId
    })) ?? null
  );
}

function presentMoment(
  moment: ReplayMoment,
  display: (card: ReplayCardRef) => GameCard
) {
  const s = moment.snapshot;
  return {
    board: presentPlaced(s?.board ?? null, display),
    stash: presentPlaced(s?.stash ?? null, display),
    skills: presentSkills(s?.skills ?? null, display),
    encounterId: moment.encounter?.instanceId ?? null,
    encounter: moment.encounter ? display(moment.encounter) : null,
    offer:
      moment.offer?.map((c) => ({
        card: display(c),
        id: c.instanceId,
        chosen: c.instanceId === moment.chosen,
        price: c.price
      })) ?? (moment.offer as null | undefined),
    gold: s?.gold ?? null,
    health: s?.health ?? null,
    level: s?.level ?? null
  };
}

/** Group visits chronologically by Day, attaching leading/mid-run `day === null` visits to their adjacent Day. */
function groupVisitsByDay(replay: readonly ReplayVisit[]) {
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

function playbackSteps({ visit, steps }: ReplayVisit) {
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

/** The whole Run replayed Day-by-Day and step by step; the panel shows the board or combat after the selected step. */
export function DecisionReplay({
  replay,
  battles,
  names,
  renderBattleActions
}: {
  replay: readonly ReplayVisit[];
  battles: ReadonlyMap<string, ReplayBattle>;
  /** The Run's own name for a card, from its Battle snapshots, for a card the catalog lacks. */
  names?: (templateId: string) => string | null;
  /** Optional product-specific actions for a battle (e.g. local video reveal/delete in installer). */
  renderBattleActions?: (battleId: string) => ReactNode;
}) {
  const { card, heroIcon, terms } = useCardCatalog();
  const labels = terms.replay;
  const display = useMemo(
    () => (c: ReplayCardRef) =>
      card({ ...c, name: c.templateId ? names?.(c.templateId) : null }),
    [card, names]
  );
  const monsterCard = useMemo(
    () => (battle: ReplayBattle | undefined) => {
      if (!battle?.encounterId || battle.pvp === true) return undefined;
      const id = battle.encounterId;
      return card({
        templateId: id,
        type: 'CombatEncounter',
        tier: null,
        enchant: null,
        name: names?.(id) ?? battle.opponentName
      });
    },
    [card, names]
  );

  const buildCombatView = useMemo(
    () =>
      (
        battleId: string | null,
        battle: ReplayBattle | undefined,
        encounter?: GameCard
      ): MomentCombatView | null => {
        if (!battle) return null;
        const hasSnapshot =
          battle.opponentBoard !== undefined ||
          battle.opponentSkills !== undefined ||
          battle.opponentName !== undefined;
        if (!hasSnapshot) return null;
        const oppKey = battle.opponentHeroKey ?? battle.opponentHero;
        const playerKey = battle.playerHeroKey ?? battle.playerHero;
        const opponentEncounter =
          battle.pvp === true ? undefined : (encounter ?? monsterCard(battle));
        return {
          opponentLabel: labels.opponent,
          opponentName: battle.opponentName ?? null,
          opponentHero: battle.opponentHero ?? null,
          opponentEncounter,
          opponentPortrait: heroIcon(oppKey, 'portrait'),
          opponentEmblem: heroIcon(oppKey, 'emblem'),
          opponentMeta:
            battle.pvp === false || opponentEncounter
              ? labels.kinds.monster
              : null,
          opponentRank: battle.opponentRank,
          opponentRankLabel: battle.opponentRankLabel,
          opponentRating: battle.opponentRating,
          opponentLevel: battle.opponentLevel,
          opponentBoard: presentPlaced(battle.opponentBoard, display),
          opponentSkills: presentSkills(battle.opponentSkills, display),
          outcome: battle.outcome ? (
            <BattleOutcomeBadge
              outcome={battle.outcome}
              label={terms[battle.outcome]}
            />
          ) : null,
          playerLabel: labels.player,
          playerName: battle.playerName ?? null,
          playerHero: battle.playerHero ?? null,
          playerPortrait: heroIcon(playerKey, 'portrait'),
          playerEmblem: heroIcon(playerKey, 'emblem'),
          playerLevel: battle.playerLevel,
          playerBoard: presentPlaced(battle.playerBoard, display),
          playerSkills: presentSkills(battle.playerSkills, display),
          actions: battleId ? renderBattleActions?.(battleId) : undefined
        };
      },
    [display, heroIcon, labels, monsterCard, renderBattleActions, terms]
  );

  const playback = useMemo(() => replay.map(playbackSteps), [replay]);
  const views = useMemo(() => {
    const verbText = { ...labels.kinds, ...labels.verbs };
    const formatPrice = (price: number) => fillTerm(labels.gold, { n: price });
    const delta = (value: number | null, template: string) => {
      if (!value) return null;
      const signed = value > 0 ? '+' + value : '−' + -value;
      return {
        positive: value > 0,
        text: fillTerm(template, { n: signed }),
        value: signed
      };
    };
    const resultView = (value: string | null) => {
      const enchant = enchantments.find((name) => name === value);
      const tier = cardTiers.find((name) => name === value);
      return {
        tierUpgrade: tier !== undefined,
        result: enchant ? (
          <EnchantLabel enchant={enchant} label={terms.enchantments[enchant]} />
        ) : tier ? (
          terms.tiers[tier]
        ) : (
          value
        )
      };
    };
    return replay.map(({ visit }, visitIndex) => {
      const steps = playback[visitIndex];
      const battle = battles.get(visit.battleId ?? '');
      const encounter = visit.encounter
        ? display(
            visit.kind === 'monster'
              ? { ...visit.encounter, type: 'CombatEncounter' }
              : visit.encounter
          )
        : monsterCard(battle);
      const oppKey = battle?.opponentHeroKey ?? battle?.opponentHero;
      const portraitArt =
        visit.kind === 'pvp' ? heroIcon(oppKey, 'portrait') : null;
      const title =
        encounter && visit.kind !== 'levelUp' && visit.kind !== 'pvp'
          ? fillTerm(
              visit.kind === 'monster' ? labels.fought : labels.visited,
              {
                name: encounter.name
              }
            )
          : labels.kinds[visit.kind];

      const remainingCards = (visit.remaining ?? []).filter(
        (c) => c.type !== 'EncounterStep'
      );
      const remaining = remainingCards.map((c) => ({
        id: c.instanceId,
        card: display(c),
        price: c.price !== null ? fillTerm(labels.gold, { n: c.price }) : null,
        priceValue: c.price ?? undefined
      }));
      const remainingLabel = remaining.length
        ? fillTerm(visit.kind === 'shop' ? labels.passedOver : labels.skipped, {
            n: remaining.length
          })
        : null;

      return {
        key: visit.battleId ?? visit.order,
        kind: visit.kind,
        day: visit.day === null ? null : fillTerm(terms.day, { n: visit.day }),
        title,
        encounter: visit.kind === 'pvp' ? undefined : encounter,
        portraitArt,
        opponent:
          visit.kind === 'pvp' && battle
            ? { name: battle.opponentName ?? null, hero: battle.opponentHero }
            : undefined,
        kindIcon: <VisitKindIcon kind={visit.kind} size={18} />,
        hour:
          visit.hour === null ? null : fillTerm(labels.hour, { n: visit.hour }),
        gold: delta(visit.gold, labels.net),
        health: delta(visit.health, labels.health),
        gap: visit.gap ? labels.undecoded : null,
        outcome: battle?.outcome && (
          <BattleOutcomeBadge
            outcome={battle.outcome}
            label={terms[battle.outcome]}
          />
        ),
        remainingLabel,
        remaining,
        steps: steps.map((step) => {
          const { result, tierUpgrade } = resultView(step.result);
          const rerolled = step.verb === 'rerolled';
          const offer = step.moment?.offer;
          const picked = step.status === null ? step.moment?.chosen : null;
          const alternatives = rerolled
            ? offer
            : step.verb === 'chose' ||
                step.verb === 'bought' ||
                step.verb === 'picked' ||
                step.verb === 'skill'
              ? offer?.filter((option) => option.instanceId !== picked)
              : undefined;
          const rerollCost = rerolled && step.status === null;
          const amount =
            step.amount && (rerollCost ? Math.abs(step.amount) : step.amount);
          const amountValue = amount
            ? amount < 0
              ? '−' + -amount
              : amount
            : undefined;
          return {
            verb:
              step.verb === 'moved' && step.count > 1
                ? fillTerm(labels.moves, { n: step.count })
                : verbText[step.verb],
            kind: step.verb,
            card: step.card && {
              card: display(step.card),
              title: step.card.templateId ?? step.card.instanceId
            },
            result,
            tierUpgrade,
            status: step.status && labels[step.status],
            amount:
              amountValue === undefined
                ? null
                : fillTerm(rerollCost ? labels.goldCost : labels.gold, {
                    n: amountValue
                  }),
            amountValue,
            alternatives: alternatives?.length
              ? {
                  label: rerolled
                    ? labels.rerollResults
                    : fillTerm(labels.alternatives, { n: alternatives.length }),
                  caption: rerolled
                    ? labels.rerollCaption
                    : labels.alternativesCaption,
                  options: alternatives.map((option) => ({
                    id: option.instanceId,
                    card: display(option),
                    price: option.price
                  })),
                  formatPrice
                }
              : undefined
          };
        })
      };
    });
  }, [
    replay,
    playback,
    battles,
    display,
    heroIcon,
    monsterCard,
    terms,
    labels
  ]);

  const { dayViews, dayBattles } = useMemo(() => {
    const groups = groupVisitsByDay(replay);
    if (!groups) return { dayViews: undefined, dayBattles: [] };

    let wins = 0;
    let losses = 0;
    let prevBoard: Map<string, ReplayCardRef> | null = null;
    let prevBoardDay: number | null = null;
    let prevSkills: Map<string, ReplayCardRef> | null = null;
    const matchedBattles: { id: string | null; battle?: ReplayBattle }[] = [];
    const out: ReplayDayView[] = [];

    for (const { day, visitIndices } of groups) {
      // Find this day's PvP battle (preferred for tab header and W-L) or fallback to any battle.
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
      matchedBattles.push({ id: pvpBattleId, battle: pvpBattle });

      if (pvpBattle?.outcome === 'win') wins += 1;
      else if (pvpBattle?.outcome === 'loss') losses += 1;

      // Latest snapshot stats & board/skills for this day.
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

      const added: ReplayDayDiffCard[] = [];
      const upgraded: ReplayDayDiffCard[] = [];
      const skillsGained: ReplayDayDiffCard[] = [];
      const removed: ReplayDayDiffCard[] = [];

      if (endBoard) {
        const currMap = new Map<string, ReplayCardRef>();
        for (const c of endBoard) {
          currMap.set(c.instanceId, c);
          if (prevBoard !== null) {
            const prior = prevBoard.get(c.instanceId);
            if (!prior) {
              const g = display(c);
              added.push({ id: c.instanceId, card: g, title: g.name });
            } else {
              if (tierRank(c.tier) > tierRank(prior.tier)) {
                const g = display(c);
                upgraded.push({ id: c.instanceId, card: g, title: g.name });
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
              const g = display(prior);
              removed.push({ id, card: g, title: g.name });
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
            const g = display({ ...c, type: 'Skill' });
            skillsGained.push({ id: c.instanceId, card: g, title: g.name });
          }
        }
        prevSkills = currSkills;
      }

      const oppKey = pvpBattle?.opponentHeroKey ?? pvpBattle?.opponentHero;
      out.push({
        key: `day-${day}`,
        label: fillTerm(terms.day, { n: day }),
        visitIndices,
        opponentLabel:
          pvpBattle?.opponentName ?? pvpBattle?.opponentHero ?? null,
        opponentEmblem: heroIcon(oppKey, 'emblem'),
        opponentRank: pvpBattle?.opponentRank,
        opponentRankLabel: pvpBattle?.opponentRankLabel,
        outcome: pvpBattle?.outcome ?? null,
        outcomeLabel: pvpBattle?.outcome ? terms[pvpBattle.outcome] : null,
        level: lastLevel,
        health: lastHealth,
        record: wins + losses > 0 ? `${wins}–${losses}` : null,
        added,
        upgraded,
        enchanted: Array.from(enchantChanges.values(), (c) => {
          const g = display(c);
          return { id: c.instanceId, card: g, title: g.name };
        }),
        skills: skillsGained,
        removed,
        actions: pvpBattleId ? renderBattleActions?.(pvpBattleId) : undefined
      });
    }

    return { dayViews: out, dayBattles: matchedBattles };
  }, [replay, battles, display, heroIcon, renderBattleActions, terms]);

  const dayLabels = useMemo(
    () => ({
      nav: labels.dayNav,
      previousDay: labels.previousDay,
      nextDay: labels.nextDay,
      added: labels.added,
      upgraded: labels.upgraded,
      enchanted: labels.verbs.enchanted,
      empty: labels.changesEmpty,
      skills: terms.skills,
      removed: labels.removed,
      level: labels.level,
      health: labels.healthTotal,
      record: labels.record
    }),
    [labels, terms.skills]
  );

  return (
    <RunReplay
      visits={views}
      days={dayViews}
      dayLabels={dayLabels}
      previous={labels.previous}
      next={labels.next}
      renderEmptyDay={(dayIndex) => {
        const entry = dayBattles[dayIndex];
        const dayView = dayViews?.[dayIndex];
        if (!entry?.battle || !dayView) return null;
        const combat = buildCombatView(entry.id, entry.battle);
        return (
          <MomentPanel
            formatPrice={(n) => fillTerm(labels.gold, { n })}
            labels={{ ...labels, skills: terms.skills }}
            context={dayView.label}
            title={labels.combat}
            action={{ kind: 'pvp', verb: labels.combat }}
            reroll={false}
            combat={combat}
            view={{
              board: presentPlaced(entry.battle.playerBoard, display),
              stash: null,
              skills: presentSkills(entry.battle.playerSkills, display),
              encounter: null,
              encounterId: null,
              offer: undefined,
              gold: null,
              health: null,
              level: entry.battle.playerLevel ?? null
            }}
          />
        );
      }}
      render={(v, s, context) => {
        const visit = replay[v].visit;
        const step = playback[v][s];
        const view = views[v];
        const row = view.steps[s];
        const subject = row.card?.card.name;
        const heading = {
          context,
          title: subject || row.verb,
          action: row
        };
        const battleId =
          step.verb === 'pvp' || step.verb === 'monster'
            ? visit.battleId
            : null;
        const matchedBattle = battleId ? battles.get(battleId) : undefined;
        const combat = battleId
          ? buildCombatView(
              battleId,
              matchedBattle,
              visit.kind === 'monster' ? view.encounter : undefined
            )
          : null;
        return (
          <MomentPanel
            formatPrice={(n) => fillTerm(labels.gold, { n })}
            labels={{ ...labels, skills: terms.skills }}
            {...heading}
            reroll={step.verb === 'rerolled'}
            showOffer={!row.alternatives}
            combat={combat}
            view={
              step.moment
                ? presentMoment(step.moment, display)
                : combat
                  ? {
                      board: presentPlaced(matchedBattle?.playerBoard, display),
                      stash: null,
                      skills: presentSkills(
                        matchedBattle?.playerSkills,
                        display
                      ),
                      encounter: null,
                      encounterId: null,
                      offer: undefined,
                      gold: null,
                      health: null,
                      level: matchedBattle?.playerLevel ?? null
                    }
                  : null
            }
          />
        );
      }}
    />
  );
}

/** The Run Message Stream's raw frames, readable and downloadable. */
export function StreamFrames<F extends StreamFrameLike = StreamFrameLike>({
  stream
}: {
  stream: MessageStreamLike<F>;
}) {
  const { terms } = useCardCatalog();
  return (
    <FrameInspector
      frames={stream.frames}
      read={(frame) => stream.readableFrame(frame)}
      exportFrames={() => stream.exportFrames()}
      labels={terms.replay}
    />
  );
}
