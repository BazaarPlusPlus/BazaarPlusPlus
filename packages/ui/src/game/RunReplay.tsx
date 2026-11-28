import {
  memo,
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type KeyboardEvent,
  type ReactNode
} from 'react';
import { Button } from '../Button';
import { Board, SkillStrip } from './Board';
import { CardChip, type GameCard } from './Card';
import { DayChanges, type ReplayDayDiffCard } from './DayChanges';
import {
  BattleOutcomeBadge,
  DecisionAction,
  DecisionHour,
  DecisionRow,
  type ReplayStepView,
  type ReplayVisitView
} from './Decision';
import { EncounterTile } from './EncounterTile';
import { RunStat } from './RunStat';
import {
  BattleOutcomeIcon,
  CheckCircleIcon,
  ChevronDownIcon,
  ChevronLeftIcon,
  ChevronRightIcon
} from './game-icons';
import type { CardSize } from './types';

export type ReplayDayView = {
  key: string;
  label: string;
  /** Indices into `visits` that belong to this day, in chronological order. */
  visitIndices: readonly number[];
  opponentLabel?: string | null;
  opponentEmblem?: string | null;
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

type Store = {
  get: () => number;
  set: (index: number, moved?: boolean) => void;
  subscribe: (listener: () => void) => () => void;
  /** Whether the last change came from the step keys or the panel buttons; reading clears it. */
  takeMoved: () => boolean;
};
function createStore(): Store {
  let active = 0;
  let movedLast = false;
  const listeners = new Set<() => void>();
  const store: Store = {
    get: () => active,
    set(index, moved = false) {
      movedLast = moved;
      if (index === active) return;
      active = index;
      for (const listener of listeners) listener();
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    takeMoved() {
      const moved = movedLast;
      movedLast = false;
      return moved;
    }
  };
  return store;
}

/**
 * One Run as a sequence of steps: every encounter choice, buy, sell, move and battle in
 * stream order, grouped under the visit it happened in. When `days` is supplied, renders a
 * Day-by-Day switcher and summary bar so each day is scanned cleanly without losing global
 * step navigation.
 */
export function RunReplay({
  visits,
  render,
  previous,
  next,
  days,
  dayLabels,
  renderEmptyDay
}: {
  visits: readonly ReplayVisitView[];
  /** The panel for one step, by visit and step position. */
  render: (visit: number, step: number) => ReactNode;
  previous: string;
  next: string;
  days?: readonly ReplayDayView[];
  dayLabels?: ReplayDayLabels;
  /** Optional right-hand panel content when the selected day has zero stream steps. */
  renderEmptyDay?: (dayIndex: number) => ReactNode;
}) {
  const [store] = useState(createStore);
  const [selectedEmptyDay, setSelectedEmptyDay] = useState<number | null>(null);
  const replayRef = useRef<HTMLDivElement>(null);
  const prefix = useId();
  const flat = useMemo(
    () => visits.flatMap((v, vi) => v.steps.map((_, si) => [vi, si] as const)),
    [visits]
  );
  const active = Math.min(
    useSyncExternalStore(store.subscribe, store.get, store.get),
    Math.max(flat.length - 1, 0)
  );
  const visitFirstStep = useMemo(() => {
    const out: number[] = [];
    let cursor = 0;
    for (const v of visits) {
      out.push(cursor);
      cursor += v.steps.length;
    }
    return out;
  }, [visits]);

  const dayMeta = useMemo(() => {
    if (!days?.length) return null;
    return days.map((day) => {
      let firstStep: number | null = null;
      let stepCount = 0;
      for (const vi of day.visitIndices) {
        const len = visits[vi]?.steps.length ?? 0;
        if (len > 0 && firstStep === null) firstStep = visitFirstStep[vi];
        stepCount += len;
      }
      return { day, firstStep, stepCount };
    });
  }, [days, visits, visitFirstStep]);

  const activeDayIndex = useMemo(() => {
    if (!dayMeta) return -1;
    if (
      selectedEmptyDay !== null &&
      selectedEmptyDay >= 0 &&
      selectedEmptyDay < dayMeta.length &&
      dayMeta[selectedEmptyDay].stepCount === 0
    ) {
      return selectedEmptyDay;
    }
    const at = flat[active];
    if (!at) return 0;
    const found = dayMeta.findIndex((d) => d.day.visitIndices.includes(at[0]));
    return found >= 0 ? found : 0;
  }, [dayMeta, flat, active, selectedEmptyDay]);

  useLayoutEffect(() => {
    const replay = replayRef.current;
    if (!replay) return;
    // Run metadata above the replay varies by host and can take up part of the viewport.
    let frame = 0;
    let viewportTop = -1;
    const measure = () => {
      frame = 0;
      const top = Math.max(0, Math.ceil(replay.getBoundingClientRect().top));
      if (top === viewportTop) return;
      viewportTop = top;
      replay.style.setProperty('--replay-viewport-top', `${top}px`);
    };
    const schedule = (event?: Event) => {
      if (event?.target instanceof Node && replay.contains(event.target))
        return;
      if (!frame) frame = requestAnimationFrame(measure);
    };
    measure();
    const resize =
      typeof ResizeObserver === 'undefined'
        ? undefined
        : new ResizeObserver(() => schedule());
    resize?.observe(replay);
    window.addEventListener('resize', schedule);
    window.addEventListener('scroll', schedule, {
      capture: true,
      passive: true
    });
    return () => {
      resize?.disconnect();
      window.removeEventListener('resize', schedule);
      window.removeEventListener('scroll', schedule, true);
      if (frame) cancelAnimationFrame(frame);
    };
  }, []);

  useLayoutEffect(() => {
    if (!store.takeMoved()) return;
    const button = document.getElementById(prefix + '-' + active);
    if (!button) return;
    const timeline = button.closest<HTMLOListElement>('.bpp-replay-steps');
    if (timeline && getComputedStyle(timeline).overflowY === 'auto') {
      const row = button.getBoundingClientRect();
      const pane = timeline.getBoundingClientRect();
      if (row.top < pane.top) timeline.scrollTop += row.top - pane.top;
      else if (row.bottom > pane.bottom)
        timeline.scrollTop += row.bottom - pane.bottom;
    } else {
      button.scrollIntoView({ block: 'nearest' });
    }
    button.focus({ preventScroll: true });
  }, [active, prefix, store]);

  const selectDay = (index: number) => {
    if (!dayMeta || index < 0 || index >= dayMeta.length) return;
    const target = dayMeta[index];
    if (target.firstStep !== null) {
      setSelectedEmptyDay(null);
      store.set(target.firstStep, false);
    } else {
      setSelectedEmptyDay(index);
    }
  };

  const currentDay =
    dayMeta && activeDayIndex >= 0 ? dayMeta[activeDayIndex] : null;
  const visibleVisitIndices = useMemo(
    () =>
      currentDay
        ? currentDay.day.visitIndices
        : visits.map((_, index) => index),
    [currentDay, visits]
  );
  const showingEmptyDay = currentDay !== null && currentDay.stepCount === 0;
  const at = showingEmptyDay ? undefined : flat[active];

  return (
    <div ref={replayRef} className="bpp-replay">
      <div className="bpp-replay-grid">
        {dayMeta && dayLabels && currentDay && (
          <div className="bpp-replay-header">
            <nav aria-label={dayLabels.nav} className="bpp-day-tabs">
              {dayMeta.map(({ day }, index) => {
                const current = index === activeDayIndex;
                return (
                  <button
                    key={day.key}
                    type="button"
                    className="bpp-day-tab"
                    aria-current={current ? 'true' : undefined}
                    aria-label={[day.label, day.opponentLabel, day.outcomeLabel]
                      .filter(Boolean)
                      .join(' · ')}
                    onClick={() => selectDay(index)}
                  >
                    <span className="bpp-day-tab-head">
                      <span className="bpp-day-tab-label">{day.label}</span>
                      {day.outcome && (
                        <BattleOutcomeIcon outcome={day.outcome} />
                      )}
                    </span>
                    {(day.opponentEmblem || day.opponentLabel) && (
                      <span className="bpp-day-tab-sub">
                        {day.opponentEmblem && (
                          <img
                            className="bpp-hero-emblem"
                            src={day.opponentEmblem}
                            alt=""
                            decoding="async"
                            loading="lazy"
                          />
                        )}
                        {day.opponentLabel && <span>{day.opponentLabel}</span>}
                      </span>
                    )}
                  </button>
                );
              })}
            </nav>
            <DaySummaryBar
              day={currentDay.day}
              labels={dayLabels}
              hasPrevious={activeDayIndex > 0}
              hasNext={activeDayIndex < dayMeta.length - 1}
              onPrevious={() => selectDay(activeDayIndex - 1)}
              onNext={() => selectDay(activeDayIndex + 1)}
            />
          </div>
        )}
        {at ? (
          <section
            id={prefix}
            aria-labelledby={prefix + '-' + active}
            className="bpp-moment"
          >
            <div className="bpp-moment-nav">
              <Button
                variant="ghost"
                size="sm"
                type="button"
                disabled={active === 0}
                onClick={() => {
                  setSelectedEmptyDay(null);
                  store.set(active - 1, true);
                }}
              >
                {previous}
              </Button>
              <span className="bpp-replay-position">
                {active + 1} / {flat.length}
              </span>
              <Button
                variant="ghost"
                size="sm"
                type="button"
                disabled={active === flat.length - 1}
                onClick={() => {
                  setSelectedEmptyDay(null);
                  store.set(active + 1, true);
                }}
              >
                {next}
              </Button>
            </div>
            {render(at[0], at[1])}
          </section>
        ) : (
          showingEmptyDay &&
          renderEmptyDay && (
            <section id={prefix} className="bpp-moment">
              {renderEmptyDay(activeDayIndex)}
            </section>
          )
        )}
        <Timeline
          key={currentDay?.day.key}
          visits={visits}
          visitIndices={visibleVisitIndices}
          visitFirstStep={visitFirstStep}
          showDayHeadings={!dayMeta}
          store={store}
          prefix={prefix}
          last={flat.length - 1}
        />
      </div>
    </div>
  );
}

function DaySummaryBar({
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

/** A known hour groups only consecutive visits on the same day. */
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

const Timeline = memo(function Timeline({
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
  store: Store;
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
  store: Store;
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

type Placed = GameCard & { id: string; size: CardSize; slot: number };
export type MomentCombatView = {
  opponentLabel: string;
  opponentName: string | null;
  opponentHero: string | null;
  opponentEncounter?: GameCard;
  opponentPortrait: string | null;
  opponentEmblem: string | null;
  opponentMeta: string | null;
  opponentLevel?: number | null;
  opponentBoard: Placed[] | null;
  opponentSkills: (GameCard & { id: string })[] | null;
  outcome: ReactNode;
  playerLabel: string;
  playerName: string | null;
  playerHero: string | null;
  playerPortrait: string | null;
  playerEmblem: string | null;
  actions?: ReactNode;
};

export function MomentPanel({
  view,
  combat,
  labels,
  title,
  formatPrice,
  reroll
}: {
  view: {
    board: Placed[] | null;
    stash: Placed[] | null;
    skills: (GameCard & { id: string })[] | null;
    encounter: GameCard | null;
    encounterId: string | null;
    offer:
      | { card: GameCard; id: string; chosen: boolean; price: number | null }[]
      | null
      | undefined;
    gold: number | null;
    health: number | null;
    level: number | null;
  };
  combat?: MomentCombatView | null;
  labels: Record<
    | 'board'
    | 'stash'
    | 'skills'
    | 'unknown'
    | 'empty'
    | 'pickedFrom'
    | 'chosen'
    | 'goldTotal'
    | 'healthTotal'
    | 'level'
    | 'resultOffer',
    string
  > & {
    opponentBoard?: string;
    opponentSkills?: string;
  };
  title: string;
  formatPrice: (price: number) => string;
  reroll: boolean;
}) {
  const observation = {
    emptyLabel: labels.empty,
    missingLabel: labels.unknown
  };
  return (
    <>
      <div className="bpp-moment-header">
        <h3 className="bpp-moment-title">{title}</h3>
        {combat?.actions}
      </div>
      <dl className="bpp-moment-totals">
        <RunStat
          kind="gold"
          variant="detail"
          label={labels.goldTotal}
          value={view.gold}
          missingLabel={labels.unknown}
        />
        <RunStat
          kind="health"
          variant="detail"
          label={labels.healthTotal}
          value={view.health}
          missingLabel={labels.unknown}
        />
        <RunStat
          kind="level"
          variant="detail"
          label={labels.level}
          value={view.level}
          missingLabel={labels.unknown}
        />
      </dl>
      {combat && (
        <div className="bpp-combat-block">
          <div className="bpp-combat-side">
            <div className="bpp-combat-head">
              {combat.opponentEncounter ? (
                <EncounterTile
                  compact
                  encounter={combat.opponentEncounter}
                  meta={combat.opponentMeta}
                />
              ) : (
                <div className="bpp-combat-identity">
                  {combat.opponentPortrait ? (
                    <img
                      className="bpp-hero-portrait"
                      src={combat.opponentPortrait}
                      alt=""
                      decoding="async"
                      loading="lazy"
                    />
                  ) : (
                    combat.opponentEmblem && (
                      <img
                        className="bpp-hero-emblem"
                        src={combat.opponentEmblem}
                        alt=""
                        decoding="async"
                        loading="lazy"
                      />
                    )
                  )}
                  <div className="bpp-combat-meta">
                    <strong>
                      {combat.opponentName ||
                        combat.opponentHero ||
                        combat.opponentLabel}
                    </strong>
                    {combat.opponentMeta && (
                      <span className="bpp-combat-sub">
                        {combat.opponentMeta}
                      </span>
                    )}
                  </div>
                </div>
              )}
              {(combat.opponentLevel != null || combat.outcome) && (
                <div className="bpp-combat-stats">
                  {combat.opponentLevel != null && (
                    <RunStat
                      kind="level"
                      label={labels.level}
                      value={combat.opponentLevel}
                    />
                  )}
                  {combat.outcome}
                </div>
              )}
            </div>
            {(combat.opponentBoard !== null ||
              combat.opponentSkills !== null) && (
              <div className="bpp-loadout">
                {combat.opponentBoard !== null && (
                  <div>
                    <h4>{labels.opponentBoard ?? labels.board}</h4>
                    <Board {...observation} cards={combat.opponentBoard} />
                  </div>
                )}
                {combat.opponentSkills !== null && (
                  <div className="bpp-loadout-skills">
                    <h4>{labels.opponentSkills ?? labels.skills}</h4>
                    <SkillStrip
                      {...observation}
                      cards={combat.opponentSkills}
                      label={labels.opponentSkills ?? labels.skills}
                    />
                  </div>
                )}
              </div>
            )}
          </div>
          {(combat.playerHero ||
            combat.playerName ||
            combat.playerPortrait) && (
            <div className="bpp-combat-head">
              <div className="bpp-combat-identity">
                {combat.playerPortrait ? (
                  <img
                    className="bpp-hero-portrait"
                    src={combat.playerPortrait}
                    alt=""
                    decoding="async"
                    loading="lazy"
                  />
                ) : (
                  combat.playerEmblem && (
                    <img
                      className="bpp-hero-emblem"
                      src={combat.playerEmblem}
                      alt=""
                      decoding="async"
                      loading="lazy"
                    />
                  )
                )}
                <div className="bpp-combat-meta">
                  <strong>
                    {combat.playerName ||
                      combat.playerHero ||
                      combat.playerLabel}
                  </strong>
                  {combat.playerHero && combat.playerName && (
                    <span className="bpp-combat-sub">{combat.playerHero}</span>
                  )}
                </div>
              </div>
            </div>
          )}
        </div>
      )}
      {!combat &&
        view.encounter &&
        !view.offer?.some((o) => o.chosen && o.id === view.encounterId) &&
        (view.encounter.encounterKind === 'pvp' ? (
          <DecisionAction kind="pvp" label={view.encounter.name} />
        ) : (
          <EncounterTile compact encounter={view.encounter} />
        ))}
      {view.offer !== undefined && (
        <div>
          <h4>{reroll ? labels.resultOffer : labels.pickedFrom}</h4>
          <div className="bpp-moment-offers">
            {view.offer?.length === 0 && labels.empty}
            {view.offer?.map((o) => (
              <div key={o.id} data-chosen={o.chosen}>
                {o.card.encounterKind === 'pvp' ? (
                  <DecisionAction kind="pvp" label={o.card.name} />
                ) : o.card.encounterKind ? (
                  <EncounterTile compact encounter={o.card} />
                ) : (
                  <CardChip card={o.card} title={o.card.name} placeholder />
                )}
                {o.price !== null && (
                  <RunStat kind="gold" value={formatPrice(o.price)} />
                )}
                {o.chosen && (
                  <strong className="bpp-moment-offer-chosen">
                    <CheckCircleIcon size={12} />
                    <span>{labels.chosen}</span>
                  </strong>
                )}
              </div>
            )) ?? labels.unknown}
          </div>
        </div>
      )}
      <div className="bpp-loadout">
        <div>
          <h4>{labels.board}</h4>
          <Board {...observation} cards={view.board} />
        </div>
        <div className="bpp-loadout-skills">
          <h4>{labels.skills}</h4>
          <SkillStrip
            {...observation}
            cards={view.skills}
            label={labels.skills}
          />
        </div>
      </div>
      <details className="bpp-moment-stash">
        <summary className="bpp-moment-stash-summary">
          <ChevronDownIcon size={13} />
          <span>{labels.stash}</span>
          <span className="bpp-moment-stash-count">
            {view.stash === null
              ? labels.unknown
              : view.stash.length === 0
                ? labels.empty
                : view.stash.length}
          </span>
        </summary>
        <div className="bpp-moment-stash-body">
          <Board {...observation} cards={view.stash} />
        </div>
      </details>
    </>
  );
}
