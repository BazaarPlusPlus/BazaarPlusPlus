import {
  DecisionReplay,
  type ReplayBattle,
  type ReplayVisit
} from '@bazaarplusplus/ui/game';
import fixture from '../demo-data/replay.json';

const replay: readonly ReplayVisit[] = fixture.replay as ReplayVisit[];
const battles = new Map<string, ReplayBattle>(
  fixture.battles as [string, ReplayBattle][]
);
const names: Record<string, string> = fixture.names;

export default function Replay() {
  return (
    <DecisionReplay
      replay={replay}
      battles={battles}
      names={(id) => names[id] ?? null}
    />
  );
}
