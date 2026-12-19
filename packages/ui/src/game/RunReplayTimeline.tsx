import {
  memo,
  useMemo,
  useSyncExternalStore,
  type KeyboardEvent,
  type ReactNode
} from 'react';
import { Button } from '../Button';
import { DayChanges, type ReplayDayDiffCard } from './DayChanges';
import {
  BattleOutcomeBadge,
  DecisionHour,
  DecisionRow,
  type ReplayStepView,
  type ReplayVisitView
} from './Decision';
import { RunStat } from './RunStat';
import { ChevronLeftIcon, ChevronRightIcon } from './game-icons';

export type ReplayDayView = {
  key: string;
  label: string;
  /** Indices into `visits` that belong to this day, in chronological order. */
  visitIndices: readonly number[];
  opponentLabel?: string | null;
  opponentEmblem?: string | null;
  opponentRank?: string | null;
  opponentRankLabel?: string | null;
  outcome?: 'win' | 'loss' | null;
  outcomeLabel?: string | null;
  level?: string | number | null;
  health?: string | number | null;
  record?: string | null;
  added?: readonly ReplayDayDiffCard[];
  upgraded?: readonly ReplayDayDiffCard[];
  enchanted?: readonly ReplayDayDiffCard[];
  skills?: readonly ReplayDayDiffCard[];
  removed?: readonly ReplayDayDiffCard[];
  actions?: ReactNode;
  /** The host marks this day, such as one with a key moment. */
  highlighted?: boolean;
};

export type ReplayDayLabels = {
  nav: string;
  previousDay: string;
  nextDay: string;
  added: string;
  upgraded: string;
  enchanted?: string;
  empty?: string;
  skills: string;
  removed: string;
  level?: string;
  health?: string;
  record?: string;
};

export type ReplayStore = {
  get: () => number;
  set: (index: number, moved?: boolean) => void;
  subscribe: (listener: () => void) => () => void;
  /** Whether the last change came from the step keys or the panel buttons; reading clears it. */
  takeMoved: () => boolean;
};

export function DaySummaryBar({
  day,
  labels,
  hasPrevious,
  hasNext,
  onPrevious,
  onNext
}: {
  day: ReplayDayView;
  labels: ReplayDayLabels;
  hasPrevious: boolean;
  hasNext: boolean;
  onPrevious: () => void;
  onNext: () => void;
}) {
  return (
    <div className="bpp-day-summary">
      <h3 className="bpp-day-summary-label">{day.label}</h3>
      <div className="bpp-day-summary-head">
        <div className="bpp-day-summary-meta">
          {day.outcome && day.outcomeLabel && (
            <BattleOutcomeBadge
              outcome={day.outcome}
              label={day.outcomeLabel}
            />
          )}
          {day.level != null && (
            <RunStat kind="level" value={day.level} label={labels.level} />
          )}
          {day.health != null && (
            <RunStat kind="health" value={day.health} label={labels.health} />
          )}
          {day.record && (
            <RunStat kind="record" value={day.record} label={labels.record} />
          )}
        </div>
        <div className="bpp-day-summary-nav">
          {day.actions}
          <Button
            variant="ghost"
            size="icon-sm"
            type="button"
            disabled={!hasPrevious}
            aria-label={labels.previousDay}
            title={labels.previousDay}
            onClick={onPrevious}
            icon={<ChevronLeftIcon size={15} />}
          />
          <Button
            variant="ghost"
            size="icon-sm"
            type="button"
            disabled={!hasNext}
            aria-label={labels.nextDay}
            title={labels.nextDay}
            onClick={onNext}
            icon={<ChevronRightIcon size={15} />}
          />
        </div>
      </div>
      <DayChanges key={day.key} changes={day} labels={labels} />
    </div>
  );
}

function groupVisitHours(
  visits: readonly ReplayVisitView[],
  visitIndices: readonly number[],
  showDayHeadings: boolean
) {
  const groups: {
    day: string | null;
    hour: string | null;
    indices: number[];
  }[] = [];
  let day: string | null = null;
  let previous: ReplayVisitView | undefined;
  for (const index of visitIndices) {
    const visit = visits[index];
    const group = groups.at(-1);
    const sameHour =
      group &&
      visit.day !== null &&
      visit.hour !== null &&
      visit.day === previous?.day &&
      visit.hour === previous.hour;
    if (sameHour) {
      group.indices.push(index);
    } else {
      groups.push({
        day: showDayHeadings && visit.day !== day ? visit.day : null,
        hour: visit.hour,
        indices: [index]
      });
    }
    if (visit.day !== null) day = visit.day;
    previous = visit;
  }
  return groups;
}

export const Timeline = memo(function Timeline({
  visits,
  visitIndices,
  visitFirstStep,
  showDayHeadings,
  store,
  prefix,
  last
}: {
  visits: readonly ReplayVisitView[];
  visitIndices: readonly number[];
  visitFirstStep: readonly number[];
  showDayHeadings: boolean;
  store: ReplayStore;
  prefix: string;
  last: number;
}) {
  const hours = useMemo(
    () => groupVisitHours(visits, visitIndices, showDayHeadings),
    [visits, visitIndices, showDayHeadings]
  );
  return (
    <ol className="bpp-replay-steps">
      {hours.map(({ day, hour, indices }) => {
        const renderStep = (
          step: ReplayStepView,
          visitIndex: number,
          stepIndex: number,
          summary?: ReactNode
        ) => {
          const index = visitFirstStep[indices[visitIndex]] + stepIndex;
          return (
            <Step
              key={index}
              step={step}
              index={index}
              last={last}
              store={store}
              prefix={prefix}
              summary={summary}
            />
          );
        };
        return (
          <DecisionHour
            key={visits[indices[0]].key}
            day={day}
            hour={hour}
            visits={indices.map((index) => visits[index])}
            renderStep={renderStep}
            renderBattle={renderStep}
          />
        );
      })}
    </ol>
  );
});

const Step = memo(function Step({
  step,
  index,
  last,
  store,
  prefix,
  summary
}: {
  step: ReplayStepView;
  index: number;
  last: number;
  store: ReplayStore;
  prefix: string;
  summary?: ReactNode;
}) {
  const current = useSyncExternalStore(
    store.subscribe,
    () => store.get() === index,
    () => store.get() === index
  );
  const control = {
    id: prefix + '-' + index,
    'aria-controls': prefix,
    'aria-current': current || undefined,
    tabIndex: current ? 0 : -1,
    onClick: () => store.set(index),
    onKeyDown: (event: KeyboardEvent<HTMLButtonElement>) => {
      if (event.key !== 'ArrowUp' && event.key !== 'ArrowDown') return;
      event.preventDefault();
      const to = index + (event.key === 'ArrowUp' ? -1 : 1);
      if (to >= 0 && to <= last) store.set(to, true);
    }
  };
  return summary ? (
    <button
      type="button"
      className="bpp-moment-button bpp-visit-head bpp-pvp-summary"
      {...control}
    >
      <span className="bpp-pvp-summary-body">{summary}</span>
      <ChevronRightIcon size={15} />
    </button>
  ) : (
    <DecisionRow
      step={step}
      control={{
        ...control,
        'aria-label': [step.verb, step.card?.card.name]
          .filter(Boolean)
          .join(' · ')
      }}
    />
  );
});
