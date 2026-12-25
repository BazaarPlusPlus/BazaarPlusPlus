import {
  lazy,
  Suspense,
  useEffect,
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent,
  type PointerEvent
} from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  Badge,
  Button,
  FilterPill,
  SegmentedControl
} from '@bazaarplusplus/ui';
import {
  EncounterArt,
  EncounterTile,
  fillTerm,
  gameTerms,
  useCardCatalog,
  useEncounterCatalog,
  type ReplayStepAnnotation,
  type ReplayStepContext
} from '@bazaarplusplus/ui/game';

import type { Locale } from '../../app/router';
import {
  fillCopy,
  getSiteCopy,
  type RunReviewCopy
} from '../../content/site-copy';
import { loadRunReview } from '../account/account-api';
import { ACCOUNT_QUERY } from '../account/account-ui';
import {
  choiceKindLabel,
  dayChoices,
  decodeRunReview,
  highlightChoices,
  highlightJump,
  isTopTie,
  matchHeadline,
  offerCardInput,
  offerMark,
  REVIEW_FILTERS,
  replayStepKey,
  reviewDays,
  selectedDay,
  signedPercent,
  winRateCurve,
  winRateSwing,
  type OfferMark,
  type ReplayStepRef,
  type ReviewChoice,
  type ReviewFilter,
  type ReviewOffer,
  type ReviewReplayAlignment,
  type ReviewShareSource,
  type RunReview,
  type WinRateCurve,
  type WinRatePoint
} from './run-review';
import { ReviewIcon } from './ReviewIcon';
import { displayRunBadges, known } from './review-ids';

const ReviewShareModal = lazy(() => import('./ReviewShareModal'));
const ReviewCatalogModal = lazy(() =>
  import('./ReviewCatalog').then((module) => ({
    default: module.ReviewCatalogModal
  }))
);

/** The tag's tone comes from `data-review-tag` in global.css. */
function TagBadge({ tag, copy }: { tag: string | null; copy: RunReviewCopy }) {
  const label = known(copy.tags, tag);
  return label ? (
    <Badge className="bpp-review-tag" data-review-tag={tag} dot={false}>
      <ReviewIcon kind="tags" id={tag as string} />
      {label}
    </Badge>
  ) : null;
}

/** The ten-win chance change of the hour; nothing when it did not move. */
function WinRateDelta({
  choice,
  locale,
  className = 'bpp-review-dw'
}: {
  choice: ReviewChoice;
  locale: Locale;
  className?: string;
}) {
  const copy = getSiteCopy(locale).account.review;
  const swing = winRateSwing(choice);
  if (swing === null) return null;
  return (
    <span
      className={className}
      data-tone={swing.tone}
      title={fillCopy(copy.winRateTitle, {
        from: swing.before,
        to: swing.after
      })}
    >
      {fillCopy(copy.winRateDelta, {
        delta: signedPercent(swing.delta, locale)
      })}
    </span>
  );
}

function Overview({
  review,
  locale,
  headingId,
  onShare,
  onCatalog
}: {
  review: RunReview;
  locale: Locale;
  headingId: string;
  onShare: (() => void) | null;
  onCatalog: () => void;
}) {
  const copy = getSiteCopy(locale).account.review;
  const [openBadge, setOpenBadge] = useState<string | null>(null);
  const descriptionId = useId();
  const title = known(copy.titles, review.title);
  const badges = displayRunBadges(review.badges).map((id) => ({
    id,
    name: copy.badges[id].name,
    description: copy.badges[id].description
  }));
  const description = badges.find(({ id }) => id === openBadge)?.description;
  const headline = matchHeadline(review);
  return (
    <div className="bpp-review-overview">
      <div className="bpp-review-identity">
        <div className="bpp-review-title">
          <h2
            id={headingId}
            className="text-bpp-small font-medium text-bpp-text-3"
          >
            {copy.heading}
          </h2>
          {title && review.title && (
            <div className="bpp-review-title-line">
              <ReviewIcon kind="titles" id={review.title} />
              <div className="flex min-w-0 flex-col">
                <p className="text-bpp-title leading-[1.35] font-semibold text-bpp-text-1">
                  {title.name}
                </p>
                <p className="text-bpp-small text-bpp-text-2">
                  {title.description}
                </p>
              </div>
            </div>
          )}
        </div>
        <div className="bpp-review-score">
          <span className="text-bpp-micro text-bpp-text-3">
            {copy.matchLabel}
          </span>
          {headline ? (
            <span className="bpp-review-score-value">{headline.value}</span>
          ) : (
            <span className="text-bpp-body-strong font-semibold text-bpp-text-2">
              {copy.tooFew}
            </span>
          )}
          <span className="text-bpp-micro text-bpp-text-3">
            {headline
              ? fillCopy(copy.matchRates, headline.rates)
              : fillCopy(copy.choices, { count: review.scoredChoices })}
          </span>
          <span className="bpp-review-actions">
            <Button size="sm" variant="ghost" onClick={onCatalog}>
              {copy.catalog.open}
            </Button>
            {onShare && (
              <Button size="sm" onClick={onShare}>
                {copy.share.open}
              </Button>
            )}
          </span>
        </div>
        {badges.length > 0 && (
          <div className="bpp-review-badges">
            <ul
              // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
              role="list"
              className="flex flex-wrap gap-2"
            >
              {badges.map((badge) => (
                <li key={badge.id}>
                  <button
                    type="button"
                    className="bpp-review-badge"
                    title={badge.description}
                    aria-expanded={openBadge === badge.id}
                    aria-controls={descriptionId}
                    onClick={() =>
                      setOpenBadge(openBadge === badge.id ? null : badge.id)
                    }
                  >
                    <ReviewIcon
                      kind="badges"
                      id={badge.id}
                      fallback={<span className="bpp-review-badge-dot" />}
                    />
                    {badge.name}
                  </button>
                </li>
              ))}
            </ul>
            <p
              id={descriptionId}
              hidden={!description}
              className="text-bpp-small text-bpp-text-2"
            >
              {description}
            </p>
          </div>
        )}
      </div>
    </div>
  );
}

function useOfferCard(kind: ReviewChoice['kind']) {
  const { card } = useCardCatalog();
  const { encounters, stepIds } = useEncounterCatalog(kind !== 'pvp');
  return (offer: ReviewOffer) => {
    const id = offer.templateId.toLowerCase();
    const input = offerCardInput(kind, offer);
    return card({
      ...input,
      type:
        input.type === 'EventEncounter' && stepIds?.has(id)
          ? 'EncounterStep'
          : input.type,
      tier: encounters?.[id]?.tier ?? null
    });
  };
}

function Offer({
  choice,
  position,
  locale
}: {
  choice: ReviewChoice;
  position: number;
  locale: Locale;
}) {
  const copy = getSiteCopy(locale).account.review;
  const terms = gameTerms[locale];
  const offer = choice.offers[position];
  const card = useOfferCard(choice.kind)(offer);
  // A single offer was no choice, so it carries no mark.
  const mark = choice.offers.length > 1 ? offerMark(choice, position) : null;
  const meta =
    offer.winRate === null
      ? null
      : fillCopy(copy.winRate, { percent: offer.winRate });
  const markLabels: Record<OfferMark, string> = {
    matched: copy.matched,
    matchedSecond: copy.matchedSecond,
    picked: copy.yourPick,
    recommended: copy.recommended,
    second: copy.second
  };
  // Both lines are on the top band: the 2nd pick reads as strong as the 1st.
  const tie =
    (mark === 'second' || mark === 'matchedSecond') && isTopTie(choice);
  const outcome =
    choice.picked === position && choice.pveWon !== null ? choice.pveWon : null;
  return (
    <li
      className="bpp-review-offer"
      data-mark={mark ?? undefined}
      data-tie={tie || undefined}
    >
      {mark && (
        <span className="bpp-review-mark" title={tie ? copy.tie : undefined}>
          {markLabels[mark]}
        </span>
      )}
      <EncounterTile compact encounter={card} meta={meta || null} />
      {outcome !== null && (
        <Badge tone={outcome ? 'ok' : 'bad'}>
          {outcome ? terms.win : terms.loss}
        </Badge>
      )}
    </li>
  );
}

/** The hour's ten-win chance, at the end of a choice row. */
function WinRateReadout({
  choice,
  locale
}: {
  choice: ReviewChoice;
  locale: Locale;
}) {
  const copy = getSiteCopy(locale).account.review;
  const swing = winRateSwing(choice);
  if (choice.winRateBefore === null) return null;
  return (
    <span className="bpp-review-wr" data-moved={swing ? true : undefined}>
      {swing
        ? `${swing.before}% → ${swing.after}%`
        : fillCopy(copy.winRateHold, { value: choice.winRateBefore })}
      {swing && <WinRateDelta choice={choice} locale={locale} />}
    </span>
  );
}

function ChoiceRow({
  choice,
  locale,
  active,
  arrival,
  rowRef
}: {
  choice: ReviewChoice;
  locale: Locale;
  active: boolean;
  arrival: number;
  rowRef: (row: HTMLLIElement | null) => void;
}) {
  const copy = getSiteCopy(locale).account.review;
  const terms = gameTerms[locale];
  // A PvP hour offers only the fight; its row is the hour and nothing else.
  const offers = choice.kind === 'pvp' ? [] : choice.offers;
  return (
    <li
      ref={rowRef}
      tabIndex={-1}
      className="bpp-review-choice"
      data-active={active || undefined}
      // Alternates between two identical animations, so a repeated jump replays it.
      data-arrival={active ? arrival % 2 : undefined}
      data-quiet={offers.length === 0 || undefined}
    >
      <div className="bpp-review-choice-head">
        <h4 className="text-bpp-small font-semibold text-bpp-text-1 tabular-nums">
          {fillTerm(terms.replay.hour, { n: choice.hour })}
        </h4>
        <span className="text-bpp-small text-bpp-text-3">
          {choiceKindLabel(choice.kind, terms)}
        </span>
        <TagBadge tag={choice.tag} copy={copy} />
        {choice.risky && <Badge tone="warn">{copy.risky}</Badge>}
        <WinRateReadout choice={choice} locale={locale} />
      </div>
      {offers.length > 0 && (
        <ul
          // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
          role="list"
          className="bpp-review-offers"
        >
          {offers.map((offer, position) => (
            <Offer
              // Offers repeat within a choice, so the position is the identity.
              // oxlint-disable-next-line react/no-array-index-key
              key={`${position}-${offer.templateId}`}
              choice={choice}
              position={position}
              locale={locale}
            />
          ))}
        </ul>
      )}
    </li>
  );
}

function KeyMoment({
  choice,
  locale,
  onJump
}: {
  choice: ReviewChoice;
  locale: Locale;
  /** Null when the moment has nowhere to go. */
  onJump: ((index: number) => void) | null;
}) {
  const copy = getSiteCopy(locale).account.review;
  const terms = gameTerms[locale];
  const card = useOfferCard(choice.kind);
  const picked =
    choice.picked === null ? null : card(choice.offers[choice.picked]);
  const swing = winRateSwing(choice);
  const others = choice.offers.flatMap((offer, position) =>
    position === choice.picked
      ? []
      : [
          {
            position,
            card: card(offer),
            winRate: offer.winRate,
            aiFirst: choice.scorable && position === choice.recommended
          }
        ]
  );
  const body = (
    <>
      {picked && <EncounterArt compact encounter={picked} />}
      <span className="flex min-w-0 flex-1 flex-col items-start gap-1">
        <span className="flex w-full items-center justify-between gap-2">
          <span className="whitespace-nowrap text-bpp-micro text-bpp-text-3 tabular-nums">
            {fillTerm(terms.day, { n: choice.day })}
            {' · '}
            {fillTerm(terms.replay.hour, { n: choice.hour })}
          </span>
          <TagBadge tag={choice.tag} copy={copy} />
        </span>
        {(picked || swing) && (
          <span className="flex w-full min-w-0 items-center gap-2">
            {picked && (
              <span className="min-w-0 flex-1 truncate text-bpp-small font-medium text-bpp-text-1">
                {picked.name}
              </span>
            )}
            {swing && (
              <span className="bpp-review-moment-wr">
                <span className="tabular-nums">
                  {swing.before}% → {swing.after}%
                </span>
                <WinRateDelta choice={choice} locale={locale} />
              </span>
            )}
          </span>
        )}
        {others.length > 0 && (
          <span className="bpp-review-moment-alts">
            {others.map((other) => (
              <span
                // Offers repeat within a choice, so the position is the identity.
                key={other.position}
                className="bpp-review-moment-alt"
                data-ai-first={other.aiFirst || undefined}
              >
                <EncounterArt
                  compact
                  encounter={other.card}
                  className="bpp-review-mini-art"
                />
                <span className="bpp-review-moment-alt-name">
                  {other.card.name}
                </span>
                {other.winRate !== null && (
                  <span className="tabular-nums">{other.winRate}%</span>
                )}
                {other.aiFirst && (
                  <span className="bpp-review-ai-first">
                    {copy.recommended}
                  </span>
                )}
              </span>
            ))}
          </span>
        )}
      </span>
    </>
  );
  return (
    <li>
      {onJump ? (
        <button
          type="button"
          className="bpp-review-moment"
          data-review-tag={choice.tag ?? undefined}
          onClick={() => onJump(choice.index)}
        >
          {body}
        </button>
      ) : (
        <div
          className="bpp-review-moment"
          data-review-tag={choice.tag ?? undefined}
          data-static
        >
          {body}
        </div>
      )}
    </li>
  );
}

function KeyMoments({
  review,
  locale,
  onJump,
  canJump
}: {
  review: RunReview;
  locale: Locale;
  onJump: (index: number) => void;
  canJump?: (index: number) => boolean;
}) {
  const copy = getSiteCopy(locale).account.review;
  const moments = highlightChoices(review);
  return moments.length > 0 ? (
    <div className="flex flex-col gap-2">
      <h3 className="text-bpp-small font-medium text-bpp-text-3">
        {copy.keyMoments}
      </h3>
      <ol
        // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
        role="list"
        className="bpp-review-moments"
      >
        {moments.map((choice) => (
          <KeyMoment
            key={choice.index}
            choice={choice}
            locale={locale}
            onJump={canJump?.(choice.index) === false ? null : onJump}
          />
        ))}
      </ol>
    </div>
  ) : null;
}

/** The width the chart's SVG draws in; it stretches to the plot, so only proportions matter. */
const CURVE_WIDTH = 1000;
/** A win rate as a distance from the chart's top, in percent of its height. */
const y = (value: number) => 100 - value;

/** Day labels that fit side by side: each one starts at its day and none overlaps the last. */
function useFittedLabels(count: number) {
  const plot = useRef<HTMLDivElement | null>(null);
  const labels = useRef<Array<HTMLSpanElement | null>>([]);
  const [hidden, setHidden] = useState<ReadonlySet<number>>(new Set());
  useLayoutEffect(() => {
    const element = plot.current;
    if (!element) return;
    const fit = () => {
      const width = element.clientWidth;
      const next = new Set<number>();
      let edge = -Infinity;
      labels.current.slice(0, count).forEach((label, i) => {
        if (!label) return;
        const left = label.offsetLeft;
        const right = left + label.offsetWidth;
        if (left < edge + 8 || right > width) next.add(i);
        else edge = right;
      });
      setHidden((previous) =>
        previous.size === next.size && [...next].every((i) => previous.has(i))
          ? previous
          : next
      );
    };
    fit();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(fit);
    observer.observe(element);
    return () => observer.disconnect();
  }, [count]);
  return { plot, labels, hidden };
}

/**
 * The ten-win chance through the Run as one line, with a tick where each day
 * starts. Pointing at it reads out an hour; clicking jumps to that hour.
 */
function WinRateChart({
  review,
  curve,
  locale,
  onJump,
  canJump
}: {
  review: RunReview;
  curve: WinRateCurve;
  locale: Locale;
  onJump: (index: number) => void;
  canJump?: (index: number) => boolean;
}) {
  const copy = getSiteCopy(locale).account.review;
  const terms = gameTerms[locale];
  const { card } = useCardCatalog();
  const [active, setActive] = useState<number | null>(null);
  const { plot, labels, hidden } = useFittedLabels(curve.days.length);
  const last = Math.max(curve.slots - 1, 1);
  const x = (slot: number) => (slot / last) * 100;
  const sx = (slot: number) => (x(slot) * CURVE_WIDTH) / 100;
  const line = curve.points
    .map((point) => `${sx(point.slot)},${y(point.value)}`)
    .join(' ');
  const highlighted = new Set(review.highlights);
  const hour = active === null ? null : curve.hours[active];

  function readout(choice: ReviewChoice) {
    const picked = choice.picked === null ? null : choice.offers[choice.picked];
    const name = picked
      ? card(offerCardInput(choice.kind, picked)).name
      : choiceKindLabel(choice.kind, terms);
    const swing = winRateSwing(choice);
    return {
      when: `${fillTerm(terms.day, { n: choice.day })} · ${fillTerm(terms.replay.hour, { n: choice.hour })}`,
      name,
      tone: swing?.tone,
      rate: swing
        ? fillCopy(copy.winRateShiftDelta, {
            from: swing.before,
            to: swing.after,
            delta: signedPercent(swing.delta, locale)
          })
        : fillCopy(copy.winRateHold, {
            value: choice.winRateBefore as number
          })
    };
  }
  const shown = hour ? readout(hour.choice) : null;
  const jumpable = (position: number) =>
    canJump?.(curve.hours[position].choice.index) ?? true;

  /** The hour whose rise or fall is nearest the pointer. */
  function nearest(event: PointerEvent<HTMLDivElement>): number {
    const box = event.currentTarget.getBoundingClientRect();
    const slot = ((event.clientX - box.left) / Math.max(box.width, 1)) * last;
    let best = 0;
    curve.hours.forEach((entry, i) => {
      const middle = (entry.slot + entry.end.slot) / 2;
      const current = curve.hours[best];
      if (
        Math.abs(middle - slot) <
        Math.abs((current.slot + current.end.slot) / 2 - slot)
      )
        best = i;
    });
    return best;
  }

  function onKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    const end = curve.hours.length - 1;
    const from = active ?? -1;
    const moves: Record<string, number> = {
      ArrowRight: Math.min(from + 1, end),
      ArrowUp: Math.min(from + 1, end),
      ArrowLeft: Math.max(from - 1, 0),
      ArrowDown: Math.max(from - 1, 0),
      Home: 0,
      End: end
    };
    if (event.key in moves) {
      event.preventDefault();
      setActive(moves[event.key]);
    } else if (
      (event.key === 'Enter' || event.key === ' ') &&
      active !== null &&
      jumpable(active)
    ) {
      event.preventDefault();
      onJump(curve.hours[active].choice.index);
    } else if (event.key === 'Escape') {
      setActive(null);
    }
  }

  return (
    <div className="bpp-winrate">
      <div className="bpp-winrate-head" aria-live="polite">
        {shown ? (
          <>
            <span className="bpp-winrate-when">{shown.when} ·</span>
            <span className="bpp-winrate-name">{shown.name}</span>
            <span aria-hidden="true" className="bpp-winrate-when">
              ·
            </span>
            <span className="bpp-winrate-rate" data-tone={shown.tone}>
              {shown.rate}
            </span>
          </>
        ) : (
          <>
            <h3 className="text-bpp-small font-medium text-bpp-text-3">
              {copy.winRateChart}
            </h3>
            <span className="bpp-winrate-summary">
              {fillCopy(copy.winRateSummary, {
                peak: curve.peak,
                final: curve.outcome ?? curve.final
              })}
            </span>
          </>
        )}
      </div>
      <div className="bpp-winrate-chart">
        <div className="bpp-winrate-scale" aria-hidden="true">
          <span>100%</span>
          <span>50%</span>
          <span>0%</span>
        </div>
        <div className="bpp-winrate-plot" ref={plot}>
          <div className="bpp-winrate-frame">
            {curve.days.slice(1).map((entry) => (
              <span
                key={entry.day}
                aria-hidden="true"
                className="bpp-winrate-tick"
                style={{ left: `${x(entry.slot)}%` }}
              />
            ))}
            <span className="bpp-winrate-mid" aria-hidden="true" />
            <svg
              aria-hidden="true"
              viewBox={`0 0 ${CURVE_WIDTH} 100`}
              preserveAspectRatio="none"
              className="bpp-winrate-svg"
            >
              <polygon
                points={`${sx(curve.points[0].slot)},100 ${line} ${sx((curve.points.at(-1) as WinRatePoint).slot)},100`}
                fill="var(--bpp-accent)"
                fillOpacity="0.1"
              />
              <polyline
                points={line}
                fill="none"
                stroke="var(--bpp-accent)"
                strokeWidth="2"
                strokeLinejoin="round"
                strokeLinecap="round"
                vectorEffect="non-scaling-stroke"
              />
            </svg>
            {hour && (
              <span
                aria-hidden="true"
                className="bpp-winrate-guide"
                style={{ left: `${x(hour.end.slot)}%` }}
              />
            )}
            {curve.hours.map((entry) =>
              highlighted.has(entry.choice.index) ? (
                <span
                  key={entry.choice.index}
                  aria-hidden="true"
                  className="bpp-winrate-dot"
                  data-review-tag={entry.choice.tag ?? undefined}
                  style={{
                    left: `${x(entry.end.slot)}%`,
                    top: `${y(entry.end.value)}%`
                  }}
                />
              ) : null
            )}
            {hour && (
              <span
                aria-hidden="true"
                className="bpp-winrate-dot"
                data-active
                data-review-tag={hour.choice.tag ?? undefined}
                style={{
                  left: `${x(hour.end.slot)}%`,
                  top: `${y(hour.end.value)}%`
                }}
              />
            )}
            <div
              role="slider"
              tabIndex={0}
              aria-label={copy.winRateChart}
              aria-valuemin={1}
              aria-valuemax={curve.hours.length}
              aria-valuenow={active === null ? undefined : active + 1}
              aria-valuetext={
                shown
                  ? `${shown.when} · ${shown.name} · ${shown.rate}`
                  : undefined
              }
              className="bpp-winrate-hit"
              data-jump={active !== null && jumpable(active) ? true : undefined}
              onPointerMove={(event) => {
                if (
                  event.pointerType === 'mouse' ||
                  event.pointerType === 'pen'
                )
                  setActive(nearest(event));
              }}
              onPointerLeave={(event) => {
                if (event.pointerType === 'mouse') setActive(null);
              }}
              onPointerUp={(event) => {
                const target = nearest(event);
                // A tap reads an hour out first; tapping it again jumps.
                if (event.pointerType === 'touch' && target !== active) {
                  setActive(target);
                  return;
                }
                setActive(target);
                if (jumpable(target)) onJump(curve.hours[target].choice.index);
              }}
              onKeyDown={onKeyDown}
              onBlur={() => setActive(null)}
            />
          </div>
          <div className="bpp-winrate-days" aria-hidden="true">
            {curve.days.map((entry, i) => (
              <span
                key={entry.day}
                ref={(label) => {
                  labels.current[i] = label;
                }}
                data-hidden={hidden.has(i) || undefined}
                style={{ left: `${x(entry.slot)}%` }}
              >
                {fillTerm(terms.day, { n: entry.day })}
              </span>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}

function Choices({
  review,
  curve,
  locale
}: {
  review: RunReview;
  curve: WinRateCurve | null;
  locale: Locale;
}) {
  const copy = getSiteCopy(locale).account.review;
  const terms = gameTerms[locale];
  const [filter, setFilter] = useState<ReviewFilter>('all');
  const [requestedDay, setRequestedDay] = useState<number | null>(null);
  // `jump` counts the jumps, so jumping to the same moment again scrolls again.
  const [target, setTarget] = useState<{ index: number; jump: number } | null>(
    null
  );
  const rows = useRef(new Map<number, HTMLLIElement>());
  const filterName = useId();
  const days = reviewDays(review, filter);
  const day = selectedDay(days, requestedDay);
  const choices = dayChoices(review, day, filter);

  useEffect(() => {
    if (target === null) return;
    const row = rows.current.get(target.index);
    if (!row) return;
    // jsdom and old browsers have no scrollIntoView.
    row.scrollIntoView?.({
      block: 'center',
      behavior: window.matchMedia?.('(prefers-reduced-motion: reduce)').matches
        ? 'auto'
        : 'smooth'
    });
    row.focus({ preventScroll: true });
  }, [target]);

  function jumpTo(index: number) {
    const jump = highlightJump(review, index, filter);
    if (jump === null) return;
    setFilter(jump.filter);
    setRequestedDay(jump.day);
    setTarget((previous) => ({ index, jump: (previous?.jump ?? 0) + 1 }));
  }

  return (
    <div className="bpp-review-body">
      {curve && (
        <WinRateChart
          review={review}
          curve={curve}
          locale={locale}
          onJump={jumpTo}
        />
      )}
      <KeyMoments review={review} locale={locale} onJump={jumpTo} />
      <div className="bpp-review-toolbar">
        <div
          role="group"
          aria-label={terms.replay.dayNav}
          className="bpp-review-days"
        >
          {days.map((entry) => (
            <FilterPill
              key={entry.day}
              pressed={entry.day === day}
              onClick={() => {
                setRequestedDay(entry.day);
                setTarget(null);
              }}
            >
              {fillTerm(terms.day, { n: entry.day })}
              {entry.highlighted && (
                <span aria-hidden="true" className="bpp-review-dot" />
              )}
            </FilterPill>
          ))}
        </div>
        <SegmentedControl<ReviewFilter>
          label={copy.filterLabel}
          name={filterName}
          value={filter}
          options={REVIEW_FILTERS.map((value) => ({
            value,
            label: copy.filters[value]
          }))}
          onChange={(value) => {
            setFilter(value);
            setTarget(null);
          }}
        />
      </div>
      {choices.length === 0 ? (
        <p className="text-bpp-small text-bpp-text-3">{copy.noMatches}</p>
      ) : (
        <ol
          // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
          role="list"
          className="bpp-review-choices"
        >
          {choices.map((choice) => (
            <ChoiceRow
              key={choice.index}
              choice={choice}
              locale={locale}
              active={target?.index === choice.index}
              arrival={target?.jump ?? 0}
              rowRef={(row) => {
                if (row) rows.current.set(choice.index, row);
                else rows.current.delete(choice.index);
              }}
            />
          ))}
        </ol>
      )}
    </div>
  );
}

/** The Run replay a review sits above: key moments jump into it and it shows the hourly choices. */
export type ReviewReplayLink = {
  alignment: ReviewReplayAlignment;
  onJump: (step: ReplayStepRef) => void;
};

/** Needs a `CardCatalog` above it for the encounter names and art. */
export function RunReviewView({
  review,
  locale,
  share,
  replay
}: {
  review: RunReview;
  locale: Locale;
  /** Without it the review offers no share action. */
  share?: ReviewShareSource;
  /** With it the review leaves its hourly list to the Run replay below. */
  replay?: ReviewReplayLink;
}) {
  const headingId = useId();
  const [sharing, setSharing] = useState(false);
  const [browsing, setBrowsing] = useState(false);
  const finalWins = share?.wins;
  const curve = useMemo(
    () => winRateCurve(review, finalWins),
    [review, finalWins]
  );
  const canJump = (index: number) =>
    replay?.alignment.byChoiceIndex.has(index) ?? false;
  const jump = (index: number) => {
    const step = replay?.alignment.byChoiceIndex.get(index);
    if (step) replay?.onJump(step);
  };
  return (
    <section
      aria-labelledby={headingId}
      className="bpp-panel bpp-review"
      data-review-root
    >
      <Overview
        review={review}
        locale={locale}
        headingId={headingId}
        onShare={share ? () => setSharing(true) : null}
        onCatalog={() => setBrowsing(true)}
      />
      {replay
        ? (curve || highlightChoices(review).length > 0) && (
            <div className="bpp-review-body">
              {curve && (
                <WinRateChart
                  review={review}
                  curve={curve}
                  locale={locale}
                  canJump={canJump}
                  onJump={jump}
                />
              )}
              <KeyMoments
                review={review}
                locale={locale}
                canJump={canJump}
                onJump={jump}
              />
            </div>
          )
        : review.choices.length > 0 && (
            <Choices review={review} curve={curve} locale={locale} />
          )}
      {share && sharing && (
        <Suspense fallback={null}>
          <ReviewShareModal
            review={review}
            source={share}
            locale={locale}
            onClose={() => setSharing(false)}
          />
        </Suspense>
      )}
      {browsing && (
        <Suspense fallback={null}>
          <ReviewCatalogModal
            locale={locale}
            currentRun={{
              title: review.title,
              badges: review.badges,
              tags: new Set(
                review.choices.flatMap((choice) => choice.tag ?? [])
              )
            }}
            onClose={() => setBrowsing(false)}
          />
        </Suspense>
      )}
    </section>
  );
}

/** The Run's review; null when it does not exist. The Run page's review and replay share it. */
export function useRunReview(runId: string) {
  return useQuery({
    queryKey: [...ACCOUNT_QUERY, 'run-review', runId],
    enabled: runId !== '',
    queryFn: async ({ signal }) => {
      const body = await loadRunReview(runId, signal);
      return body === null ? null : decodeRunReview(body);
    },
    staleTime: Infinity,
    retry: false
  });
}

/** Stable while its inputs are, as `DecisionReplay` rebuilds every step view when it changes. */
export function useReviewStepMarks(
  alignment: ReviewReplayAlignment | null,
  locale: Locale
): ((context: ReplayStepContext) => ReplayStepAnnotation | null) | undefined {
  return useMemo(
    () => (alignment === null ? undefined : reviewStepMarks(alignment, locale)),
    [alignment, locale]
  );
}

/**
 * Marks the review puts on the Run replay: on a chosen step its tag, whether
 * the pick matched the AI's top picks, and the monster's win rate; on each
 * skipped option its AI rank and monster win rate.
 */
export function reviewStepMarks(
  alignment: ReviewReplayAlignment,
  locale: Locale
): (context: ReplayStepContext) => ReplayStepAnnotation | null {
  const copy = getSiteCopy(locale).account.review;
  const pickLabels: Partial<Record<OfferMark, string>> = {
    matched: copy.matched,
    matchedSecond: copy.matchedSecond
  };
  const meta = (offer: ReviewOffer) =>
    offer.winRate === null
      ? null
      : fillCopy(copy.winRate, { percent: offer.winRate });
  return ({ visitIndex, stepIndex, step }) => {
    const choice = alignment.byStepKey.get(
      replayStepKey(visitIndex, stepIndex)
    );
    if (choice === undefined) return null;
    // A single offer was no choice, so it carries no mark.
    const marked = choice.offers.length > 1;
    const pickMark =
      marked && choice.picked !== null
        ? offerMark(choice, choice.picked)
        : null;
    const pickLabel = pickMark ? pickLabels[pickMark] : undefined;
    const picked = choice.picked === null ? null : choice.offers[choice.picked];

    // Pair each offered card with its review offer; the chosen card takes
    // the picked offer first, so a repeated template still maps one to one.
    const free = new Set(choice.offers.keys());
    const offered = step.moment?.offer ?? [];
    const pairs = new Map<string, number>();
    const take = (instanceId: string, templateId: string | null) => {
      const position = [...free].find(
        (at) => choice.offers[at].templateId === templateId
      );
      if (position === undefined) return;
      free.delete(position);
      pairs.set(instanceId, position);
    };
    const chosen = offered.find(
      (card) => card.instanceId === step.moment?.chosen
    );
    if (
      chosen &&
      picked &&
      chosen.templateId === picked.templateId &&
      choice.picked !== null
    ) {
      free.delete(choice.picked);
      pairs.set(chosen.instanceId, choice.picked);
    }
    for (const card of offered) {
      if (!pairs.has(card.instanceId)) take(card.instanceId, card.templateId);
    }
    const options = new Map<
      string,
      {
        badge?: string;
        meta: string | null;
        highlight?: 'primary' | 'secondary';
      }
    >();
    for (const [instanceId, position] of pairs) {
      const mark = marked ? offerMark(choice, position) : null;
      options.set(instanceId, {
        meta: meta(choice.offers[position]),
        ...(mark === 'recommended'
          ? { badge: copy.recommended, highlight: 'primary' as const }
          : mark === 'second'
            ? { badge: copy.second, highlight: 'secondary' as const }
            : {})
      });
    }
    return {
      annotations: (
        <>
          <TagBadge tag={choice.tag} copy={copy} />
          {pickLabel && (
            <span className="bpp-review-step-mark" data-mark={pickMark}>
              {pickLabel}
            </span>
          )}
          <WinRateDelta
            choice={choice}
            locale={locale}
            className="bpp-review-step-mark bpp-review-dw"
          />
          {picked?.winRate != null && (
            <span className="bpp-review-step-meta">
              {fillCopy(copy.winRate, { percent: picked.winRate })}
            </span>
          )}
        </>
      ),
      options
    };
  };
}
