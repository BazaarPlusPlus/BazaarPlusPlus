import fs from 'node:fs';
import path from 'node:path';
import { expect, test, vi } from 'vite-plus/test';

import { QQError } from './client.ts';
import {
  buildReport,
  sendReportToGroups,
  selectGroups,
  renderHeroes,
  renderOverview,
  renderPlayers,
  useNames,
  type HeroSnapshot,
  type Highlights
} from './hero-report.ts';

const analyzer = path.resolve(
  import.meta.dirname,
  '../../bazaarplusplus-analyzer'
);
const read = <T>(file: string) =>
  JSON.parse(fs.readFileSync(path.join(analyzer, file), 'utf8')) as T;
const snapshot = read<HeroSnapshot>('contracts/v6/fixtures/heroes.latest.json');
const highlights = read<Highlights>(
  'tests/fixtures/pipeline-golden.highlights.json'
);

test('the three images read the analyzer goldens and fill every value', () => {
  const report = buildReport(snapshot);
  expect(report.day).toBe(snapshot.window.end);
  expect(highlights.day).toBe(report.day);
  expect(report.runs).toBe(
    snapshot.days[0].rows.reduce((sum, row) => sum + row.runs.completed, 0)
  );
  expect(report.runsDelta).toBeNull();
  useNames({
    heroes: { Vanessa: '瓦内莎' },
    names: { 'Item One': '测试物品' }
  });
  const overview = renderOverview(report, highlights, 3);
  const heroes = renderHeroes(report, highlights, 3);
  const players = renderPlayers(highlights);
  for (const html of [overview, heroes, players])
    expect(html).not.toMatch(/\{\{\w+\}\}/);
  expect(heroes).toContain('瓦内莎');
  expect(heroes).toContain('传奇 10胜率');
  expect(heroes).toContain('测试物品');
  expect(heroes).toContain('Fixture Item');
  expect(heroes).toContain('100.0%');
  expect(players).toContain('最长连续十胜');
  expect(players).not.toContain('完美十胜');
  expect(players).toContain('结算时最高日收入');
  expect(players).toContain('结算时最多金币');
});

test('compares all segments to pooled counts and displays only significant changes', () => {
  const row = (
    hero: string,
    completed: number,
    ten_win: number,
    segment = 'non_legend'
  ) => ({
    hero,
    segment,
    runs: { completed, ten_win },
    outcomes: { perfect: 0 }
  });
  const report = buildReport({
    window: { start: '2026-08-08', end: '2026-08-10', days: 3 },
    days: [
      {
        day: '2026-08-10',
        rows: [
          row('Vanessa', 400, 280, 'legend'),
          row('Vanessa', 600, 320),
          row('Mak', 1000, 510),
          row('Dooley', 1000, 390)
        ]
      },
      {
        day: '2026-08-09',
        rows: [
          row('Vanessa', 100, 80),
          row('Mak', 500, 250),
          row('Dooley', 400, 200)
        ]
      },
      {
        day: '2026-08-08',
        rows: [
          row('Vanessa', 900, 420, 'legend'),
          row('Mak', 1500, 750),
          row('Dooley', 600, 300)
        ]
      }
    ]
  });
  expect(report.baselineDays).toBe(2);
  expect(report.runsDelta).toBeCloseTo(0.5);
  expect(report.daily).toEqual([
    { day: '2026-08-08', runs: 3000, tenWinRate: 0.49 },
    { day: '2026-08-09', runs: 1000, tenWinRate: 0.53 },
    { day: '2026-08-10', runs: 3000, tenWinRate: 0.5 }
  ]);
  const [vanessa, mak, dooley] = report.heroes;
  expect(vanessa).toMatchObject({
    hero: 'Vanessa',
    tenWinRate: 0.6,
    legendTenWinRate: 0.7
  });
  expect(vanessa.tenWinDelta).toBeCloseTo(0.1);
  expect(mak).toMatchObject({
    hero: 'Mak',
    tenWinDelta: 0,
    legendTenWinRate: null
  });
  expect(dooley.tenWinDelta).toBeCloseTo(-0.11);

  const overview = renderOverview(report, null, 2);
  expect(overview).toContain('较前 2 日均值');
  expect(overview).toContain('进步最快');
  expect(overview).toContain(
    'height: 33.33333333333333%"><span class="bar-count">1,000'
  );
  expect(overview).toContain('<span>8/9</span>\n  <span>53.0%</span>');
  const heroes = renderHeroes(report, null, 2);
  expect(heroes).toContain('较前 2 日');
  expect(heroes).toContain('<span class="delta">持平</span>');
  expect(heroes).toContain('−11.0 个百分点');

  const noRisingHero = renderOverview(
    { ...report, heroes: [mak, dooley] },
    null,
    2
  );
  expect(noRisingHero).toContain('暂无英雄 10胜率显著上升');
  expect(noRisingHero).not.toContain('进步最快');
});

test('an empty day shows no average and no peak hour', () => {
  const report = buildReport(snapshot);
  const empty = { ...highlights, players: 0, hourly_runs: Array(24).fill(0) };
  const overview = renderOverview(report, empty, 3);
  expect(overview).toContain('人均 — 局');
  expect(overview).not.toContain('NaN');
  expect(overview).not.toContain('高峰');
});

test('every CSS variable the images use is defined', () => {
  const report = buildReport(snapshot);
  for (const html of [
    renderOverview(report, highlights, 3),
    renderHeroes(report, highlights, 3),
    renderPlayers(highlights)
  ]) {
    const defined = new Set(
      [...html.matchAll(/(--[\w-]+)\s*:/g)].map((m) => m[1])
    );
    const used = new Set(
      [...html.matchAll(/var\(\s*(--[\w-]+)/g)].map((m) => m[1])
    );
    expect([...used].filter((name) => !defined.has(name))).toEqual([]);
  }
});

const groups = [
  { name: 'North', openid: 'a' },
  { name: 'South', openid: 'b' }
];
const images = ['overview', 'heroes', 'players'].map((name) => ({
  name,
  png: Buffer.from(name)
}));

test('selects only groups in the send target in configured order', () => {
  expect(selectGroups(groups)).toEqual(groups);
  expect(selectGroups(groups, 'South')).toEqual([groups[1]]);
  expect(selectGroups(groups, ' South, North, South')).toEqual(groups);
  expect(() => selectGroups(groups, 'North, West')).toThrow('West');
});

test('uploads all pages before posting any of them in report order', async () => {
  const events: string[] = [];
  const failed = await sendReportToGroups(
    {
      async uploadImage(group, png, name) {
        events.push(`upload ${group} ${name}`);
        return { file_info: 'file-' + png.toString() };
      },
      async sendMedia(group, file) {
        events.push(`send ${group} ${file}`);
      }
    },
    [groups[0]],
    images
  );
  expect(failed).toBe(0);
  expect(events).toEqual([
    'upload a overview',
    'upload a heroes',
    'upload a players',
    'send a file-overview',
    'send a file-heroes',
    'send a file-players'
  ]);
});

test('third upload failure skips the entire group and reports it without stopping later groups', async () => {
  const error = vi.spyOn(console, 'error').mockImplementation(() => {});
  const sendMedia = vi.fn(async () => {});
  try {
    const failed = await sendReportToGroups(
      {
        async uploadImage(group, _png, name) {
          if (group === 'a' && name === 'players')
            throw new QQError('/files', 400, '{"code":40093002}');
          return { file_info: group + '-' + name };
        },
        sendMedia
      },
      groups,
      images
    );
    expect(failed).toBe(1);
    expect(sendMedia.mock.calls).toEqual([
      ['b', 'b-overview'],
      ['b', 'b-heroes'],
      ['b', 'b-players']
    ]);
    expect(error).toHaveBeenCalledWith('North: /files 400 {"code":40093002}');
    expect(error).toHaveBeenCalledWith(expect.stringContaining('quota'));
  } finally {
    error.mockRestore();
  }
});
