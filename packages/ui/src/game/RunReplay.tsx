import {
  useId,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type ReactNode
} from 'react';
import { Button } from '../Button';
import { cx } from '../cx';
import { useIsomorphicLayoutEffect } from '../useIsomorphicLayoutEffect';
import { Board, SkillStrip } from './Board';
import type { GameCard } from './Card';
import { useOptionalCardCatalog } from './catalog';
import {
  DecisionAction,
  DecisionOptions,
  type DecisionOption,
  type ReplayStepView,
  type ReplayVisitView
} from './Decision';
import { EncounterTile } from './EncounterTile';
import { RankBadge } from './RankBadge';
import { RunStat } from './RunStat';
import {
  BattleOutcomeIcon,
  ChevronDownIcon,
  ChevronLeftIcon,
  ChevronRightIcon,
  VerbIcon
} from './game-icons';
import { rankLabel } from './terms';
import type { CardSize } from './types';

import {
  DaySummaryBar,
  Timeline,
  type ReplayDayLabels,
  type ReplayDayView,
  type ReplayStore
} from './RunReplayTimeline';
export type { ReplayDayLabels, ReplayDayView };

/** A step to select from outside; a new `nonce` selects it again. */
export type ReplayJumpTarget = {
  visitIndex: number;
  stepIndex: number;
  nonce: number;
};

function lastBattleIndex(steps: readonly ReplayStepView[]) {
  for (let i = steps.length - 1; i >= 0; i--) {
    if (steps[i].kind === 'pvp' && steps[i].status === null) return i;
  }
  return -1;
}

function createStore(): ReplayStore {
  let active = 0;
  let movedLast = false;
  const listeners = new Set<() => void>();
  const store: ReplayStore = {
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

function prefersReducedMotion() {
  return (
    window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false
  );
}

function revealReplayStep(button: HTMLElement | null, scrollPage: boolean) {
  if (!button) return;
  const timeline = button.closest<HTMLOListElement>('.bpp-replay-steps');
  if (timeline && getComputedStyle(timeline).overflowY === 'auto') {
    const row = button.getBoundingClientRect();
    const pane = timeline.getBoundingClientRect();
    if (row.top < pane.top) timeline.scrollTop += row.top - pane.top;
    else if (row.bottom > pane.bottom)
      timeline.scrollTop += row.bottom - pane.bottom;
  } else if (scrollPage) {
    button.scrollIntoView?.({ block: 'nearest' });
  }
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
  renderEmptyDay,
  jumpTarget,
  className
}: {
  visits: readonly ReplayVisitView[];
  /** The panel for one step, by visit and step position, with its day and hour label. */
  render: (visit: number, step: number, context: string) => ReactNode;
  previous: string;
  next: string;
  days?: readonly ReplayDayView[];
  dayLabels?: ReplayDayLabels;
  /** Optional right-hand panel content when the selected day has zero stream steps. */
  renderEmptyDay?: (dayIndex: number) => ReactNode;
  /** Selects a step from outside the replay and scrolls the replay into view. */
  jumpTarget?: ReplayJumpTarget | null;
  className?: string;
}) {
  const locale = useOptionalCardCatalog()?.locale;
  const [store] = useState(createStore);
  const [selectedEmptyDay, setSelectedEmptyDay] = useState<number | null>(null);
  const replayRef = useRef<HTMLDivElement>(null);
  const momentRef = useRef<HTMLElement>(null);
  const dayStepToReveal = useRef<number | null>(null);
  const jumpToReveal = useRef<number | null>(null);
  const jumpNonce = useRef<number | null>(null);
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
      let lastPvp: number | null = null;
      let stepCount = 0;
      for (const vi of day.visitIndices) {
        const steps = visits[vi]?.steps;
        if (!steps?.length) continue;
        const offset = visitFirstStep[vi];
        firstStep ??= offset;
        stepCount += steps.length;
        const battle = lastBattleIndex(steps);
        if (battle >= 0) lastPvp = offset + battle;
      }
      return { day, entryStep: lastPvp ?? firstStep, stepCount };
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
  const currentDay =
    dayMeta && activeDayIndex >= 0 ? dayMeta[activeDayIndex] : null;
  const showingEmptyDay = currentDay !== null && currentDay.stepCount === 0;
  const hasAlternatives = useMemo(
    () => visits.some((visit) => visit.steps.some((step) => step.alternatives)),
    [visits]
  );

  useIsomorphicLayoutEffect(() => {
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
      replay.style.setProperty('--bpp-replay-viewport-top', `${top}px`);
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

  /** Shows the replay from its day tabs, or the step itself where the timeline does not scroll on its own. */
  const revealJump = (index: number) => {
    const button = document.getElementById(prefix + '-' + index);
    revealReplayStep(button, false);
    // The jumped-to day's tab may sit past the end of the tab strip.
    const tab = replayRef.current?.querySelector<HTMLElement>(
      '.bpp-day-tab[aria-current="true"]'
    );
    const tabs = tab?.parentElement;
    if (tab && tabs) {
      const strip = tabs.getBoundingClientRect();
      const box = tab.getBoundingClientRect();
      if (box.left < strip.left || box.right > strip.right) {
        tabs.scrollLeft +=
          box.left - strip.left - (strip.width - box.width) / 2;
      }
    }
    const timeline = button?.closest<HTMLElement>('.bpp-replay-steps');
    const ownScroll =
      !!timeline && getComputedStyle(timeline).overflowY === 'auto';
    // jsdom and old browsers have no scrollIntoView.
    (ownScroll ? replayRef.current : button)?.scrollIntoView?.({
      block: ownScroll ? 'start' : 'center',
      behavior: prefersReducedMotion() ? 'auto' : 'smooth'
    });
  };

  useIsomorphicLayoutEffect(() => {
    if (momentRef.current) momentRef.current.scrollTop = 0;
    if (showingEmptyDay) return;
    const moved = store.takeMoved();
    if (jumpToReveal.current === active) {
      jumpToReveal.current = null;
      dayStepToReveal.current = null;
      revealJump(active);
      return;
    }
    if (!moved && dayStepToReveal.current !== active) return;
    dayStepToReveal.current = null;
    const button = document.getElementById(prefix + '-' + active);
    revealReplayStep(button, moved);
    if (moved) button?.focus({ preventScroll: true });
  }, [active, showingEmptyDay, prefix, store]);

  useIsomorphicLayoutEffect(() => {
    if (!jumpTarget || jumpTarget.nonce === jumpNonce.current) return;
    jumpNonce.current = jumpTarget.nonce;
    const first = visitFirstStep[jumpTarget.visitIndex];
    const index = first === undefined ? -1 : first + jumpTarget.stepIndex;
    if (
      index < 0 ||
      jumpTarget.stepIndex >= (visits[jumpTarget.visitIndex]?.steps.length ?? 0)
    ) {
      return;
    }
    setSelectedEmptyDay(null);
    if (index === store.get() && selectedEmptyDay === null) {
      revealJump(index);
      return;
    }
    jumpToReveal.current = index;
    store.set(index, false);
  }, [jumpTarget]);

  const selectDay = (index: number) => {
    if (!dayMeta || index < 0 || index >= dayMeta.length) return;
    const target = dayMeta[index];
    if (momentRef.current) momentRef.current.scrollTop = 0;
    if (target.entryStep === null) {
      setSelectedEmptyDay(index);
      return;
    }
    if (target.entryStep === active && activeDayIndex === index) {
      revealReplayStep(document.getElementById(prefix + '-' + active), false);
      return;
    }
    dayStepToReveal.current = target.entryStep;
    setSelectedEmptyDay(null);
    store.set(target.entryStep, false);
  };

  const visibleVisitIndices = useMemo(
    () =>
      currentDay
        ? currentDay.day.visitIndices
        : visits.map((_, index) => index),
    [currentDay, visits]
  );
  const at = showingEmptyDay ? undefined : flat[active];
  const selectedVisit = at && visits[at[0]];
  const selected = at && selectedVisit?.steps[at[1]];
  const context = [
    selectedVisit?.day ?? currentDay?.day.label,
    selectedVisit?.hour
  ]
    .filter(Boolean)
    .join(' · ');
  const alternatives = selected?.alternatives;

  return (
    <div
      ref={replayRef}
      className={cx('bpp-replay', className)}
      data-alternatives={hasAlternatives || undefined}
    >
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
                    aria-label={[
                      day.label,
                      day.opponentLabel,
                      rankLabel(
                        day.opponentRank,
                        day.opponentRankLabel,
                        locale
                      ),
                      day.outcomeLabel
                    ]
                      .filter(Boolean)
                      .join(' · ')}
                    onClick={() => selectDay(index)}
                  >
                    <span className="bpp-day-tab-head">
                      <span className="bpp-day-tab-label">
                        {day.label}
                        {day.highlighted && (
                          <span
                            className="bpp-day-tab-dot"
                            aria-hidden="true"
                          />
                        )}
                      </span>
                      {(day.opponentRank || day.outcome) && (
                        <span className="bpp-day-tab-badges">
                          <RankBadge
                            rank={day.opponentRank}
                            label={day.opponentRankLabel}
                            compact
                          />
                          {day.outcome && (
                            <BattleOutcomeIcon outcome={day.outcome} />
                          )}
                        </span>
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
            ref={momentRef}
            id={prefix}
            aria-labelledby={prefix + '-' + active}
            className="bpp-moment"
          >
            <div className="bpp-moment-nav">
              <Button
                variant="ghost"
                size="sm"
                type="button"
                aria-label={previous}
                disabled={active === 0}
                icon={<ChevronLeftIcon size={14} />}
                onClick={() => {
                  setSelectedEmptyDay(null);
                  store.set(active - 1, true);
                }}
              >
                <span className="bpp-moment-nav-label">{previous}</span>
              </Button>
              <div className="bpp-moment-nav-meta">
                <span className="bpp-moment-nav-context">{context}</span>
                <span className="bpp-replay-position">
                  {active + 1} / {flat.length}
                </span>
              </div>
              <Button
                variant="ghost"
                size="sm"
                type="button"
                aria-label={next}
                disabled={active === flat.length - 1}
                onClick={() => {
                  setSelectedEmptyDay(null);
                  store.set(active + 1, true);
                }}
              >
                <span className="bpp-moment-nav-label">{next}</span>
                <ChevronRightIcon size={14} />
              </Button>
            </div>
            {render(at[0], at[1], context)}
          </section>
        ) : (
          showingEmptyDay &&
          renderEmptyDay && (
            <section ref={momentRef} id={prefix} className="bpp-moment">
              {renderEmptyDay(activeDayIndex)}
            </section>
          )
        )}
        <div className="bpp-replay-timeline">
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
          {hasAlternatives && (
            <div className="bpp-replay-alternatives">
              {selected && (
                <span
                  className="bpp-replay-alternatives-marker"
                  aria-hidden="true"
                >
                  {selected.icon ?? (
                    <VerbIcon verb={selected.kind ?? 'other'} size={16} />
                  )}
                  {alternatives?.caption && <span>{alternatives.caption}</span>}
                </span>
              )}
              {alternatives ? (
                <DecisionOptions key={active} {...alternatives} />
              ) : (
                selected && (
                  <span className="bpp-replay-alternatives-context">
                    {[selected.verb, selected.card?.card.name]
                      .filter(Boolean)
                      .join(' · ')}
                  </span>
                )
              )}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

type Placed = GameCard & { id: string; size: CardSize; slot: number };
export type MomentCombatView = {
  opponentLabel: string;
  opponentName: string | null;
  opponentHero: string | null;
  opponentEncounter?: GameCard;
  opponentPortrait: string | null;
  opponentEmblem: string | null;
  opponentMeta: string | null;
  opponentRank?: string | null;
  opponentRankLabel?: string | null;
  opponentRating?: number | null;
  opponentLevel?: number | null;
  opponentBoard: Placed[] | null;
  opponentSkills: (GameCard & { id: string })[] | null;
  outcome: ReactNode;
  playerLabel: string;
  playerName: string | null;
  playerHero: string | null;
  playerPortrait: string | null;
  playerEmblem: string | null;
  playerLevel?: number | null;
  playerBoard?: Placed[] | null;
  playerSkills?: (GameCard & { id: string })[] | null;
  actions?: ReactNode;
};

type CombatLabels = Record<
  'board' | 'skills' | 'unknown' | 'empty' | 'level',
  string
> &
  Partial<
    Record<
      'opponentBoard' | 'opponentSkills' | 'playerBoard' | 'playerSkills',
      string
    >
  >;

export function MomentPanel({
  view,
  combat,
  labels,
  title,
  context,
  action,
  formatPrice,
  reroll,
  showOffer = true
}: {
  view: {
    board: Placed[] | null;
    stash: Placed[] | null;
    skills: (GameCard & { id: string })[] | null;
    encounter: GameCard | null;
    encounterId: string | null;
    offer: readonly DecisionOption[] | null | undefined;
    gold: number | null;
    health: number | null;
    level: number | null;
  } | null;
  combat?: MomentCombatView | null;
  labels: CombatLabels &
    Record<
      | 'stash'
      | 'pickedFrom'
      | 'chosen'
      | 'goldTotal'
      | 'healthTotal'
      | 'resultOffer',
      string
    >;
  title: string;
  context?: string;
  action?: Pick<ReplayStepView, 'kind' | 'verb'>;
  formatPrice: (price: number) => string;
  reroll: boolean;
  showOffer?: boolean;
}) {
  const observation = {
    emptyLabel: labels.empty,
    missingLabel: labels.unknown
  };
  const actionLabel = action?.verb !== title ? action?.verb : undefined;
  const headingLabel = [context, actionLabel, title]
    .filter(Boolean)
    .join(' · ');
  const heading = (
    <div className="bpp-moment-heading">
      <p className="bpp-moment-context" aria-hidden="true">
        {context}
      </p>
      <div className="bpp-moment-heading-line">
        <span className="bpp-moment-action-icon" aria-hidden="true">
          <VerbIcon verb={action?.kind ?? 'other'} size={20} />
        </span>
        <h3
          className="bpp-moment-title"
          aria-label={headingLabel}
          title={title}
        >
          {title}
        </h3>
        {actionLabel && (
          <span className="bpp-moment-action-label" aria-hidden="true">
            {actionLabel}
          </span>
        )}
      </div>
    </div>
  );
  if (!view) {
    return (
      <>
        {heading}
        <p className="bpp-moment-offer-empty">{labels.unknown}</p>
      </>
    );
  }

  const encounter =
    !combat &&
    !view.offer?.some((offer) => offer.chosen && offer.id === view.encounterId)
      ? view.encounter
      : null;
  const hasOffers = showOffer && view.offer !== undefined;
  const offerTitle = reroll ? labels.resultOffer : labels.pickedFrom;
  return (
    <>
      {heading}
      {combat && (
        <CombatMatchup
          combat={combat}
          labels={labels}
          board={view.board}
          skills={view.skills}
          level={view.level}
        />
      )}
      {(encounter || hasOffers) && (
        <div className="bpp-moment-choice">
          <div
            className="bpp-moment-choice-head"
            data-offers={hasOffers || undefined}
          >
            {hasOffers && <h4>{offerTitle}</h4>}
            {encounter &&
              (encounter.encounterKind === 'pvp' ? (
                <DecisionAction kind="pvp" label={encounter.name} />
              ) : (
                <EncounterTile compact encounter={encounter} />
              ))}
          </div>
          {hasOffers && view.offer?.length ? (
            <DecisionOptions
              options={view.offer}
              label={offerTitle}
              chosenLabel={labels.chosen}
              formatPrice={formatPrice}
            />
          ) : hasOffers ? (
            <p className="bpp-moment-offer-empty">
              {view.offer === null ? labels.unknown : labels.empty}
            </p>
          ) : null}
        </div>
      )}
      {!combat && (
        <div className="bpp-loadout">
          <section aria-label={labels.board}>
            <Board {...observation} cards={view.board} />
          </section>
          <section className="bpp-loadout-skills" aria-label={labels.skills}>
            <SkillStrip
              {...observation}
              cards={view.skills}
              label={labels.skills}
            />
          </section>
        </div>
      )}
      {(view.gold != null || view.health != null || view.level != null) && (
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
      )}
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

function CombatMatchup({
  combat,
  labels,
  board,
  skills,
  level
}: {
  combat: MomentCombatView;
  labels: CombatLabels;
  board: Placed[] | null;
  skills: (GameCard & { id: string })[] | null;
  level: number | null;
}) {
  const observation = {
    emptyLabel: labels.empty,
    missingLabel: labels.unknown
  };
  const opponentBoardLabel = labels.opponentBoard ?? labels.board;
  const playerBoardLabel = labels.playerBoard ?? labels.board;
  const opponentSkillsLabel = labels.opponentSkills ?? labels.skills;
  const playerSkillsLabel = labels.playerSkills ?? labels.skills;
  const playerLevel = combat.playerLevel ?? level;
  const playerSkills = combat.playerSkills ?? skills;

  return (
    <div className="bpp-combat-matchup">
      <div className="bpp-combat-versus">
        <div
          className="bpp-combatant"
          role="group"
          aria-label={combat.playerLabel}
          data-side="player"
        >
          <CombatIdentity
            name={combat.playerName || combat.playerHero || combat.playerLabel}
            hero={combat.playerHero}
            portrait={combat.playerPortrait}
            emblem={combat.playerEmblem}
          />
          {(playerLevel != null || combat.outcome) && (
            <div className="bpp-combat-stats">
              {playerLevel != null && (
                <RunStat
                  kind="level"
                  value={`${labels.level} ${playerLevel}`}
                  displayValue={playerLevel}
                />
              )}
              {combat.outcome}
            </div>
          )}
        </div>
        <span className="bpp-combat-versus-mark" aria-hidden="true">
          VS
        </span>
        <div
          className="bpp-combatant"
          role="group"
          aria-label={combat.opponentLabel}
          data-side="opponent"
        >
          {combat.opponentEncounter ? (
            <EncounterTile
              compact
              encounter={combat.opponentEncounter}
              meta={combat.opponentMeta}
            />
          ) : (
            <CombatIdentity
              name={
                combat.opponentName ||
                combat.opponentHero ||
                combat.opponentLabel
              }
              hero={combat.opponentHero}
              meta={combat.opponentMeta}
              portrait={combat.opponentPortrait}
              emblem={combat.opponentEmblem}
            />
          )}
          {(combat.opponentRank ||
            combat.opponentRating != null ||
            combat.opponentLevel != null) && (
            <div className="bpp-combat-stats">
              <RankBadge
                rank={combat.opponentRank}
                label={combat.opponentRankLabel}
                rating={combat.opponentRating}
              />
              {combat.opponentLevel != null && (
                <RunStat
                  kind="level"
                  value={`${labels.level} ${combat.opponentLevel}`}
                  displayValue={combat.opponentLevel}
                />
              )}
            </div>
          )}
        </div>
      </div>
      {combat.actions && (
        <div className="bpp-combat-actions">{combat.actions}</div>
      )}
      <div className="bpp-combat-formation">
        {combat.opponentSkills?.length !== 0 && (
          <section
            className="bpp-combat-skills"
            aria-label={opponentSkillsLabel}
            data-side="opponent"
          >
            <h4>{opponentSkillsLabel}</h4>
            <SkillStrip
              {...observation}
              compact
              cards={combat.opponentSkills}
              label={opponentSkillsLabel}
            />
          </section>
        )}
        <section
          className="bpp-combat-board"
          aria-label={opponentBoardLabel}
          data-side="opponent"
        >
          <Board {...observation} cards={combat.opponentBoard} />
        </section>
        <section
          className="bpp-combat-board"
          aria-label={playerBoardLabel}
          data-side="player"
        >
          <Board {...observation} cards={combat.playerBoard ?? board} />
        </section>
        {playerSkills?.length !== 0 && (
          <section
            className="bpp-combat-skills"
            aria-label={playerSkillsLabel}
            data-side="player"
          >
            <h4>{playerSkillsLabel}</h4>
            <SkillStrip
              {...observation}
              compact
              cards={playerSkills}
              label={playerSkillsLabel}
            />
          </section>
        )}
      </div>
    </div>
  );
}

function CombatIdentity({
  name,
  hero,
  meta,
  portrait,
  emblem
}: {
  name: string;
  hero: string | null;
  meta?: string | null;
  portrait: string | null;
  emblem: string | null;
}) {
  const art = portrait || emblem;
  return (
    <div className="bpp-combat-identity">
      {art && (
        <img
          className={portrait ? 'bpp-hero-portrait' : 'bpp-hero-emblem'}
          src={art}
          alt={hero && hero !== name ? hero : ''}
          decoding="async"
          loading="lazy"
        />
      )}
      <div className="bpp-combat-meta">
        <strong>{name}</strong>
        {meta && (
          <span className="bpp-combat-sub" title={meta}>
            {meta}
          </span>
        )}
      </div>
    </div>
  );
}
