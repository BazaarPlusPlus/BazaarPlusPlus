import { writeFileSync } from 'node:fs';
import { buildDecisionReplay, decodeRunPayload } from '@bpp/runs';
import {
  FIXTURE_RUN_ID,
  streamRunPayload
} from '@bpp/runs/test/fixtures/run-stream';

const source = 'packages/runs/test/fixtures/run-stream.payload.b64';
const detail = await decodeRunPayload(streamRunPayload(), FIXTURE_RUN_ID);
const path = await buildDecisionReplay(detail);
const shop = path?.replay.find(
  ({ visit, steps }) =>
    visit.day === 1 &&
    visit.hour === 1 &&
    steps.filter((a) => a.verb === 'bought').length >= 2
);
if (!shop || !path) throw new Error('Expected two purchases in the first shop');
const { visit, steps } = shop;
const moments = steps
  .filter((a) => a.verb === 'bought')
  .slice(0, 2)
  .map(({ seq, verb, card, moment }) => {
    if (!moment?.snapshot) throw new Error('Missing snapshot at ' + seq);
    return {
      seq,
      action: verb,
      card: card?.templateId,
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

writeFileSync(
  'src/demo-data/replay.json',
  JSON.stringify({
    replay: path.replay,
    battles: [...path.presentation().battles],
    names: Object.fromEntries(detail.cardNames)
  }) + '\n'
);
