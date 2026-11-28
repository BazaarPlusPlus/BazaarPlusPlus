import {
  decodeRunPayload,
  type CardSet,
  type RunCard
} from '../../bazaarplusplus-site/src/features/runs/run-payload.ts';
import { buildDecisionPath } from '../../packages/runs/message-stream/decision-path';
import { FIXTURE_RUN_ID } from '../../bazaarplusplus-site/tools/run-fixture/build.ts';
import { readFileSync, writeFileSync } from 'node:fs';
import type { ReplayBattle, ReplayCardRef } from '@bazaarplusplus/ui/game';

const source = 'bazaarplusplus-site/test/fixtures/run-stream.payload.b64';
const detail = await decodeRunPayload(
  Buffer.from(readFileSync('../' + source, 'utf8'), 'base64'),
  FIXTURE_RUN_ID
);
const path = await buildDecisionPath(detail);
const visit = path?.visits.find(
  (v) =>
    v.day === 1 &&
    v.hour === 1 &&
    v.actions.filter((a) => a.verb === 'bought').length >= 2
);
if (!visit || !path)
  throw new Error('Expected two purchases in the first shop');
const moments = visit.actions
  .filter((a) => a.verb === 'bought')
  .slice(0, 2)
  .map((action) => {
    const seq = action.order;
    const moment = path.moments.get(seq);
    if (!moment?.snapshot) throw new Error('Missing snapshot at ' + seq);
    return {
      seq,
      action: action.verb,
      card: action.card?.templateId,
      snapshot: moment.snapshot,
      frame: path.stream.readableFrame(path.stream.frame(seq)!)
    };
  });
writeFileSync(
  'src/demo-data/run.json',
  JSON.stringify(
    { source, day: visit.day, hour: visit.hour, kind: visit.kind, moments },
    null,
    2
  ) + '\n'
);

function cardRef(card: RunCard): ReplayCardRef {
  return {
    instanceId: card.instanceId,
    templateId: card.templateId,
    size: card.size,
    tier: card.tier,
    enchant: card.enchant,
    type: null,
    tag: null,
    price: null
  };
}

function board(set: CardSet) {
  return set.status === 'missing'
    ? null
    : set.cards
        .filter((card) => card.type === 0)
        .map((card) =>
          Object.assign(cardRef(card), {
            slot: card.slot ?? 0,
            size: card.size
          })
        );
}

function skills(set: CardSet) {
  return set.status === 'missing' ? null : set.cards.map(cardRef);
}

const battles = detail.battles.map((battle): [string, ReplayBattle] => [
  battle.id,
  {
    encounterId: battle.encounterId,
    opponentHero: battle.opponentHero,
    opponentName: battle.opponentName,
    opponentRank: battle.opponentRank,
    opponentRating: battle.opponentRating,
    opponentLevel: battle.opponentLevel,
    opponentBoard: board(battle.opponentHand),
    opponentSkills: skills(battle.opponentSkills),
    playerBoard: board(battle.hand),
    playerSkills: skills(battle.skills),
    playerHero: detail.hero,
    playerName: battle.playerName,
    playerLevel: battle.playerLevel,
    day: battle.day,
    pvp: battle.pvp,
    outcome: battle.outcome
  }
]);

writeFileSync(
  'src/demo-data/replay.json',
  JSON.stringify({
    replay: path.replay,
    battles,
    names: Object.fromEntries(detail.cardNames)
  }) + '\n'
);
