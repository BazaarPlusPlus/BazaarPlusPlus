import { describe, expect, test } from 'vite-plus/test';

import type { AccountRecord } from '../src/features/account/account-api';
import { recordStats } from '../src/features/account/records';

function run(
  time: number,
  hero: string,
  rating: number | null,
  peak: number | null
): AccountRecord {
  return {
    run_id: String(time),
    ended_at_ms: time,
    hero,
    victories: 5,
    losses: 2,
    prestige: null,
    final_player_rank: null,
    final_player_rating: rating,
    final_player_rating_delta: null,
    final_player_peak_rating: peak
  };
}

describe('record ratings', () => {
  // Late uploads interleave heroes in a different order from play.
  const runs = [
    run(3, 'Vanessa', 938, 961),
    run(1, 'Vanessa', 950, 950),
    run(4, 'Dooley', 982, 982),
    run(2, 'Dooley', 961, 961),
    run(5, 'Vanessa', null, 982)
  ];

  test('all heroes track only the account peak in play order', () => {
    const stats = recordStats(runs);
    expect(stats.ratingMode).toBe('peak');
    expect(stats.peakRating).toBe(982);
    expect(stats.rating.map((p) => p.rating)).toEqual([
      950, 961, 961, 982, 982
    ]);
  });

  test('switching heroes isolates live ratings and keeps the account peak', () => {
    const stats = recordStats(runs, 'Vanessa');
    expect(stats.ratingMode).toBe('hero');
    expect(stats.rating.map((p) => p.rating)).toEqual([950, 938]);
    expect(stats.peakRating).toBe(982);
    expect(stats.runs).toBe(3);
    expect(stats.days.flatMap((day) => day.runs.map((r) => r.run_id))).toEqual([
      '5',
      '3',
      '1'
    ]);
    expect(recordStats(runs, 'Dooley').rating.map((p) => p.rating)).toEqual([
      961, 982
    ]);
  });

  test('a hero missing from the current window uses all-hero stats', () => {
    const remaining = [run(2, 'Mak', 938, 961)];
    expect(recordStats(remaining, 'Vanessa')).toEqual(recordStats(remaining));
  });

  test('each hero shows the latest known live rating, including zero', () => {
    const stats = recordStats([
      ...runs,
      run(6, 'Mak', null, null),
      run(7, 'Stelle', 0, 982)
    ]);
    expect(
      stats.heroes.map(({ hero, latestRating }) => [hero, latestRating])
    ).toEqual([
      ['Vanessa', 938],
      ['Dooley', 982],
      ['Mak', null],
      ['Stelle', 0]
    ]);
  });

  test('legacy runs use the recorded rating and its maximum when peak is absent', () => {
    const legacy = [run(1, 'Mak', 920, null), run(2, 'Mak', 910, null)];
    const stats = recordStats(legacy);
    expect(stats.ratingMode).toBe('peak');
    expect(stats.peakRating).toBe(920);
    expect(stats.rating.map((p) => p.rating)).toEqual([920, 910]);
    expect(stats.heroes[0].latestRating).toBe(910);
    expect(recordStats([...legacy, run(3, 'Mak', 930, 961)]).peakRating).toBe(
      961
    );
  });

  test('unrated runs leave the peak and chart empty', () => {
    const stats = recordStats([run(1, 'Mak', null, null)]);
    expect(stats.peakRating).toBeNull();
    expect(stats.rating).toEqual([]);
  });
});
