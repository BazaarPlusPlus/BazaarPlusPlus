import type { EventBattle } from './decisions';
import type { CardSet, RunBattle, RunCard, RunDetail } from './run-payload';

export {
  decodeRunPayload,
  type CardSet,
  type RunBattle,
  type RunCard,
  type RunDetail
} from './run-payload';

function cardRef(card: RunCard) {
  return {
    attributes: card.attributes,
    instanceId: card.instanceId,
    templateId: card.templateId,
    size: card.size,
    tier: card.tier,
    enchant: card.enchant,
    type: card.type === 7 ? 'SocketEffect' : null,
    tag: null,
    price: null
  };
}

function board(set: CardSet) {
  if (set.status === 'missing') return null;
  return set.cards
    .filter((card) => card.type === 0 || card.type === 7)
    .map((card) => ({ ...cardRef(card), slot: card.slot ?? 0 }));
}

function skills(set: CardSet) {
  return set.status === 'missing' ? null : set.cards.map(cardRef);
}

type ReplayRun = Pick<
  RunDetail,
  'hero' | 'stream' | 'streamOmitted' | 'platform' | 'markers' | 'cardNames'
> & { battles: readonly (RunBattle | EventBattle)[] };

/** Decode the stream once per Run. Only a recorded stream needs the Game Message Schema. */
export async function buildDecisionReplay(run: ReplayRun) {
  if (!run.stream || run.streamOmitted) return null;
  const { buildDecisionPath } = await import('./message-stream/decision-path');
  const { replay, stream } = await buildDecisionPath({
    stream: run.stream,
    platform: run.platform,
    markers: run.markers
  });

  function projectBattle(
    battle: RunBattle | EventBattle,
    heroName?: (key: string) => string
  ) {
    const { encounterId, day, pvp, outcome } = battle;
    // Local event rows have no snapshot. An absent opponentBoard and a
    // recorded snapshot with a missing opponentBoard render differently.
    if (!('source' in battle))
      return { encounterId, opponentHero: null, day, pvp, outcome };
    return {
      encounterId,
      opponentHero:
        battle.opponentHero && heroName
          ? heroName(battle.opponentHero)
          : battle.opponentHero,
      opponentHeroKey: heroName ? battle.opponentHero : undefined,
      opponentName: battle.opponentName,
      opponentRank: battle.opponentRank,
      opponentRating: battle.opponentRating,
      opponentLevel: battle.opponentLevel,
      opponentBoard: board(battle.opponentHand),
      opponentSkills: skills(battle.opponentSkills),
      playerBoard: board(battle.hand),
      playerSkills: skills(battle.skills),
      playerHero: run.hero && heroName ? heroName(run.hero) : run.hero,
      playerHeroKey: heroName ? run.hero : undefined,
      playerName: battle.playerName,
      playerLevel: battle.playerLevel,
      day,
      pvp,
      outcome
    };
  }

  return {
    replay,
    stream,
    /** Prepare the display fields for the current language without reading frames again. */
    presentation(
      heroName?: (key: string) => string,
      cardNames: ReadonlyMap<string, string> = run.cardNames
    ) {
      return {
        battles: new Map(
          run.battles.map((battle) => [
            battle.id,
            projectBattle(battle, heroName)
          ])
        ),
        names: (id: string) => cardNames.get(id.toLowerCase()) ?? null
      };
    }
  };
}

export type DecisionReplayData = Awaited<
  ReturnType<typeof buildDecisionReplay>
>;
