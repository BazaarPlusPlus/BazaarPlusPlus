import { useMemo, type ReactNode } from 'react';
import { EnchantLabel, type GameCard } from './Card';
import { liveCardStats } from './encounter-logic';
import { useCardCatalog, useEncounterCatalog } from './catalog';
import type { ReplayDayDiffCard } from './DayChanges';
import { FrameInspector } from './FrameInspector';
import { BattleOutcomeBadge, type DecisionOptionHighlight } from './Decision';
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
import { playbackSteps, projectDayViews } from './replay-projection';
import {
  MomentPanel,
  RunReplay,
  type MomentCombatView,
  type ReplayDayView,
  type ReplayJumpTarget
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

function presentPlaced(
  cards: readonly ReplayPlacedCard[] | null | undefined,
  display: (card: ReplayCardRef) => GameCard
) {
  return (
    cards?.map((c) => ({
      ...display(c),
      stats: liveCardStats(c.attributes),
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

/** One step as `DecisionReplay` shows it: positions after `playbackSteps`. */
export type ReplayStepContext = {
  visitIndex: number;
  stepIndex: number;
  visit: ReplayVisit;
  step: ReplayStep;
};

/** Host marks for one step and for its offered options, keyed by `instanceId`. */
export type ReplayStepAnnotation = {
  annotations?: ReactNode;
  options?: ReadonlyMap<
    string,
    {
      badge?: ReactNode;
      meta?: string | null;
      highlight?: DecisionOptionHighlight;
    }
  >;
};

/** The whole Run replayed Day-by-Day and step by step; the panel shows the board or combat after the selected step. */
export function DecisionReplay({
  replay,
  battles,
  names,
  renderBattleActions,
  jumpTarget,
  highlightedDays,
  annotateStep,
  className
}: {
  replay: readonly ReplayVisit[];
  battles: ReadonlyMap<string, ReplayBattle>;
  /** The Run's own name for a card, from its Battle snapshots, for a card the catalog lacks. */
  names?: (templateId: string) => string | null;
  /** Optional product-specific actions for a battle (e.g. local video reveal/delete in installer). */
  renderBattleActions?: (battleId: string) => ReactNode;
  /** Selects a step from outside, by visit and `playbackSteps` position. */
  jumpTarget?: ReplayJumpTarget | null;
  /** Day numbers whose tab carries a mark. */
  highlightedDays?: ReadonlySet<number>;
  /** Host marks for a step; keep it stable, as it rebuilds every step view. */
  annotateStep?: (context: ReplayStepContext) => ReplayStepAnnotation | null;
  className?: string;
}) {
  const { card, heroIcon, terms } = useCardCatalog();
  // Battle snapshots and older runs can identify an encounter only by template ID.
  const { encounters, stepIds } = useEncounterCatalog();
  const labels = terms.replay;
  const display = useMemo(
    () => (c: ReplayCardRef) => {
      const id = c.templateId?.toLowerCase() ?? '';
      return card({
        ...c,
        type:
          (!c.type || c.type === 'EventEncounter') && stepIds?.has(id)
            ? 'EncounterStep'
            : c.type,
        tier: c.tier ?? encounters?.[id]?.tier ?? null,
        name: c.templateId ? names?.(c.templateId) : null
      });
    },
    [card, encounters, names, stepIds]
  );
  const monsterCard = useMemo(
    () => (battle: ReplayBattle | undefined) => {
      if (!battle?.encounterId || battle.pvp === true) return undefined;
      const id = battle.encounterId;
      return card({
        templateId: id,
        type: 'CombatEncounter',
        tier: encounters?.[id.toLowerCase()]?.tier ?? null,
        enchant: null,
        name: names?.(id) ?? battle.opponentName
      });
    },
    [card, encounters, names]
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
    return replay.map((entry, visitIndex) => {
      const { visit } = entry;
      const steps = playback[visitIndex];
      const battle = battles.get(visit.battleId ?? '');
      const encounter = visit.encounter
        ? display(
            visit.kind === 'monster' && visit.encounter.type !== 'EncounterStep'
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
        steps: steps.map((step, stepIndex) => {
          const { result, tierUpgrade } = resultView(step.result);
          const marks = annotateStep?.({
            visitIndex,
            stepIndex,
            visit: entry,
            step
          });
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
            annotations: marks?.annotations,
            alternatives: alternatives?.length
              ? {
                  label: rerolled
                    ? labels.rerollResults
                    : fillTerm(labels.alternatives, { n: alternatives.length }),
                  caption: rerolled
                    ? labels.rerollCaption
                    : labels.alternativesCaption,
                  options: alternatives.map((option) => {
                    const mark = marks?.options?.get(option.instanceId);
                    return {
                      id: option.instanceId,
                      card: display(option),
                      price: option.price,
                      badge: mark?.badge,
                      meta: mark?.meta,
                      highlight: mark?.highlight
                    };
                  }),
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
    labels,
    annotateStep
  ]);

  const { dayViews, dayBattles } = useMemo(() => {
    const projected = projectDayViews(replay, battles);
    if (!projected) return { dayViews: undefined, dayBattles: [] };

    const toDiff = (c: ReplayCardRef): ReplayDayDiffCard => {
      const g = display(c);
      return { id: c.instanceId, card: g, title: g.name };
    };
    const toSkillDiff = (c: ReplayCardRef): ReplayDayDiffCard => {
      const g = display({ ...c, type: 'Skill' });
      return { id: c.instanceId, card: g, title: g.name };
    };

    const matchedBattles = projected.map((d) => ({
      id: d.pvpBattleId,
      battle: d.pvpBattle
    }));
    const out: ReplayDayView[] = projected.map((d) => {
      const oppKey = d.pvpBattle?.opponentHeroKey ?? d.pvpBattle?.opponentHero;
      return {
        key: `day-${d.day}`,
        label: fillTerm(terms.day, { n: d.day }),
        visitIndices: d.visitIndices,
        opponentLabel:
          d.pvpBattle?.opponentName ?? d.pvpBattle?.opponentHero ?? null,
        opponentEmblem: heroIcon(oppKey, 'emblem'),
        opponentRank: d.pvpBattle?.opponentRank,
        opponentRankLabel: d.pvpBattle?.opponentRankLabel,
        outcome: d.pvpBattle?.outcome ?? null,
        outcomeLabel: d.pvpBattle?.outcome ? terms[d.pvpBattle.outcome] : null,
        level: d.level,
        health: d.health,
        record: d.record,
        added: d.added.map(toDiff),
        upgraded: d.upgraded.map(toDiff),
        enchanted: d.enchanted.map(toDiff),
        skills: d.skills.map(toSkillDiff),
        removed: d.removed.map(toDiff),
        highlighted: highlightedDays?.has(d.day) ?? false,
        actions: d.pvpBattleId
          ? renderBattleActions?.(d.pvpBattleId)
          : undefined
      };
    });

    return { dayViews: out, dayBattles: matchedBattles };
  }, [
    replay,
    battles,
    display,
    heroIcon,
    renderBattleActions,
    terms,
    highlightedDays
  ]);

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
      className={className}
      visits={views}
      days={dayViews}
      dayLabels={dayLabels}
      previous={labels.previous}
      next={labels.next}
      jumpTarget={jumpTarget}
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
