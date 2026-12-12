import { useEffect, useMemo, useState, type ReactNode } from 'react';
import {
  DayCard,
  DecisionReplay,
  StreamFrames,
  fillTerm,
  useCardCatalog
} from '@bazaarplusplus/ui/game';
import type { DecisionReplayData } from '@bpp/runs';
import { decisionDays, type EventBattle } from '@bpp/runs/decisions';
import { useI18n } from '../../i18n/LocaleProvider';
import type { HistoryBattleRow, HistoryRunDetail } from '../../types/backend';
import { formatHero } from './format';
import { localRun } from './local-run';

export function LocalDays({
  detail,
  empty,
  renderBattles,
  renderBattleActions
}: {
  detail: HistoryRunDetail;
  empty: ReactNode;
  renderBattles: (rows: (HistoryBattleRow | EventBattle)[]) => ReactNode;
  renderBattleActions?: (battleId: string) => ReactNode;
}) {
  const { t, locale } = useI18n();
  const { terms } = useCardCatalog();
  const input = useMemo(() => localRun(detail), [detail]);
  const [result, setResult] = useState<{
    input: typeof input;
    data: DecisionReplayData;
  }>();
  useEffect(() => {
    if (!input) return;
    let active = true;
    void input
      .buildReplay()
      .then((data) => {
        if (active) setResult({ input, data });
      })
      .catch(() => {
        if (active) setResult({ input, data: null });
      });
    return () => {
      active = false;
    };
  }, [input]);
  const data = result?.input === input ? result.data : undefined;
  const presentation = useMemo(
    () =>
      data?.presentation(
        (key) => formatHero(key, locale),
        locale === 'zh' ? input?.cardNamesZh : undefined
      ),
    [data, input, locale]
  );
  const fights = useMemo(
    () =>
      [...detail.battles, ...(input?.eventBattles ?? [])].sort(
        (a, b) => timeOf(a) - timeOf(b)
      ),
    [detail, input]
  );
  const days = decisionDays(fights, (b) => b.day);
  const failed = data === null || detail.decision_path.state === 'unreadable';
  return (
    <>
      {failed && <p role="status">{terms.replay.error}</p>}
      {data?.replay.length && presentation ? (
        <section className="bpp-panel flex flex-col gap-3 p-4">
          <h2 className="bpp-panel-title">{terms.replay.decisions}</h2>
          <DecisionReplay
            replay={data.replay}
            {...presentation}
            renderBattleActions={renderBattleActions}
          />
        </section>
      ) : (
        <>
          {!days.length && empty}
          <ol className="flex flex-col gap-3">
            {days.map(({ day, battles: rows }) => (
              <DayCard
                key={day ?? 'unknown'}
                title={
                  day === null
                    ? terms.replay.unknownDay
                    : fillTerm(terms.day, { n: day })
                }
                battles={renderBattles(rows)}
              />
            ))}
          </ol>
          {input && !failed && (
            <section className="bpp-panel flex flex-col gap-3 p-4">
              <h2 className="bpp-panel-title">{terms.replay.decisions}</h2>
              <p>
                {data === undefined
                  ? t('runDetailLoading')
                  : terms.replay.noVisits}
              </p>
            </section>
          )}
        </>
      )}
      {data && <StreamFrames stream={data.stream} />}
    </>
  );
}

function timeOf(b: HistoryBattleRow | EventBattle) {
  return 'battle_id' in b ? b.recorded_at_ms : b.recordedAtMs;
}
