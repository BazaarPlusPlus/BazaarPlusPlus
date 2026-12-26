import { Buffer } from 'node:buffer';
import { beforeAll, expect, test } from 'vitest';
import encoded from '../../bazaarplusplus-mod/tests/BundleV6Codec.Tests/fixtures/run-payload-v6.fixture.b64?raw';
import projection from '../../bazaarplusplus-analyzer/tests/fixtures/run-payload-v6.projection.json';
import { decodeRun, skipRunField } from '../src/bundle';
import { MessagePack } from '../src/msgpack';
import { parseCommand, queryWindow, type Names } from '../src/commands';
import { accepted, finalCards, summarize } from '../src/stats';
import {
  statsHtml,
  statsText,
  heroHtml,
  heroesOverviewHtml,
  heroesOverviewText
} from '../src/report';
import type { Run, HeroSnapshot } from '../src/model';
const names: Names = {
  heroes: { Vanessa: '瓦内莎', TheDragons: '双龙' },
  names: {}
};
let sample: Run;
beforeAll(async () => {
  sample = await decodeRun(
    Buffer.from(encoded.trim(), 'base64'),
    'payload-run',
    'golden-account'
  );
});
test('decodes the mod golden into the analyzer-owned projection', () => {
  const e = projection.runs[0];
  const b = projection.battles[0];
  expect(sample).toMatchObject({
    id: e.run_id,
    account: e.player_account_id,
    hero: e.hero,
    rank: e.final_rank,
    status: e.status,
    ended: Date.parse(e.ended_at_utc),
    day: e.run_day,
    wins: e.victories,
    prestige: e.prestige,
    rating: e.final_rating,
    delta: e.final_rating_delta
  });
  expect(sample.battles[0]).toMatchObject({
    id: b.battle_id,
    winner: b.winner_side,
    opponent: b.opponent_hero,
    pvp: true,
    final: true
  });
  // The shared fixture intentionally uses card_type=1, not a board Item (0).
  expect(finalCards(sample)).toHaveLength(0);
});
test('rejects gzip truncation, wrong identity and non-gzip input', async () => {
  const data = Buffer.from(encoded.trim(), 'base64');
  await expect(decodeRun(data, 'other', 'golden-account')).rejects.toThrow(
    'identity'
  );
  await expect(
    decodeRun(data.subarray(0, 40), 'payload-run', 'golden-account')
  ).rejects.toThrow();
  await expect(decodeRun(new Uint8Array([1, 2]), '', '')).rejects.toThrow(
    'gzip'
  );
});
test('skips event bodies and enforces the 64 MiB limit without buffering the payload', async () => {
  let emitted = 0;
  const stream = new ReadableStream<Uint8Array>({
    pull(controller) {
      if (emitted === 0) {
        controller.enqueue(
          new Uint8Array([0x95, 6, 0xc0, 0xc0, 0xc0, 0xc6, 4, 0, 0, 0])
        );
        emitted++;
      } else if (emitted <= 64) {
        controller.enqueue(new Uint8Array(1024 * 1024));
        emitted++;
      } else controller.close();
    }
  });
  await expect(new MessagePack(stream, skipRunField).decode()).rejects.toThrow(
    '64 MiB'
  );
});
test('a bare @ asks for the own stats; the rest of 战绩 is the name', () => {
  expect(parseCommand('<@!123>', names)).toEqual({ kind: '战绩', days: 3 });
  expect(parseCommand('<@!123> /战绩 张 三', names)).toEqual({
    kind: '战绩',
    days: 3,
    name: '张 三'
  });
  expect(parseCommand('战绩 "今天"', names).name).toBe('今天');
  expect(parseCommand('英雄 双龙', names).hero).toBe('TheDragons');
  expect(parseCommand('英雄 the dragons', names).hero).toBe('TheDragons');
  expect(parseCommand('英雄 HERO8', names).hero).toBe('TheDragons');
  expect(parseCommand('英雄', names)).toEqual({ kind: '英雄' });
  expect(parseCommand('绑定 瓦内莎', names).name).toBe('瓦内莎');
  expect(() => parseCommand('最近', names)).toThrow('@我');
});
test('Beijing calendar days cross the UTC date boundary', () => {
  const now = Date.parse('2026-11-16T00:01:00+08:00');
  expect(queryWindow(now)).toEqual({
    from: Date.parse('2026-11-14T00:00:00+08:00'),
    before: now
  });
});
test('unknown outcomes do not become zero; only decided PvP battles enter win rate', () => {
  const run = {
    ...sample,
    wins: 10,
    losses: 2,
    prestige: 20,
    battles: [
      ...sample.battles,
      { ...sample.battles[0], pvp: false, winner: 'opponent' as const },
      { ...sample.battles[0], winner: null }
    ]
  };
  const unknown = {
    ...sample,
    wins: null,
    losses: null,
    initialRating: null,
    rating: null,
    battles: []
  };
  expect(summarize([run, unknown])).toMatchObject({
    runs: 2,
    tenWins: 1,
    perfect: 1,
    wins: 1,
    losses: 0,
    meanWins: 10
  });
  expect(accepted({ ...sample, rank: null })).toBe(false);
  expect(accepted({ ...sample, status: 'abandoned' })).toBe(false);
  expect(
    finalCards({ ...sample, battles: [...sample.battles, ...sample.battles] })
  ).toBeNull();
});
test('perfect counts and badge colours use final prestige', () => {
  const runs = [
    { ...sample, wins: 10, losses: 2, prestige: 21 },
    { ...sample, wins: 10, losses: 0, prestige: 19 },
    { ...sample, wins: 10, losses: 0, prestige: null },
    { ...sample, wins: 9, losses: 0, prestige: 20 }
  ];
  expect(summarize(runs)).toMatchObject({ tenWins: 3, perfect: 1 });
  const html = statsHtml({
    name: 'Player',
    runs,
    names,
    from: 1,
    before: 2,
    art: {},
    skipped: 0
  });
  expect(html.match(/class="perfect"/g)).toHaveLength(1);
  expect(html.match(/<b>10胜/g)).toHaveLength(3);
});
test('rendering escapes user text and labels partial reports', () => {
  const html = statsHtml({
    name: '<img src=x onerror=alert(1)>',
    runs: [{ ...sample, rating: null, initialRating: null }],
    names,
    from: sample.ended! - 1,
    before: sample.ended! + 1,
    art: {},
    skipped: 2
  });
  expect(html).toContain('&lt;img');
  expect(html).not.toContain('<img src=x');
  expect(html).toContain('<b>传奇</b><small>段位</small>');
  expect(html).toContain('BazaarPlusPlus');
  expect(html).toContain('不完整统计');
});

test('aliases, direct heroes, and named calendar windows', () => {
  for (const [kind, verbs] of Object.entries({
    帮助: ['help', '?', '？'],
    状态: ['STATUS'],
    下载: ['dl', 'download'],
    英雄: ['hero', 'heroes'],
    解绑: ['unbind'],
    战绩: ['stats', 'me']
  })) {
    for (const v of verbs) expect(parseCommand(v, names).kind).toBe(kind);
  }
  expect(parseCommand('bind 张 三', names)).toEqual({
    kind: '绑定',
    name: '张 三'
  });
  for (const v of ['瓦内莎', 'vanessa', '英雄 Vanessa'])
    expect(parseCommand(v, names)).toEqual({ kind: '英雄', hero: 'Vanessa' });
  for (const v of ['战绩 张 三 7天', 'stats 7天 张 三'])
    expect(parseCommand(v, names)).toEqual({
      kind: '战绩',
      name: '张 三',
      days: 7
    });
  for (const v of ['今日', '今天', '1天'])
    expect(parseCommand(v, names).days).toBe(1);
  for (const v of ['本周', '周报', '7天', '战绩 7天'])
    expect(parseCommand(v, names)).toEqual({ kind: '战绩', days: 7 });
  expect(parseCommand('3天', names).days).toBe(3);
  const now = Date.parse('2026-12-02T16:01:00Z');
  expect(queryWindow(now, 1).from).toBe(Date.parse('2026-12-02T16:00:00Z'));
  expect(queryWindow(now, 7).from).toBe(Date.parse('2026-11-26T16:00:00Z'));
});

test('player reports include Beijing end time, day, and Legendary score changes', () => {
  const ended = Date.parse('2026-08-03T17:02:00Z');
  const input = {
    name: '玩家',
    runs: [
      {
        ...sample,
        ended,
        day: 10,
        delta: 12,
        wins: 10,
        losses: 0,
        prestige: 20
      }
    ],
    names,
    ...queryWindow(ended + 1, 7),
    art: {},
    skipped: 0
  };
  for (const output of [statsText(input), statsHtml(input)]) {
    for (const value of ['近7天', '08-04 01:02', 'D10', '+12', '完美'])
      expect(output).toContain(value);
  }
  expect(
    statsText({ ...input, runs: [{ ...input.runs[0], rank: 'Gold' }] })
  ).not.toContain('+12');
});

test('hero reports distinguish scored and completed denominators and render build P75', () => {
  const snapshot: HeroSnapshot = {
    schema_version: 6,
    kind: 'heroes',
    window: { start: '2026-08-01', end: '2026-08-07', days: 7 },
    days: [
      {
        day: '2026-08-01',
        rows: [
          {
            hero: 'Vanessa',
            segment: 'legend',
            runs: { completed: 10, scored: 8, ten_win: 4 },
            outcomes: { perfect: 2, gold: 2, silver: 1, bronze: 2 },
            ten_win_days: { known_count: 0, sum_days: 0 },
            matchups: [
              { opponent_hero: 'Stelle', wins: 4, losses: 1, decided: 5 },
              { opponent_hero: 'Mak', wins: 1, losses: 4, decided: 5 },
              { opponent_hero: 'Jules', wins: 1, losses: 0, decided: 1 }
            ]
          }
        ]
      }
    ]
  };
  const html = heroHtml(
    'Vanessa',
    snapshot,
    {
      schema_version: 6,
      kind: 'ten_win_builds',
      schemas: { build: [], layout: [], stats: [] },
      cards: ['item'],
      enchantments: ['Fiery'],
      heroes: {
        Vanessa: { builds: [[[0], [[0, 0, 4, 0, 2]], [10, 4, 4000, 13, 0]]] }
      }
    },
    names,
    {}
  );
  for (const value of [
    '完美 25%',
    '80%',
    '20%',
    '5 场',
    'P75 · D13',
    'var(--bpp-tier-diamond)',
    'var(--bpp-enchant-fiery)',
    'var(--bpp-hero-stelle)'
  ])
    expect(html).toContain(value);
  expect(html).not.toContain('var(--bpp-hero-jules)');
  const meta = heroesOverviewHtml(snapshot, names);
  expect(meta.match(/class="rate"/g)).toHaveLength(8);
  expect(meta).toContain('25%');
  expect(heroesOverviewText(snapshot, names).split('\n')[1]).toContain(
    '瓦内莎 40%'
  );
});

test.each([1, 3, 7] as const)(
  'midnight keeps the selected %i-day label and resolves CSS aliases',
  (days) => {
    const input = {
      name: '玩家',
      runs: [sample],
      names,
      ...queryWindow(Date.parse('2026-08-04T00:00:00+08:00'), days),
      art: {},
      skipped: 0
    };
    const html = statsHtml(input);
    const label = days === 1 ? '今日' : '近' + days + '天';
    expect(html).toContain(label);
    expect(statsText(input)).toContain(label);
    expect(html).toContain('--bpp-hero-unknown:var(--bpp-text-3)');
    expect(html).not.toMatch(/--bpp-[a-z0-9-]+:\{[a-z0-9-]+\}/);
  }
);
test('unknown hero suggestions use Chinese names without CDN translations', () => {
  expect(parseCommand('瓦内莎', { heroes: {}, names: {} }).hero).toBe(
    'Vanessa'
  );
  expect(() => parseCommand('英雄 ?', { heroes: {}, names: {} })).toThrow(
    '凡妮莎'
  );
});
