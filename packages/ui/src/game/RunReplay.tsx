import {
  memo,
  useId,
  useLayoutEffect,
  useMemo,
  useState,
  useSyncExternalStore,
  type ReactNode
} from 'react';
import { Badge } from '../Badge';
import { Button } from '../Button';
import { Board, SkillStrip } from './Board';
import { CardChip, type GameCard } from './Card';
import { EncounterTile } from './EncounterTile';
import {
  CheckCircleIcon,
  ChevronDownIcon,
  ChevronLeftIcon,
  ChevronRightIcon,
  CoinsIcon,
  DefeatIcon,
  DiffNewIcon,
  DiffRemovedIcon,
  DiffUpgradeIcon,
  HeartIcon,
  LevelIcon,
  SkillIcon,
  VictoryIcon
} from './game-icons';
import type { CardSize } from './types';

type Delta = { positive: boolean; text: string };
export type ReplayStepView = {
  verb: string;
  icon?: ReactNode;
  card: { card: GameCard; title: string } | null;
  result: ReactNode;
  note?: string | null;
  status: string | null;
  amount: string | null;
};
export type ReplayRemainingItem = {
  id: string;
  card: GameCard;
  price: string | null;
};
export type ReplayVisitView = {
  key: string | number;
  /** The day heading, shown where it changes; null when the day is unknown. */
  day: string | null;
  title: string;
  hour: string | null;
  encounter?: GameCard;
  /** Fallback portrait image (e.g. PvP opponent hero portrait) when `encounter` has no art. */
  portraitArt?: string | null;
  /** Icon shown when neither encounter nor portrait art is available. */
  kindIcon?: ReactNode;
  outcome?: ReactNode;
  gold: Delta | null;
  health: Delta | null;
  gap: string | null;
  remainingLabel?: string | null;
  remaining?: readonly ReplayRemainingItem[];
  steps: readonly ReplayStepView[];
};

export type ReplayDayDiffCard = {
  id: string;
  card: GameCard;
  title: string;
};

export type ReplayDayView = {
  key: string;
  label: string;
  /** Indices into `visits` that belong to this day, in chronological order. */
  visitIndices: readonly number[];
  opponentLabel?: string | null;
  opponentEmblem?: string | null;
  outcome?: 'win' | 'loss' | null;
  outcomeLabel?: string | null;
  level?: string | null;
  health?: string | null;
  record?: string | null;
  added?: readonly ReplayDayDiffCard[];
  upgraded?: readonly ReplayDayDiffCard[];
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
  skills: string;
  removed: string;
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
    if (!store.takeMoved()) return;
    const button = document.getElementById(prefix + '-' + active);
    button?.scrollIntoView({ block: 'nearest' });
    button?.focus({ preventScroll: true });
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
    <div className="bpp-replay">
      {dayMeta && dayLabels && currentDay && (
        <>
          <nav aria-label={dayLabels.nav} className="bpp-day-tabs">
            {dayMeta.map(({ day }, index) => {
              const current = index === activeDayIndex;
              return (
                <button
                  key={day.key}
                  type="button"
                  className="bpp-day-tab"
                  data-outcome={day.outcome ?? undefined}
                  aria-current={current ? 'true' : undefined}
                  onClick={() => selectDay(index)}
                >
                  <span className="bpp-day-tab-head">
                    <span className="bpp-day-tab-label">{day.label}</span>
                    {day.outcome === 'win' && (
                      <VictoryIcon size={12} className="bpp-outcome-win" />
                    )}
                    {day.outcome === 'loss' && (
                      <DefeatIcon size={12} className="bpp-outcome-loss" />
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
        </>
      )}
      <div className="bpp-replay-grid">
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
  const groups = [
    {
      key: 'added',
      label: labels.added,
      icon: <DiffNewIcon size={13} />,
      cards: day.added ?? []
    },
    {
      key: 'upgraded',
      label: labels.upgraded,
      icon: <DiffUpgradeIcon size={13} />,
      cards: day.upgraded ?? []
    },
    {
      key: 'skills',
      label: labels.skills,
      icon: <SkillIcon size={13} />,
      cards: day.skills ?? []
    },
    {
      key: 'removed',
      label: labels.removed,
      icon: <DiffRemovedIcon size={13} />,
      cards: day.removed ?? []
    }
  ].filter((g) => g.cards.length > 0);

  return (
    <div className="bpp-day-summary">
      <div className="bpp-day-summary-head">
        <div className="bpp-day-summary-meta">
          <h3 className="bpp-replay-day">{day.label}</h3>
          {day.level && (
            <span className="bpp-visit-delta">
              <LevelIcon size={13} />
              <span>{day.level}</span>
            </span>
          )}
          {day.health && (
            <span className="bpp-visit-delta">
              <HeartIcon size={13} />
              <span>{day.health}</span>
            </span>
          )}
          {day.record && <span className="bpp-visit-delta">{day.record}</span>}
          {day.outcome && day.outcomeLabel && (
            <Badge tone={day.outcome === 'win' ? 'ok' : 'bad'} dot={false}>
              <span className="bpp-outcome-badge">
                {day.outcome === 'win' ? (
                  <VictoryIcon size={12} />
                ) : (
                  <DefeatIcon size={12} />
                )}
                <span>{day.outcomeLabel}</span>
              </span>
            </Badge>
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
      {groups.length > 0 && (
        <div className="bpp-day-summary-diffs">
          {groups.map((group) => (
            <div
              key={group.key}
              className="bpp-day-diff-group"
              data-diff={group.key}
            >
              <span className="bpp-day-diff-label">
                {group.icon}
                <span>{group.label}</span>
              </span>
              <div className="bpp-day-diff-cards">
                {group.cards.map((item) => (
                  <CardChip
                    key={item.id}
                    card={item.card}
                    title={item.title}
                    placeholder
                  />
                ))}
              </div>
            </div>
          ))}
        </div>
      )}
    </div>
  );
}

/** Whether each visit's day heading shows when rendering all days in one flat list. */
function placeHeadings(
  visits: readonly ReplayVisitView[],
  visitIndices: readonly number[]
) {
  const out: boolean[] = [];
  let day: string | null = null;
  for (const vi of visitIndices) {
    const visit = visits[vi];
    out.push(visit.day !== null && visit.day !== day);
    if (visit.day !== null) day = visit.day;
  }
  return out;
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
  const headings = useMemo(
    () => (showDayHeadings ? placeHeadings(visits, visitIndices) : []),
    [showDayHeadings, visits, visitIndices]
  );
  return (
    <ol className="bpp-replay-steps">
      {visitIndices.map((vi, pos) => {
        const visit = visits[vi];
        const first = visitFirstStep[vi];
        const heading = showDayHeadings && headings[pos];
        return (
          <li key={visit.key} className="bpp-visit">
            {heading && <h3 className="bpp-replay-day">{visit.day}</h3>}
            <Visit visit={visit} />
            {visit.gap && <p className="bpp-replay-gap">{visit.gap}</p>}
            {visit.steps.map((step, si) => (
              <Step
                // The flat position is stable for a given list of visits.
                // eslint-disable-next-line react/no-array-index-key
                key={si}
                step={step}
                index={first + si}
                last={last}
                store={store}
                prefix={prefix}
              />
            ))}
            {visit.remaining &&
              visit.remaining.length > 0 &&
              visit.remainingLabel && (
                <details className="bpp-visit-remaining">
                  <summary className="bpp-visit-remaining-summary">
                    <ChevronDownIcon size={13} />
                    <span>{visit.remainingLabel}</span>
                  </summary>
                  <div className="bpp-visit-remaining-list">
                    {visit.remaining.map((item) => (
                      <div key={item.id} className="bpp-visit-remaining-item">
                        <CardChip
                          card={item.card}
                          title={item.card.name}
                          placeholder
                        />
                        {item.price && (
                          <span className="bpp-decision-amount">
                            {item.price}
                          </span>
                        )}
                      </div>
                    ))}
                  </div>
                </details>
              )}
          </li>
        );
      })}
    </ol>
  );
});

function Visit({ visit }: { visit: ReplayVisitView }) {
  const encounter = visit.encounter;
  return (
    <header className="bpp-visit-head">
      <h4 className="bpp-visit-identity">
        <EncounterTile
          compact
          encounter={{
            ...encounter,
            name: visit.title,
            art: encounter?.art ?? visit.portraitArt ?? null,
            tier: encounter?.tier ?? null,
            tierLabel: encounter?.tierLabel ?? '',
            preview: undefined,
            onOpen: visit.portraitArt ? undefined : encounter?.onOpen
          }}
          meta={visit.hour}
          fallback={visit.kindIcon}
        />
      </h4>
      <div className="bpp-visit-totals">
        {visit.outcome}
        {visit.gold && (
          <span
            className={
              visit.gold.positive
                ? 'bpp-visit-delta bpp-decision-gain'
                : 'bpp-visit-delta bpp-decision-amount'
            }
          >
            <CoinsIcon size={12} />
            <span>{visit.gold.text}</span>
          </span>
        )}
        {visit.health && (
          <span
            className={
              visit.health.positive
                ? 'bpp-visit-delta bpp-decision-gain'
                : 'bpp-visit-delta bpp-decision-amount'
            }
          >
            <HeartIcon size={12} />
            <span>{visit.health.text}</span>
          </span>
        )}
      </div>
    </header>
  );
}

const Step = memo(function Step({
  step,
  index,
  last,
  store,
  prefix
}: {
  step: ReplayStepView;
  index: number;
  last: number;
  store: Store;
  prefix: string;
}) {
  const current = useSyncExternalStore(
    store.subscribe,
    () => store.get() === index,
    () => store.get() === index
  );
  return (
    <div className="bpp-decision-row">
      <button
        type="button"
        className="bpp-moment-button"
        id={prefix + '-' + index}
        aria-label={[step.verb, step.card?.card.name]
          .filter(Boolean)
          .join(' · ')}
        aria-controls={prefix}
        aria-current={current || undefined}
        tabIndex={current ? 0 : -1}
        onClick={() => store.set(index)}
        onKeyDown={(e) => {
          if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return;
          e.preventDefault();
          const to = index + (e.key === 'ArrowUp' ? -1 : 1);
          if (to >= 0 && to <= last) store.set(to, true);
        }}
      >
        {step.icon && <span className="bpp-verb-icon">{step.icon}</span>}
        <span>{step.verb}</span>
      </button>
      <div className="bpp-decision-card">
        <div className="bpp-decision-card-main">
          {step.card &&
            (step.card.card.encounterKind ? (
              <EncounterTile compact encounter={step.card.card} />
            ) : (
              <CardChip
                card={step.card.card}
                title={step.card.title}
                placeholder
              />
            ))}
          {step.result && <span>→ {step.result}</span>}
          {step.status && <Badge tone="warn">{step.status}</Badge>}
        </div>
        {step.note && <span className="bpp-decision-note">→ {step.note}</span>}
      </div>
      {step.amount && (
        <span className="bpp-decision-amount">{step.amount}</span>
      )}
    </div>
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
              {combat.outcome}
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
        !view.offer?.some((o) => o.chosen && o.id === view.encounterId) && (
          <EncounterTile compact encounter={view.encounter} />
        )}
      {view.offer !== undefined && (
        <div>
          <h4>{reroll ? labels.resultOffer : labels.pickedFrom}</h4>
          <div className="bpp-moment-offers">
            {view.offer?.length === 0 && labels.empty}
            {view.offer?.map((o) => (
              <div key={o.id} data-chosen={o.chosen}>
                {o.card.encounterKind ? (
                  <EncounterTile compact encounter={o.card} />
                ) : (
                  <CardChip card={o.card} title={o.card.name} placeholder />
                )}
                {o.price !== null && <span>{formatPrice(o.price)}</span>}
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
      <dl className="bpp-moment-totals">
        <div>
          <dt className="bpp-moment-stat-label">
            <CoinsIcon size={13} />
            <span>{labels.goldTotal}</span>
          </dt>
          <dd>{view.gold ?? labels.unknown}</dd>
        </div>
        <div>
          <dt className="bpp-moment-stat-label">
            <HeartIcon size={13} />
            <span>{labels.healthTotal}</span>
          </dt>
          <dd>{view.health ?? labels.unknown}</dd>
        </div>
        <div>
          <dt className="bpp-moment-stat-label">
            <LevelIcon size={13} />
            <span>{labels.level}</span>
          </dt>
          <dd>{view.level ?? labels.unknown}</dd>
        </div>
      </dl>
    </>
  );
}
