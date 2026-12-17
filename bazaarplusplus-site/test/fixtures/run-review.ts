/** A `GET /api/runs/<run_id>/review` body for the unit and browser tests. */

export const REVIEW_RUN_ID = '00000000-0000-4000-8000-000000000002';
export const REVIEW_CRAB_ID = '11111111-1111-4111-8111-111111111111';
export const REVIEW_UNKNOWN_ID = '99999999-9999-4999-8999-999999999999';

/**
 * Six choices over three days: a start, encounters, two monster picks and a
 * PvP. Each offer is `[templateId, band, winRate, rank]`: the start and the
 * last monster took the 1st pick, the day-2 encounter took an `alt` 2nd pick,
 * and the last monster's 1st and 2nd picks are both on the top line.
 */
export function sampleRunReview(overrides: Record<string, unknown> = {}) {
  return {
    runId: REVIEW_RUN_ID,
    hero: 'Jules',
    storedAtMs: Date.UTC(2026, 10, 20, 13, 0),
    v: 1,
    rev: '1',
    s: 83,
    title: 'god_hand_master',
    badges: ['comeback_king', 'giant_slayer'],
    n: 5,
    t1: 2,
    t2: 5,
    hl: [4, 0],
    c: [
      {
        d: 1,
        h: 0,
        k: 's',
        ok: 1,
        p: 0,
        r: 0,
        o: [
          ['start-a', 'top', null, 1],
          ['start-b', 'alt', null, 2],
          ['start-c', 'bold', null, null]
        ],
        tag: 'masterstroke'
      },
      {
        d: 1,
        h: 2,
        k: 'm',
        ok: 1,
        p: 1,
        r: 0,
        o: [
          [REVIEW_CRAB_ID, 'top', 90, 1],
          [REVIEW_UNKNOWN_ID, 'bold', 50, 2]
        ],
        tag: 'giant_slay',
        rk: 1,
        pw: 1
      },
      {
        d: 1,
        h: 5,
        k: 'p',
        ok: 0,
        p: 0,
        r: null,
        o: [['pvp', null, null, 1]]
      },
      {
        d: 2,
        h: 1,
        k: 'e',
        ok: 1,
        p: 2,
        r: 0,
        o: [
          ['shop-a', 'top', null, 1],
          ['shop-b', 'bold', null, null],
          ['shop-c', 'alt', null, 2]
        ]
      },
      {
        d: 3,
        h: 1,
        k: 'e',
        ok: 1,
        p: 1,
        r: 0,
        o: [
          ['event-a', 'top', null, 1],
          ['event-b', 'bold', null, 2]
        ],
        tag: 'brilliant'
      },
      {
        d: 3,
        h: 2,
        k: 'm',
        ok: 1,
        p: 0,
        r: 0,
        o: [
          [REVIEW_CRAB_ID, 'top', 100, 1],
          [REVIEW_UNKNOWN_ID, 'top', 70, 2]
        ],
        pw: 0
      }
    ],
    ...overrides
  };
}

export const SHARE_ID = 'k9mP2xQ8';

/** A `GET /api/reviews/shared/<share_id>` body. */
export function sampleSharedReview(overrides: Record<string, unknown> = {}) {
  const { runId: _runId, ...review } = sampleRunReview();
  return {
    ...review,
    shareId: SHARE_ID,
    hero: 'Jules',
    wins: 10,
    losses: 2,
    prestige: 20,
    days: 12,
    expiresAtMs: Date.UTC(2026, 11, 20),
    ...overrides
  };
}
