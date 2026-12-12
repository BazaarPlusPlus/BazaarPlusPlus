/** The encounter-choice review of one Run, as `GET /api/runs/<run_id>/review` returns it. */
import {
  playbackSteps,
  type CardInput,
  type GameTerms,
  type ReplayVisit
} from '@bazaarplusplus/ui/game';

import type { Locale } from '../../app/router';
import { getIntlLocale } from '../../shared/lib/intl-locale';

export const REVIEW_FILTERS = ['all', 'highlights', 'pve'] as const;
export type ReviewFilter = (typeof REVIEW_FILTERS)[number];

export type ReviewChoiceKind = 'start' | 'encounter' | 'monster' | 'pvp';

export type ReviewOffer = {
  templateId: string;
  /** `top`, `alt` or `bold`; another id is kept and shows no label. */
  band: string | null;
  /** The monster's win rate in percent, rounded to tens; null for other offers. */
  winRate: number | null;
  /** 1 for the 1st pick, 2 for the 2nd pick, else null. */
  rank: number | null;
};

export type ReviewChoice = {
  /** Position in the review; `highlights` refers to it. */
  index: number;
  day: number;
  /** The hour of the encounter the choice leads to, as the Run replay numbers it. */
  hour: number;
  kind: ReviewChoiceKind;
  /** False when the choice does not count, such as a single option. */
  scorable: boolean;
  picked: number | null;
  recommended: number | null;
  offers: ReviewOffer[];
  tag: string | null;
  /** A monster picked over a safer one. */
  risky: boolean;
  /** The outcome of the monster fight; null without one. */
  pveWon: boolean | null;
  /** The ten-win chance entering this hour, in whole percent; it runs on across days. */
  winRateBefore: number | null;
  /** How far this hour moved the ten-win chance, in percentage points. */
  winRateDelta: number | null;
};

export type RunReview = {
  /** Null when too few choices count. */
  score: number | null;
  title: string | null;
  /** Every badge the Run earned; `displayRunBadges` picks the ones shown. */
  badges: string[];
  scoredChoices: number;
  /** Positions of the key moments, most notable first. */
  highlights: number[];
  choices: ReviewChoice[];
  /** Scored choices that took the 1st pick. */
  top1Hits: number;
  /** Scored choices that took the 1st or the 2nd pick. */
  top2Hits: number;
};

const KINDS: Record<string, ReviewChoiceKind> = {
  s: 'start',
  e: 'encounter',
  m: 'monster',
  p: 'pvp'
};

function record(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

function finite(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

function offerIndex(value: unknown, offers: number): number | null {
  return typeof value === 'number' &&
    Number.isInteger(value) &&
    value >= 0 &&
    value < offers
    ? value
    : null;
}

function count(value: unknown): number | null {
  return typeof value === 'number' && Number.isInteger(value) && value >= 0
    ? value
    : null;
}

function intIn(value: unknown, min: number, max: number): number | null {
  return typeof value === 'number' &&
    Number.isInteger(value) &&
    value >= min &&
    value <= max
    ? value
    : null;
}

/** `[templateId, band, monsterWinRate, rank]`. */
function decodeOffer(value: unknown): ReviewOffer[] {
  if (!Array.isArray(value)) return [];
  const templateId = text(value[0]);
  return templateId === null
    ? []
    : [
        {
          templateId,
          band: text(value[1]),
          winRate: finite(value[2]),
          rank: intIn(value[3], 1, 2)
        }
      ];
}

function decodeChoice(value: unknown, index: number): ReviewChoice[] {
  const c = record(value);
  const day = finite(c?.d);
  const hour = finite(c?.h);
  if (c === null || day === null || hour === null) return [];
  const offers = Array.isArray(c.o) ? c.o.flatMap(decodeOffer) : [];
  // An offer the page cannot show would shift the picked and recommended positions.
  const complete = Array.isArray(c.o) && offers.length === c.o.length;
  return [
    {
      index,
      day,
      // The game counts the hour up when a choice is made: the choice recorded at
      // hour h opens the encounter the Run replay shows under hour h + 1.
      hour: hour + 1,
      kind: KINDS[String(c.k)] ?? 'encounter',
      scorable: c.ok === 1,
      picked: complete ? offerIndex(c.p, offers.length) : null,
      recommended: complete ? offerIndex(c.r, offers.length) : null,
      offers,
      tag: text(c.tag),
      risky: c.rk === 1,
      pveWon: c.pw === 1 ? true : c.pw === 0 ? false : null,
      winRateBefore: intIn(c.wr, 0, 100),
      winRateDelta: intIn(c.dw, -100, 100)
    }
  ];
}

/**
 * Reads what it can and drops the rest: an unknown id stays a string for the
 * page to skip, and a malformed choice keeps its position so `highlights`
 * still points at the right one.
 */
export function decodeRunReview(value: unknown): RunReview {
  const root = record(value);
  if (root === null || !Array.isArray(root.c)) {
    throw new Error('Invalid Run review');
  }
  const slots = root.c.map(decodeChoice);
  return {
    score: finite(root.s),
    title: text(root.title),
    badges: (Array.isArray(root.badges) ? root.badges : []).flatMap(
      (badge) => text(badge) ?? []
    ),
    scoredChoices: count(root.n) ?? 0,
    highlights: (Array.isArray(root.hl) ? root.hl : []).filter(
      (index): index is number =>
        typeof index === 'number' && slots[index]?.length === 1
    ),
    choices: slots.flat(),
    top1Hits: count(root.t1) ?? 0,
    top2Hits: count(root.t2) ?? 0
  };
}

export function matchesFilter(
  review: RunReview,
  choice: ReviewChoice,
  filter: ReviewFilter
): boolean {
  if (filter === 'highlights') return review.highlights.includes(choice.index);
  if (filter === 'pve') return choice.kind === 'monster';
  return true;
}

export type ReviewDay = { day: number; highlighted: boolean };

/** The days that have a choice under the filter, in order. */
export function reviewDays(
  review: RunReview,
  filter: ReviewFilter
): ReviewDay[] {
  const days = new Map<number, boolean>();
  for (const choice of review.choices) {
    if (!matchesFilter(review, choice, filter)) continue;
    days.set(
      choice.day,
      (days.get(choice.day) ?? false) ||
        review.highlights.includes(choice.index)
    );
  }
  return [...days]
    .sort(([a], [b]) => a - b)
    .map(([day, highlighted]) => ({ day, highlighted }));
}

/** The requested day when the filter still shows it, else the first day that it shows. */
export function selectedDay(
  days: readonly ReviewDay[],
  requested: number | null
): number | null {
  return days.some(({ day }) => day === requested)
    ? requested
    : (days[0]?.day ?? null);
}

export function dayChoices(
  review: RunReview,
  day: number | null,
  filter: ReviewFilter
): ReviewChoice[] {
  return review.choices.filter(
    (choice) => choice.day === day && matchesFilter(review, choice, filter)
  );
}

export function highlightChoices(review: RunReview): ReviewChoice[] {
  return review.highlights.flatMap(
    (index) => review.choices.find((choice) => choice.index === index) ?? []
  );
}

/** Where a key moment lives: its day, and the current filter unless that would hide it. */
export function highlightJump(
  review: RunReview,
  index: number,
  filter: ReviewFilter
): { day: number; filter: ReviewFilter } | null {
  const target = review.choices.find((choice) => choice.index === index);
  if (target === undefined) return null;
  return {
    day: target.day,
    filter: matchesFilter(review, target, filter) ? filter : 'all'
  };
}

export type ReplayStepRef = { visitIndex: number; stepIndex: number };

export type ReviewReplayAlignment = {
  /** Where each review choice lives in the Run replay. */
  byChoiceIndex: ReadonlyMap<number, ReplayStepRef>;
  /** The review choice behind each replay step, keyed `${visitIndex}:${stepIndex}`. */
  byStepKey: ReadonlyMap<string, ReviewChoice>;
  /** Days with a key moment. */
  highlightedDays: ReadonlySet<number>;
};

export function replayStepKey(visitIndex: number, stepIndex: number): string {
  return `${visitIndex}:${stepIndex}`;
}

/**
 * Pairs each review choice with the replay step that made it: a chosen step
 * (`chose`, no failure status) on the same day whose offer shares templates
 * with the choice. Step positions are those of `playbackSteps`, as
 * `DecisionReplay` shows them. Each step pairs at most once, in Run order.
 */
export function alignReviewToReplay(
  review: RunReview,
  replay: readonly ReplayVisit[]
): ReviewReplayAlignment {
  const steps = replay.flatMap((entry, visitIndex) => {
    const { day, hour } = entry.visit;
    if (day === null) return [];
    return playbackSteps(entry).flatMap((step, stepIndex) => {
      const offer = step.moment?.offer;
      return step.verb === 'chose' && step.status === null && offer?.length
        ? [
            {
              visitIndex,
              stepIndex,
              day,
              hour,
              offer: offer.map((card) => card.templateId),
              picked: step.card?.templateId ?? null
            }
          ]
        : [];
    });
  });
  const used = new Set<number>();
  const byChoiceIndex = new Map<number, ReplayStepRef>();
  const byStepKey = new Map<string, ReviewChoice>();
  for (const choice of review.choices) {
    const ids = choice.offers.map((offer) => offer.templateId);
    const pickedId = choice.picked === null ? null : ids[choice.picked];
    let best = -1;
    let bestScore = -1;
    steps.forEach((step, position) => {
      if (used.has(position) || step.day !== choice.day) return;
      // An instant visit (rest, income) is recorded before the clock moves on,
      // one hour before the hour the review gives its choice.
      const lag = step.hour === null ? null : choice.hour - step.hour;
      if (lag !== 0 && lag !== 1) return;
      const overlap = ids.filter((id) => step.offer.includes(id)).length;
      if (overlap === 0) return;
      const score =
        (lag === 0 ? 100 : 0) +
        (pickedId !== null && step.picked === pickedId ? 10 : 0) +
        overlap;
      if (score > bestScore) {
        best = position;
        bestScore = score;
      }
    });
    if (best < 0) continue;
    used.add(best);
    const { visitIndex, stepIndex } = steps[best];
    byChoiceIndex.set(choice.index, { visitIndex, stepIndex });
    byStepKey.set(replayStepKey(visitIndex, stepIndex), choice);
  }
  const highlightedDays = new Set(
    highlightChoices(review).map((choice) => choice.day)
  );
  return { byChoiceIndex, byStepKey, highlightedDays };
}

export type OfferMark =
  | 'matched'
  | 'matchedSecond'
  | 'picked'
  | 'recommended'
  | 'second';

/**
 * The AI match headline: matched choices over scored ones ("43 / 65") with
 * the 1st- and top-2 rates below, in whole percent. A count, so it never
 * reads like a ten-win chance. Null with too few choices.
 */
export function matchHeadline(
  review: RunReview
): { value: string; rates: { top1: number; top2: number } } | null {
  const scored = review.scoredChoices;
  if (review.score === null || scored <= 0) return null;
  const hits = (value: number) => Math.min(value, scored);
  const percent = (value: number) => Math.round((hits(value) / scored) * 100);
  return {
    value: `${hits(review.top1Hits)} / ${scored}`,
    rates: { top1: percent(review.top1Hits), top2: percent(review.top2Hits) }
  };
}

/** The 2nd pick of a scored choice: the ranks show an order, whatever the band. */
export function isSecondPick(choice: ReviewChoice, position: number): boolean {
  return (
    choice.scorable &&
    choice.offers.length >= 2 &&
    choice.offers[position]?.rank === 2
  );
}

/** The 1st and the 2nd pick are both on the top line. */
export function isTopTie(choice: ReviewChoice): boolean {
  const first = choice.offers.find((offer) => offer.rank === 1);
  const second = choice.offers.findIndex((offer) => offer.rank === 2);
  return (
    first?.band === 'top' &&
    second >= 0 &&
    choice.offers[second].band === 'top' &&
    isSecondPick(choice, second)
  );
}

/** One mark per offer: a pick that is also a ranked pick reads as one. */
export function offerMark(
  choice: ReviewChoice,
  position: number
): OfferMark | null {
  const picked = choice.picked === position;
  // Ranks label scored choices only, the same as the 2nd pick.
  const first = choice.scorable && choice.offers[position]?.rank === 1;
  const second = isSecondPick(choice, position);
  if (picked && first) return 'matched';
  if (picked && second) return 'matchedSecond';
  if (picked) return 'picked';
  if (first) return 'recommended';
  return second ? 'second' : null;
}

/** The ten-win chance after this hour; null unless both ends are known. */
export function winRateAfter(choice: ReviewChoice): number | null {
  return choice.winRateBefore === null || choice.winRateDelta === null
    ? null
    : Math.min(100, Math.max(0, choice.winRateBefore + choice.winRateDelta));
}

/** How an hour moved the ten-win chance; null when it did not move or an end is unknown. */
export function winRateSwing(choice: ReviewChoice): {
  before: number;
  after: number;
  delta: number;
  tone: 'up' | 'down';
} | null {
  const after = winRateAfter(choice);
  const delta = choice.winRateDelta;
  return after === null || delta === null || delta === 0
    ? null
    : {
        before: choice.winRateBefore as number,
        after,
        delta,
        tone: delta > 0 ? 'up' : 'down'
      };
}

/** The catalog card of an offer: a monster offer carries a win rate. */
export function offerCardInput(
  kind: ReviewChoiceKind,
  offer: ReviewOffer
): CardInput {
  return {
    templateId: offer.templateId,
    type:
      kind === 'pvp'
        ? 'PvpEncounter'
        : offer.winRate !== null
          ? 'CombatEncounter'
          : 'EventEncounter',
    tier: null,
    enchant: null
  };
}

export function choiceKindLabel(
  kind: ReviewChoiceKind,
  terms: GameTerms
): string {
  return {
    start: terms.replay.verbs.start,
    encounter: terms.replay.kinds.encounter,
    monster: terms.replay.kinds.monster,
    pvp: terms.pvp
  }[kind];
}

/** "+50%" or "-13%": a change in percentage points, signed. */
export function signedPercent(delta: number, locale: Locale): string {
  const signed = new Intl.NumberFormat(getIntlLocale(locale), {
    signDisplay: 'exceptZero'
  });
  return `${signed.format(delta)}%`;
}

export type WinRatePoint = {
  /** Position on the x axis, counted in hours; each day ends one slot after its last hour. */
  slot: number;
  value: number;
};

export type WinRateHour = {
  choice: ReviewChoice;
  /** The slot of the hour's entering chance. */
  slot: number;
  /** Where the hour lands: its chance after, else the one it entered with. */
  end: WinRatePoint;
};

export type WinRateCurve = {
  /** One line through the whole Run; each day re-opens on its first hour's entering chance. */
  points: WinRatePoint[];
  /** Where each day starts on the line. */
  days: Array<{ day: number; slot: number }>;
  hours: WinRateHour[];
  /** The number of slots, from 0 to `slots - 1`. */
  slots: number;
  /** Over the hours only; the outcome point does not count. */
  peak: number;
  /** The last hour's chance after, before the outcome. */
  final: number;
  /** The Run's outcome as the last point: 100 at 10 wins, else 0; null when unknown. */
  outcome: number | null;
};

/**
 * The ten-win chance hour by hour as one line: each hour starts at its
 * entering chance, and each day closes with its last hour's chance after.
 * With `finalWins` the line ends one slot later on the outcome. Null with
 * fewer than two hours that carry a chance.
 */
export function winRateCurve(
  review: RunReview,
  finalWins?: number | null
): WinRateCurve | null {
  const known = review.choices.filter(
    (choice) => choice.winRateBefore !== null
  );
  if (known.length < 2) return null;
  const points: WinRatePoint[] = [];
  const days: WinRateCurve['days'] = [];
  const hours: WinRateHour[] = [];
  let slot = 0;
  known.forEach((choice, i) => {
    const before = choice.winRateBefore as number;
    if (days.at(-1)?.day !== choice.day) days.push({ day: choice.day, slot });
    points.push({ slot, value: before });
    const after = winRateAfter(choice);
    hours.push({
      choice,
      slot,
      end:
        after === null
          ? { slot, value: before }
          : { slot: slot + 1, value: after }
    });
    slot += 1;
    if (known[i + 1]?.day !== choice.day) {
      if (after !== null) points.push({ slot, value: after });
      slot += 1;
    }
  });
  const outcome =
    finalWins === null || finalWins === undefined
      ? null
      : finalWins >= 10
        ? 100
        : 0;
  if (outcome !== null) {
    points.push({ slot, value: outcome });
    slot += 1;
  }
  return {
    points,
    days,
    hours,
    slots: slot,
    peak: Math.max(
      ...hours.map(({ end }) => end.value),
      ...known.map((c) => c.winRateBefore as number)
    ),
    final: (hours.at(-1) as WinRateHour).end.value,
    outcome
  };
}

/** What the share card needs beyond the review, and where its share id comes from. */
export type ReviewShareSource = {
  hero: string | null;
  wins: number | null;
  losses: number | null;
  days: number | null;
  /** Known on the shared page. */
  shareId?: string;
  /** On the owner's Run page: the dialog asks the server for a share id once. */
  runId?: string;
};

/** The last day with a choice: the Run page has no day count of its own. */
export function lastReviewDay(review: RunReview): number | null {
  return review.choices.reduce<number | null>(
    (last, choice) => (last === null || choice.day > last ? choice.day : last),
    null
  );
}

export type SharedReviewMeta = {
  shareId: string;
  hero: string | null;
  wins: number | null;
  losses: number | null;
  prestige: number | null;
  days: number | null;
};

/** The Run facts a shared review carries beside the review fields. */
export function decodeSharedReviewMeta(
  value: unknown,
  shareId: string
): SharedReviewMeta {
  const root = record(value);
  return {
    shareId: text(root?.shareId) ?? shareId,
    hero: text(root?.hero),
    wins: count(root?.wins),
    losses: count(root?.losses),
    prestige: count(root?.prestige),
    days: intIn(root?.days, 1, Number.MAX_SAFE_INTEGER)
  };
}
