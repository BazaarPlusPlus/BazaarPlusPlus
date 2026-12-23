import type { AccountRecord } from './account-api';

/** Ten wins is a full run in The Bazaar, whatever the losses. */
const TEN_WINS = 10;

export type HeroRecord = {
  hero: string;
  latestRating: number | null;
  runs: number;
  avgVictories: number;
  tenWins: number;
};

export type RatingPoint = {
  endedAtMs: number;
  rating: number;
  rank: string | null;
};

export type RecordStats = {
  selectedHero: string | null;
  runs: number;
  avgVictories: number;
  tenWins: number;
  /** The sum of each Run's rating change: the net change over the window. */
  ratingChange: number | null;
  heroes: HeroRecord[];
  days: RecordDay[];
  peakRating: number | null;
  ratingMode: 'peak' | 'hero';
  /** Season peaks or a single hero's live ratings, oldest first. */
  rating: RatingPoint[];
};

export type RecordDay = { dayStartMs: number; runs: AccountRecord[] };

function average(values: number[]): number {
  return values.length === 0
    ? 0
    : values.reduce((sum, value) => sum + value, 0) / values.length;
}

function newestFirst(runs: readonly AccountRecord[]): AccountRecord[] {
  return [...runs].sort(
    (a, b) => b.ended_at_ms - a.ended_at_ms || (a.run_id < b.run_id ? 1 : -1)
  );
}

function wins(run: AccountRecord): number {
  return run.victories ?? 0;
}

function runPeak(run: AccountRecord): number | null {
  return run.final_player_peak_rating ?? run.final_player_rating;
}

export function recordStats(
  allRuns: readonly AccountRecord[],
  selectedHero: string | null = null
): RecordStats {
  // Upload order can differ from play order. Keep the account peak and hero
  // comparison independent of the selected hero.
  const ordered = newestFirst(allRuns);
  const byHero = new Map<string, AccountRecord[]>();
  let peakRating: number | null = null;
  for (const run of ordered) {
    const peak = runPeak(run);
    if (peak != null && (peakRating == null || peak > peakRating))
      peakRating = peak;
    if (run.hero == null) continue;
    const heroRuns = byHero.get(run.hero);
    if (heroRuns) heroRuns.push(run);
    else byHero.set(run.hero, [run]);
  }
  // A refetch can remove the selected hero's last run from the window.
  const selectedRuns =
    selectedHero == null ? undefined : byHero.get(selectedHero);
  const runs = selectedRuns ?? ordered;
  const ratingMode = selectedRuns ? 'hero' : 'peak';
  const deltas = runs.flatMap((run) =>
    run.final_player_rating_delta == null ? [] : [run.final_player_rating_delta]
  );
  return {
    selectedHero: selectedRuns ? selectedHero : null,
    runs: runs.length,
    avgVictories: average(runs.map(wins)),
    tenWins: runs.filter((run) => wins(run) >= TEN_WINS).length,
    ratingChange:
      deltas.length === 0 ? null : deltas.reduce((sum, d) => sum + d, 0),
    heroes: [...byHero]
      .map(([hero, heroRuns]) => ({
        hero,
        latestRating:
          heroRuns.find((run) => run.final_player_rating != null)
            ?.final_player_rating ?? null,
        runs: heroRuns.length,
        avgVictories: average(heroRuns.map(wins)),
        tenWins: heroRuns.filter((run) => wins(run) >= TEN_WINS).length
      }))
      .sort((a, b) => b.runs - a.runs || a.hero.localeCompare(b.hero)),
    days: groupByDay(runs),
    peakRating,
    ratingMode,
    rating: runs.toReversed().flatMap((run) => {
      const rating =
        ratingMode === 'peak' ? runPeak(run) : run.final_player_rating;
      return rating == null
        ? []
        : [{ endedAtMs: run.ended_at_ms, rating, rank: run.final_player_rank }];
    })
  };
}

function groupByDay(runs: readonly AccountRecord[]): RecordDay[] {
  const days: RecordDay[] = [];
  for (const run of runs) {
    const ended = new Date(run.ended_at_ms);
    const dayStartMs = new Date(
      ended.getFullYear(),
      ended.getMonth(),
      ended.getDate()
    ).getTime();
    const last = days.at(-1);
    if (last?.dayStartMs === dayStartMs) last.runs.push(run);
    else days.push({ dayStartMs, runs: [run] });
  }
  return days;
}
