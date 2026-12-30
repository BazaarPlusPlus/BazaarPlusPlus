// @vitest-environment node

import { readFileSync } from 'node:fs';
import { Validator } from '@cfworker/json-schema';
import { afterEach, describe, expect, test, vi } from 'vite-plus/test';

import { loadHeroMetricsDataset } from '../src/features/heroes/hero-metrics-dataset';
import { HEROES } from '@bazaarplusplus/ui/game';

const DATES = [
  '2026-06-01',
  '2026-06-02',
  '2026-06-03',
  '2026-06-04',
  '2026-06-05',
  '2026-06-06',
  '2026-06-07'
];

function makeRow(overrides: Record<string, unknown> = {}) {
  return {
    hero: 'Vanessa',
    segment: 'legend',
    runs: { completed: 8, scored: 8, ten_win: 2 },
    outcomes: { perfect: 1, gold: 1, silver: 2, bronze: 2 },
    ten_win_days: { known_count: 2, sum_days: 22 },
    matchups: [{ opponent_hero: 'Mak', decided: 10, wins: 6, losses: 4 }],
    ...overrides
  };
}

function makeDay(day: string, overrides = [makeRow()]) {
  const overrideByKey = new Map(
    overrides.map((row) => [`${row.hero}\0${row.segment}`, row])
  );
  const rows = HEROES.flatMap((hero) =>
    (['legend', 'non_legend'] as const).map(
      (segment) =>
        overrideByKey.get(`${hero}\0${segment}`) ?? makeRow({ hero, segment })
    )
  );
  rows.push(
    ...overrides.filter(
      (row) =>
        !(HEROES as readonly string[]).includes(row.hero) ||
        (row.segment !== 'legend' && row.segment !== 'non_legend')
    )
  );
  return { day, rows };
}

function makeSnapshot(
  days: unknown[] = [...DATES].reverse().map((day) => makeDay(day)),
  windowDates: string[] = DATES
) {
  return {
    schema_version: 1,
    kind: 'hero_metrics',
    generated_at: '2026-06-08T09:00:00Z',
    window: {
      start: windowDates[0],
      end: windowDates.at(-1),
      days: windowDates.length
    },
    days
  };
}

function stubSnapshot(
  handler: (url: string, signal: AbortSignal) => Promise<unknown> = async () =>
    makeSnapshot()
) {
  const fetchStub = vi.fn(async (url: string, init?: RequestInit) => {
    const payload = await handler(url, init!.signal!);
    return new Response(JSON.stringify(payload), {
      status: 200,
      headers: { 'content-type': 'application/json' }
    });
  });
  vi.stubGlobal('fetch', fetchStub);
  return fetchStub;
}

function loadFrom(handler: () => Promise<unknown>) {
  stubSnapshot(handler);
  return loadHeroMetricsDataset(new AbortController().signal);
}

describe('loadHeroMetricsDataset', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  test.each([1, 2, 3, 4, 5, 6, 7])(
    'decodes a %i-day fixture validated against the analyzer-owned schema',
    async (dayCount) => {
      const schema = JSON.parse(
        readFileSync(
          new URL(
            '../../bazaarplusplus-analyzer/contracts/v6/heroes.schema.json',
            import.meta.url
          ),
          'utf8'
        )
      );
      const validator = new Validator(schema, '2020-12', false);
      const windowDates = DATES.slice(-dayCount);
      const snapshot = makeSnapshot(
        [...windowDates].reverse().map((day) => makeDay(day)),
        windowDates
      );

      expect(validator.validate(snapshot)).toEqual({ valid: true, errors: [] });
      const mismatched = {
        ...snapshot,
        window: { ...snapshot.window, days: dayCount === 1 ? 2 : dayCount - 1 }
      };
      expect(validator.validate(mismatched).valid).toBe(false);
      const dataset = await loadFrom(async () => snapshot);
      expect(dataset.generatedAt).toBe('2026-06-08T09:00:00Z');
      expect(dataset.window).toEqual({
        start: windowDates[0],
        end: windowDates.at(-1),
        days: dayCount
      });
      expect(dataset.coverage).toEqual({
        requestedDates: windowDates,
        usableDates: windowDates,
        failedDates: []
      });
      expect(dataset.days.map((day) => day.day)).toEqual(windowDates);
    }
  );

  test('accepts additive fields and non-canonical heroes', async () => {
    const snapshot = makeSnapshot([
      makeDay('2026-06-07', [
        makeRow({
          hero: 'Common',
          segment: 'non_legend',
          matchups: [
            {
              opponent_hero: 'FutureHero',
              decided: 3,
              wins: 2,
              losses: 1,
              additive_matchup_field: true
            }
          ],
          additive_row_field: true
        })
      ]),
      ...DATES.slice(0, -1)
        .reverse()
        .map((day) => makeDay(day))
    ]);
    Object.assign(snapshot, { additive_snapshot_field: true });
    stubSnapshot(async () => snapshot);

    const dataset = await loadHeroMetricsDataset(new AbortController().signal);
    const row = dataset.days
      .at(-1)
      ?.rows.find((candidate) => candidate.hero === 'Common');

    expect(row).toMatchObject({
      hero: 'Common',
      segment: 'non_legend',
      matchups: [
        { opponent_hero: 'FutureHero', decided: 3, wins: 2, losses: 1 }
      ]
    });
    expect(row).not.toHaveProperty('additive_row_field');
  });

  test('keeps a historical day with a partial roster and a newly added hero', async () => {
    const partialRows = [
      makeRow({ hero: 'Vanessa', segment: 'legend' }),
      makeRow({ hero: 'Hero9', segment: 'non_legend' })
    ];
    stubSnapshot(async () =>
      makeSnapshot([
        { day: '2026-06-07', rows: partialRows },
        ...DATES.slice(0, -1)
          .reverse()
          .map((day) => makeDay(day))
      ])
    );

    const dataset = await loadHeroMetricsDataset(new AbortController().signal);

    expect(dataset.days.at(-1)).toMatchObject({
      day: '2026-06-07',
      rows: partialRows
    });
    expect(dataset.coverage.failedDates).toEqual([]);
  });

  test.each([
    ['schema version', { schema_version: '1' }],
    ['kind', { kind: 'hero_web_daily' }],
    ['generated timestamp', { generated_at: 'not-a-timestamp' }],
    ['window start', { window: { start: 'bad', end: '2026-06-07', days: 7 } }],
    [
      'window day count',
      { window: { start: '2026-06-01', end: '2026-06-07', days: 6 } }
    ],
    [
      'zero-day window',
      { window: { start: '2026-06-07', end: '2026-06-07', days: 0 } }
    ],
    [
      'eight-day window',
      { window: { start: '2026-05-31', end: '2026-06-07', days: 8 } }
    ],
    ['days array', { days: null }]
  ])('fails the page for an invalid snapshot %s', async (_label, override) => {
    stubSnapshot(async () => ({ ...makeSnapshot(), ...override }));

    await expect(
      loadHeroMetricsDataset(new AbortController().signal)
    ).rejects.toThrow('Unexpected hero metrics snapshot format');
  });

  test('requires the days array length to equal window.days', async () => {
    const fiveDates = DATES.slice(-5);
    stubSnapshot(async () =>
      makeSnapshot(
        [...fiveDates]
          .reverse()
          .slice(1)
          .map((day) => makeDay(day)),
        fiveDates
      )
    );

    await expect(
      loadHeroMetricsDataset(new AbortController().signal)
    ).rejects.toThrow('Unexpected hero metrics snapshot format');
  });

  test('requires snapshot entries in newest-first order', async () => {
    const fiveDates = DATES.slice(-5);
    stubSnapshot(async () =>
      makeSnapshot(
        fiveDates.map((day) => makeDay(day)),
        fiveDates
      )
    );

    await expect(
      loadHeroMetricsDataset(new AbortController().signal)
    ).rejects.toThrow('Unexpected hero metrics snapshot format');
  });

  test('surfaces an invalid date in Dataset Coverage without zero-filling it', async () => {
    stubSnapshot(async () =>
      makeSnapshot([
        makeDay('2026-06-07', [
          makeRow({ runs: { completed: -1, scored: 0, ten_win: 0 } })
        ]),
        ...DATES.slice(0, -1)
          .reverse()
          .map((day) => makeDay(day))
      ])
    );

    const dataset = await loadHeroMetricsDataset(new AbortController().signal);

    expect(dataset.days.map((day) => day.day)).toEqual(DATES.slice(0, -1));
    expect(dataset.coverage).toEqual({
      requestedDates: DATES,
      usableDates: DATES.slice(0, -1),
      failedDates: ['2026-06-07']
    });
  });

  test.each([
    ['stored segment', { segment: 'all' }],
    [
      'required counter',
      { runs: { completed: 8, scored: 8, ten_win: Number.NaN } }
    ],
    ['ten-win invariant', { runs: { completed: 8, scored: 8, ten_win: 3 } }],
    [
      'outcome invariant',
      { outcomes: { perfect: 1, gold: 1, silver: 4, bronze: 3 } }
    ],
    [
      'matchup invariant',
      { matchups: [{ opponent_hero: 'Mak', decided: 10, wins: 6, losses: 3 }] }
    ]
  ])(
    'marks a date failed for an invalid row %s',
    async (_label, rowOverride) => {
      stubSnapshot(async () =>
        makeSnapshot([
          makeDay('2026-06-07', [makeRow(rowOverride)]),
          ...DATES.slice(0, -1)
            .reverse()
            .map((day) => makeDay(day))
        ])
      );

      const dataset = await loadHeroMetricsDataset(
        new AbortController().signal
      );

      expect(dataset.coverage.failedDates).toEqual(['2026-06-07']);
      expect(dataset.days).toHaveLength(6);
    }
  );

  test('keeps a date when its canonical hero-by-segment matrix is incomplete', async () => {
    const incompleteDay = makeDay('2026-06-07');
    incompleteDay.rows = incompleteDay.rows.filter(
      (row) => !(row.hero === 'Vanessa' && row.segment === 'non_legend')
    );
    stubSnapshot(async () =>
      makeSnapshot([
        incompleteDay,
        ...DATES.slice(0, -1)
          .reverse()
          .map((day) => makeDay(day))
      ])
    );

    const dataset = await loadHeroMetricsDataset(new AbortController().signal);

    expect(dataset.coverage.failedDates).toEqual([]);
    expect(dataset.days.map((day) => day.day)).toContain('2026-06-07');
  });

  test('rejects an empty days array instead of inventing missing coverage', async () => {
    await expect(loadFrom(async () => makeSnapshot([]))).rejects.toThrow(
      'Unexpected hero metrics snapshot format'
    );
  });

  test('marks an empty rows day as failed coverage', async () => {
    stubSnapshot(async () =>
      makeSnapshot([
        { day: '2026-06-07', rows: [] },
        ...DATES.slice(0, -1)
          .reverse()
          .map((day) => makeDay(day))
      ])
    );

    const dataset = await loadHeroMetricsDataset(new AbortController().signal);

    expect(dataset.coverage.failedDates).toEqual(['2026-06-07']);
  });

  test('passes caller abort to the one snapshot request', async () => {
    const controller = new AbortController();
    stubSnapshot(async (_url, signal) => {
      expect(signal.aborted).toBe(false);
      controller.abort(new DOMException('caller aborted', 'AbortError'));
      expect(signal.aborted).toBe(true);
      throw signal.reason;
    });

    await expect(loadHeroMetricsDataset(controller.signal)).rejects.toThrow(
      /caller aborted/i
    );
  });
});
