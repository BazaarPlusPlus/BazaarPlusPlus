// @vitest-environment jsdom

import { readFileSync } from 'node:fs';
import { resolve as resolvePath } from 'node:path';
import { act, StrictMode } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  it,
  vi
} from 'vite-plus/test';
import {
  emptyHistoryRunList,
  emptyLegacyDataPresence,
  idleStreamStatus
} from '../api/previewDefaults';
import { commandClient } from '../api/commandClient';
import { ToastProvider } from '../components/ui/Toast';
import { LocaleProvider } from '../i18n/LocaleProvider';
import { formatMessage, LOCALE_STORAGE_KEY } from '../i18n/messages';
import type { LegacyDataPresence } from '../types/backend';
import { UNFILTERED } from '../features/history/pagination';
import { RouteOutlet } from '../layouts/GlobalShell';
import History from './History';

vi.mock('../api/commandClient', () => ({
  commandClient: {
    listHistoryRuns: vi.fn(),
    getCardCatalog: vi.fn(),
    endGameProcess: vi.fn(),
    prepareHistoryThumbnails: vi.fn(),
    getStreamStatus: vi.fn(),
    getLegacyDataPresence: vi.fn()
  }
}));
const { listHistoryRuns, endGameProcess, prepareHistoryThumbnails } =
  commandClient;
vi.mock('../features/history/HistoryOverview', () => ({
  HistoryOverview: () => null
}));

const runs = Array.from({ length: 235 }, (_, index) => ({
  run_id: `run-${index + 1}`,
  hero: `Hero ${index + 1}`,
  game_mode: 'Ranked',
  started_at_utc: '2026-09-12T10:00:00Z',
  ended_at_utc: '2026-09-12T11:00:00Z',
  result: 'win',
  victories: 10,
  losses: 0,
  prestige: 20,
  final_day: 10,
  final_player_rank: null,
  final_player_rating: null,
  final_player_rating_delta: null,
  final_player_peak_rating: null,
  is_new_peak: false,
  screenshot_id: null,
  final_board: null,
  thumbnail_url: null
}));
const loadedPage = (offset = 0, total = 235) => ({
  ...emptyHistoryRunList,
  summary: { ...emptyHistoryRunList.summary, runs: total },
  runs: runs.slice(0, total).slice(offset, offset + 10),
  heroes: ['Mak', 'Vanessa'],
  hero_ratings: [{ hero: 'Vanessa', rating: 938 }],
  key_cards: [
    {
      template_id: 'card-marlon',
      name: 'Marlon',
      name_zh: '马龙鱼',
      run_count: 12
    },
    {
      template_id: 'card-pufferfish',
      name: 'Pufferfish',
      name_zh: null,
      run_count: 8
    }
  ]
});
let container: HTMLDivElement;
let root: Root;

function CurrentRoute() {
  const location = useLocation();
  return (
    <output data-testid="route">{location.pathname + location.search}</output>
  );
}

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  localStorage.setItem(LOCALE_STORAGE_KEY, 'zh');
  vi.mocked(commandClient.getCardCatalog).mockReset();
  vi.mocked(listHistoryRuns)
    .mockReset()
    .mockImplementation(async (_limit, offset) => loadedPage(offset ?? 0));
  vi.mocked(endGameProcess).mockReset().mockResolvedValue(true);
  vi.mocked(prepareHistoryThumbnails).mockReset().mockResolvedValue(null);
  vi.mocked(commandClient.getStreamStatus)
    .mockReset()
    .mockResolvedValue(idleStreamStatus);
  vi.mocked(commandClient.getLegacyDataPresence)
    .mockReset()
    .mockResolvedValue(emptyLegacyDataPresence);
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
});

afterEach(async () => {
  await act(async () => root.unmount());
  container.remove();
  vi.unstubAllGlobals();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

async function render(path: string) {
  await act(async () =>
    root.render(
      <StrictMode>
        <LocaleProvider>
          <ToastProvider>
            <MemoryRouter initialEntries={[path]}>
              <Routes>
                <Route element={<RouteOutlet />}>
                  <Route path="/history" element={<History />} />
                  <Route path="/history/:runId" element={<div />} />
                </Route>
              </Routes>
              <CurrentRoute />
            </MemoryRouter>
          </ToastProvider>
        </LocaleProvider>
      </StrictMode>
    )
  );
}

async function click(label: string) {
  const button = [...container.querySelectorAll('button')].find(
    (candidate) => candidate.textContent === label
  );
  expect(button).toBeDefined();
  await act(async () => button!.click());
}

function route() {
  return container.querySelector('[data-testid="route"]')?.textContent;
}

function segment(group: string, value: string) {
  return container.querySelector<HTMLInputElement>(
    `[role="radiogroup"][aria-label="${group}"] input[type="radio"][value="${value}"]`
  )!;
}

function cardTrigger() {
  return container.querySelector<HTMLButtonElement>(
    'button[aria-haspopup="listbox"]'
  )!;
}

function cardOptions() {
  return [
    ...container.querySelectorAll<HTMLElement>(
      '[role="listbox"] [role="option"]'
    )
  ];
}

async function openCards() {
  await act(async () => cardTrigger().click());
  return container.querySelector<HTMLInputElement>('[role="combobox"]')!;
}

async function chooseCard(label: string) {
  await openCards();
  const option = cardOptions().find(
    (item) => item.firstElementChild?.textContent === label
  );
  await act(async () => option!.click());
}

async function searchCards(input: HTMLInputElement, value: string) {
  await act(async () => {
    Object.getOwnPropertyDescriptor(
      HTMLInputElement.prototype,
      'value'
    )!.set!.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

async function press(target: HTMLElement, key: string, isComposing = false) {
  await act(async () => {
    target.dispatchEvent(
      new KeyboardEvent('keydown', { key, bubbles: true, isComposing })
    );
  });
}

function heroButton(hero: string) {
  return container
    .querySelector(`.bpp-history-heroes [data-hero-badge="${hero}"]`)!
    .closest('button')!;
}

describe('history run summaries', () => {
  it('orders only local heroes by descending live rating, keeping ties and unrated heroes stable', async () => {
    vi.mocked(listHistoryRuns).mockResolvedValue({
      ...loadedPage(),
      heroes: ['Stelle', 'Vanessa', 'Mak', 'Dooley', 'Jules', 'Karnok'],
      hero_ratings: [
        { hero: 'Pygmalien', rating: 999 },
        { hero: 'Mak', rating: 938 },
        { hero: 'Karnok', rating: 0 },
        { hero: 'Vanessa', rating: 938 },
        { hero: 'Dooley', rating: 961 }
      ]
    });
    await render('/history');
    const strip = container.querySelector('.bpp-history-heroes')!;
    const [all, ...heroes] = strip.querySelectorAll('button');
    expect(all.textContent).toBe('全部英雄');
    expect(all.getAttribute('aria-pressed')).toBe('true');
    expect(
      heroes.map((button) =>
        button
          .querySelector('[data-hero-badge]')
          ?.getAttribute('data-hero-badge')
      )
    ).toEqual(['Dooley', 'Vanessa', 'Mak', 'Karnok', 'Stelle', 'Jules']);
  });

  it('keeps the hero filter in a single scrollable row with non-shrinking pills', async () => {
    await render('/history');
    const sheet = document.createElement('style');
    sheet.textContent = readFileSync(
      resolvePath(import.meta.dirname, '../styles/index.css'),
      'utf8'
    );
    container.append(sheet);
    const strip = container.querySelector('[role="group"][aria-label="英雄"]')!;
    expect(strip.classList.contains('bpp-history-heroes')).toBe(true);
    const layout = getComputedStyle(strip);
    expect(layout.flexWrap).toBe('nowrap');
    expect(layout.overflowX).toBe('auto');
    expect(layout.maxWidth).toBe('100%');
    for (const button of strip.querySelectorAll('button')) {
      expect(getComputedStyle(button).flexShrink).toBe('0');
    }
  });

  it('keeps a URL-only hero and toggles hero ratings independently of other filters', async () => {
    await render('/history?hero=Jules&result=win');
    expect(heroButton('Jules').getAttribute('aria-pressed')).toBe('true');
    expect(
      heroButton('Jules').querySelector('.bpp-hero-badge-value')
    ).toBeNull();
    expect(
      heroButton('Vanessa').querySelector('.bpp-hero-badge-value')?.textContent
    ).toBe('938');
    await act(async () => heroButton('Jules').click());
    expect(route()).toBe('/history?result=win');
    expect(
      container.querySelector('.bpp-history-heroes [data-hero-badge="Jules"]')
    ).toBeNull();
    await act(async () => heroButton('Vanessa').click());
    expect(heroButton('Vanessa').getAttribute('aria-pressed')).toBe('true');
    await click('全部英雄');
    expect(route()).toBe('/history?result=win');
  });

  it.each([
    [
      'zh',
      '10胜 3负',
      '钻石 · 段位分 704 (+21) · 赛季最高 704',
      '进行中',
      '尚无对战记录'
    ],
    [
      'en',
      '10W 3L',
      'Diamond · Rating 704 (+21) · Season peak 704',
      'Active',
      'No battles yet'
    ]
  ])(
    'presents completed and active runs in %s',
    async (locale, record, title, status, empty) => {
      localStorage.setItem(LOCALE_STORAGE_KEY, locale);
      vi.mocked(listHistoryRuns).mockResolvedValue({
        ...loadedPage(0, 2),
        runs: [
          {
            ...runs[0],
            losses: 3,
            prestige: 10,
            final_day: 13,
            final_player_rank: 'Diamond',
            final_player_rating: 704,
            final_player_peak_rating: 704,
            is_new_peak: true,
            final_player_rating_delta: 21
          },
          {
            ...runs[1],
            result: 'in_progress',
            victories: null,
            losses: null,
            ended_at_utc: null
          }
        ]
      });
      await render('/history');
      const [completed, active] = container.querySelectorAll(
        '.bpp-history-run-info'
      );
      expect(
        completed
          .querySelector('.bpp-history-run-title .bpp-outcome')
          ?.getAttribute('data-tier')
      ).toBe('gold');
      expect(
        completed.querySelector('.bpp-history-run-record')?.textContent
      ).toBe(record);
      expect(
        completed
          .querySelector('.bpp-history-run-rating')
          ?.getAttribute('title')
      ).toBe(title);
      expect(completed.querySelector('[data-trend="up"]')?.textContent).toBe(
        '+21'
      );
      expect(completed.querySelector('.bpp-history-peak')?.textContent).toBe(
        '★'
      );
      expect(active.querySelector('.bpp-history-peak')).toBeNull();
      expect(completed.textContent).not.toMatch(/Days|天数|D13/);
      expect(active.querySelector('.bpp-outcome')?.textContent).toBe(status);
      expect(
        active.querySelector('.bpp-history-run-metrics')?.textContent
      ).toBe(empty);
      expect(active.querySelector('.bpp-history-run-rating')).toBeNull();
      expect(active.textContent).not.toContain('—');
    }
  );

  it('uses the same localized rank in the badge and rating tooltip', async () => {
    vi.mocked(listHistoryRuns).mockResolvedValue({
      ...loadedPage(0, 1),
      runs: [
        {
          ...runs[0],
          final_player_rank: 'Legendary',
          final_player_rating: 596,
          final_player_rating_delta: -10
        }
      ]
    });
    await render('/history');
    expect(container.querySelector('.bpp-rank-name')?.textContent).toBe('传奇');
    expect(
      container.querySelector('.bpp-history-run-rating')?.getAttribute('title')
    ).toBe('传奇 · 段位分 596 (-10)');
    expect(
      container.querySelector('.bpp-outcome[data-tier="diamond"]')?.textContent
    ).toBe('钻石胜利');
  });

  it('keeps zero wins and shows only the available record and rank fields', async () => {
    localStorage.setItem(LOCALE_STORAGE_KEY, 'en');
    vi.mocked(listHistoryRuns).mockResolvedValue({
      ...loadedPage(0, 3),
      runs: [
        {
          ...runs[0],
          result: 'loss',
          victories: 0,
          losses: 5,
          final_player_rating: 596,
          final_player_rating_delta: -10
        },
        {
          ...runs[1],
          result: 'abandoned',
          victories: 7,
          losses: null,
          final_player_rank: 'Gold',
          final_player_rating_delta: 12
        },
        {
          ...runs[2],
          result: 'loss',
          victories: 4,
          losses: 5,
          game_mode: 'Unranked'
        }
      ]
    });
    await render('/history');
    const [loss, abandoned, unranked] = container.querySelectorAll(
      '.bpp-history-run-info'
    );
    expect(
      loss.querySelector('.bpp-outcome[data-tier="misfortune"]')?.textContent
    ).toBe('Misfortune journey');
    expect(loss.querySelector('.bpp-history-run-record')?.textContent).toBe(
      '0W 5L'
    );
    expect(
      loss.querySelector('.bpp-history-run-rating')?.getAttribute('title')
    ).toBe('Rating 596 (-10)');
    expect(loss.querySelector('[data-trend="down"]')?.textContent).toBe('-10');
    expect(abandoned.querySelector('.bpp-outcome')?.textContent).toBe(
      'Abandoned'
    );
    expect(
      abandoned.querySelector('.bpp-history-run-record')?.textContent
    ).toBe('7W');
    const rankOnly = abandoned.querySelector('.bpp-history-run-rating');
    expect(rankOnly?.getAttribute('title')).toBe('Gold');
    expect(rankOnly?.textContent).toBe('Gold');
    expect(rankOnly?.children).toHaveLength(1);
    expect(
      unranked.querySelector('.bpp-history-run-metrics')?.textContent
    ).toBe('4W 5L');
    expect(
      unranked.querySelector('.bpp-history-run-footer')?.textContent
    ).toContain('Unranked');
  });
});

describe('history filters', () => {
  it.each([
    [
      'zh',
      '时间',
      '结果',
      ['全部', '今天', '7天', '30天'],
      ['全部', '十胜', '未达十胜'],
      '清除筛选'
    ],
    [
      'en',
      'Time',
      'Result',
      ['All', 'Today', '7d', '30d'],
      ['All', '10 wins', '<10 wins'],
      'Clear filters'
    ]
  ] as const)(
    'shows compact %s segments and clears every active filter inline',
    async (locale, period, result, times, results, clear) => {
      localStorage.setItem(LOCALE_STORAGE_KEY, locale);
      await render('/history');
      const bar = container.querySelector('.bpp-history-filters')!;
      const labels = (group: string) =>
        [
          ...bar.querySelectorAll(
            `[role="radiogroup"][aria-label="${group}"] label`
          )
        ].map((label) => label.textContent);
      expect(labels(period)).toEqual(times);
      expect(labels(result)).toEqual(results);
      expect(segment(period, 'all').checked).toBe(true);
      expect(segment(result, 'all').checked).toBe(true);
      expect(bar.textContent).not.toContain(clear);

      await act(async () => segment(period, 'last_7_days').click());
      expect(bar.querySelector('.bpp-btn-ghost')?.textContent).toBe(clear);
      await act(async () => segment(result, 'loss').click());
      await act(async () => heroButton('Vanessa').click());
      const card = cardTrigger();
      await chooseCard(locale === 'zh' ? '马龙鱼' : 'Marlon');
      expect(route()).toBe(
        '/history?hero=Vanessa&period=last_7_days&result=loss&card=card-marlon'
      );
      expect(segment(period, 'last_7_days').checked).toBe(true);
      expect(segment(result, 'loss').checked).toBe(true);
      await click(clear);
      expect(route()).toBe('/history');
      expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 0, UNFILTERED);
      expect(segment(period, 'all').checked).toBe(true);
      expect(segment(result, 'all').checked).toBe(true);
      expect(card.textContent).toBe(
        formatMessage(locale, 'historyFilterAllKeyCards')
      );
      expect(bar.textContent).not.toContain(clear);
    }
  );

  it('disables an empty key card pool without disabling result filters', async () => {
    vi.mocked(listHistoryRuns).mockResolvedValue({
      ...loadedPage(),
      key_cards: []
    });
    await render('/history');
    const card = cardTrigger();
    expect(card.disabled).toBe(true);
    await act(async () => card.click());
    expect(card.getAttribute('aria-expanded')).toBe('false');
    expect(container.querySelector('[role="combobox"]')).toBeNull();
    await act(async () => segment('结果', 'win').click());
    expect(route()).toBe('/history?result=win');
    expect(
      container.querySelector('.bpp-history-filters .bpp-btn-ghost')
        ?.textContent
    ).toBe('清除筛选');
  });

  it('reads the first page of a new filter and keeps the filter in the URL', async () => {
    await render('/history?page=3');
    await act(async () => heroButton('Vanessa').click());
    expect(route()).toBe('/history?hero=Vanessa');
    expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 0, {
      hero: 'Vanessa',
      period: 'all',
      result: 'all',
      key_card: null
    });
    await act(async () => segment('结果', 'win').click());
    await act(async () => segment('时间', 'today').click());
    expect(route()).toBe('/history?hero=Vanessa&period=today&result=win');
    expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 0, {
      hero: 'Vanessa',
      period: 'today',
      result: 'win',
      key_card: null
    });
  });

  it('selects a localized card, resets pagination and clears just the card in the URL', async () => {
    await render('/history?result=win&page=3');
    const card = cardTrigger();
    expect(card.textContent).toBe('全部关键卡');
    expect(card.hasAttribute('data-active')).toBe(false);
    await chooseCard('马龙鱼');
    expect(card.dataset.active).toBe('true');
    expect(card.textContent).toBe('马龙鱼');
    expect(document.activeElement).toBe(card);
    expect(route()).toBe('/history?result=win&card=card-marlon');
    expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 0, {
      ...UNFILTERED,
      result: 'win',
      key_card: 'card-marlon'
    });
    await chooseCard('全部关键卡');
    expect(card.hasAttribute('data-active')).toBe(false);
    expect(route()).toBe('/history?result=win');
  });

  it.each([
    ['zh', ['全部关键卡', '珍珠12', '冰刀5', '苹果5', '焰火5', 'Pufferfish1']],
    [
      'en',
      [
        'All key cards',
        'Pearl12',
        'Apple5',
        'Flame5',
        'Ice Blade5',
        'Pufferfish1'
      ]
    ]
  ] as const)(
    'sorts by run count and then localized %s name',
    async (locale, expected) => {
      localStorage.setItem(LOCALE_STORAGE_KEY, locale);
      vi.mocked(listHistoryRuns).mockResolvedValue({
        ...loadedPage(),
        key_cards: [
          {
            template_id: 'apple',
            name: 'Apple',
            name_zh: '苹果',
            run_count: 5
          },
          {
            template_id: 'puffer',
            name: 'Pufferfish',
            name_zh: null,
            run_count: 1
          },
          {
            template_id: 'blade',
            name: 'Ice Blade',
            name_zh: '冰刀',
            run_count: 5
          },
          {
            template_id: 'flame',
            name: 'Flame',
            name_zh: '焰火',
            run_count: 5
          },
          {
            template_id: 'pearl',
            name: 'Pearl',
            name_zh: '珍珠',
            run_count: 12
          }
        ]
      });
      await render('/history');
      await openCards();
      expect(cardOptions().map((option) => option.textContent)).toEqual(
        expected
      );
    }
  );

  it('uses template ID for identical localized names and preserves zero-count URL selections', async () => {
    vi.mocked(listHistoryRuns).mockResolvedValue({
      ...loadedPage(),
      key_cards: [
        { template_id: 'b', name: 'B', name_zh: '刀', run_count: 1 },
        { template_id: 'a', name: 'A', name_zh: '刀', run_count: 1 },
        { template_id: 'missing', name: 'Missing', name_zh: null, run_count: 0 }
      ]
    });
    await render('/history?card=missing');
    expect(cardTrigger().textContent).toBe('Missing');
    const input = await openCards();
    const selected = cardOptions().at(-1)!;
    expect(selected.textContent).toBe('Missing');
    expect(selected.getAttribute('aria-selected')).toBe('true');
    expect(selected.querySelector('svg')).not.toBeNull();
    expect(input.getAttribute('aria-activedescendant')).toBe(selected.id);
    await act(async () => cardOptions()[1].click());
    expect(route()).toBe('/history?card=a');
  });

  it.each([
    ['zh', '马龙鱼12', '没有匹配的关键卡'],
    ['en', 'Marlon12', 'No matching key cards']
  ])(
    'searches both languages in %s and requires every token',
    async (locale, match, empty) => {
      localStorage.setItem(LOCALE_STORAGE_KEY, locale);
      await render('/history');
      const input = await openCards();
      for (const query of ['龙鱼', 'MaRL', '  鱼   LoN  ']) {
        await searchCards(input, query);
        expect(cardOptions().map((option) => option.textContent)).toEqual([
          match
        ]);
      }
      await searchCards(input, '马 puffer');
      expect(cardOptions()).toHaveLength(0);
      expect(input.hasAttribute('aria-activedescendant')).toBe(false);
      expect(
        container.querySelector('.bpp-key-card-picker [role="status"]')
          ?.textContent
      ).toBe(empty);
      await press(input, 'Enter');
      expect(document.activeElement).toBe(input);
      await searchCards(input, '   ');
      expect(cardOptions()).toHaveLength(3);
      await searchCards(input, '马');
      await press(input, 'Enter', true);
      expect(route()).toBe('/history');
      await press(input, 'Enter');
      expect(route()).toBe('/history?card=card-marlon');
    }
  );

  it('navigates the list by keyboard and selects the active option', async () => {
    await render('/history');
    const trigger = cardTrigger();
    await press(trigger, 'ArrowDown');
    const input =
      container.querySelector<HTMLInputElement>('[role="combobox"]')!;
    const list = container.querySelector('[role="listbox"]')!;
    expect(document.activeElement).toBe(input);
    expect(trigger.getAttribute('aria-expanded')).toBe('true');
    expect(input.getAttribute('aria-controls')).toBe(list.id);
    const active = () =>
      document.getElementById(input.getAttribute('aria-activedescendant')!);
    const [all, marlon, puffer] = cardOptions();
    expect(active()).toBe(all);
    await press(input, 'ArrowDown');
    expect(active()).toBe(marlon);
    await press(input, 'End');
    expect(active()).toBe(puffer);
    await press(input, 'Home');
    expect(active()).toBe(all);
    await press(input, 'End');
    await press(input, 'ArrowUp');
    expect(active()).toBe(marlon);
    await press(input, 'Enter');
    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(trigger);
    expect(route()).toBe('/history?card=card-marlon');
  });

  it('dismisses on Escape or outside click and resets the query without changing filters', async () => {
    await render('/history?card=card-pufferfish');
    const trigger = cardTrigger();
    const input = await openCards();
    await searchCards(input, '马');
    await press(input, 'Escape');
    expect(document.activeElement).toBe(trigger);
    expect(cardOptions()).toHaveLength(0);
    expect((await openCards()).value).toBe('');
    await act(async () => {
      document.body.click();
    });
    expect(document.activeElement).toBe(trigger);
    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    expect(route()).toBe('/history?card=card-pufferfish');
  });

  it('pages within the filter', async () => {
    await render('/history?result=win');
    await click('下一页');
    expect(route()).toBe('/history?result=win&page=2');
    expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 10, {
      hero: null,
      period: 'all',
      result: 'win',
      key_card: null
    });
  });

  it('offers to clear a filter that matches no run', async () => {
    vi.mocked(listHistoryRuns).mockImplementation(
      async (_limit, offset, filter) =>
        filter.hero ? loadedPage(offset, 0) : loadedPage(offset)
    );
    await render('/history?hero=Mak');
    expect(container.textContent).toContain('没有符合条件的对局');
    expect(container.textContent).not.toContain('暂无本地战绩');
    const resets = [...container.querySelectorAll('button')].filter(
      (button) => button.textContent === '清除筛选'
    );
    expect(resets).toHaveLength(1);
    expect(resets[0].closest('.bpp-history-filters')).not.toBeNull();
    await click('清除筛选');
    expect(route()).toBe('/history');
    expect(container.querySelectorAll('.bpp-history-run-card')).toHaveLength(
      10
    );
  });

  it('keeps the filter bar mounted while a new filter loads', async () => {
    await render('/history');
    const heroGroup = container.querySelector(
      '[role="group"][aria-label="英雄"]'
    );
    let finish!: () => void;
    vi.mocked(listHistoryRuns).mockImplementationOnce(
      (_limit, offset) =>
        new Promise((resolve) => {
          finish = () => resolve(loadedPage(offset, 3));
        })
    );
    await act(async () => segment('结果', 'win').click());
    expect(container.querySelector('[role="group"][aria-label="英雄"]')).toBe(
      heroGroup
    );
    await act(async () => finish());
    expect(container.querySelector('[role="group"][aria-label="英雄"]')).toBe(
      heroGroup
    );
    expect(container.querySelectorAll('.bpp-history-run-card')).toHaveLength(3);
  });

  it('keeps the filter when it corrects a page beyond the filtered runs', async () => {
    vi.mocked(listHistoryRuns).mockImplementation(async (_limit, offset) =>
      loadedPage(offset, 12)
    );
    await render('/history?result=win&page=5');
    expect(route()).toBe('/history?result=win&page=2');
    expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 10, {
      hero: null,
      period: 'all',
      result: 'win',
      key_card: null
    });
  });

  it('keeps a filter selected after mount when the last page disappears', async () => {
    await render('/history');
    await act(async () => segment('结果', 'win').click());
    await click('下一页');
    expect(route()).toBe('/history?result=win&page=2');
    vi.mocked(listHistoryRuns).mockImplementation(async (_limit, offset) =>
      loadedPage(offset, 4)
    );
    await click('刷新');
    expect(route()).toBe('/history?result=win');
    expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 0, {
      ...UNFILTERED,
      result: 'win'
    });
  });

  it('ignores filter values the list does not offer', async () => {
    await render('/history?period=forever&result=draw&hero=');
    expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 0, {
      hero: null,
      period: 'all',
      result: 'all',
      key_card: null
    });
  });
});

describe('history pagination', () => {
  it('reaches records beyond 200 and keeps summary totals independent of the page', async () => {
    await render('/history?page=24');
    expect(container.querySelectorAll('.bpp-history-run-card')).toHaveLength(5);
    expect(container.textContent).toContain('第 231–235 局，共 235 局');
    expect(
      container.querySelector('.bpp-history-run-card')?.getAttribute('href')
    ).toBe('/history/run-231');
    const next = [...container.querySelectorAll('button')].find(
      (button) => button.textContent === '下一页'
    );
    expect(next?.disabled).toBe(true);
    await click('上一页');
    expect(container.querySelectorAll('.bpp-history-run-card')).toHaveLength(
      10
    );
    expect(container.textContent).toContain('第 221–230 局，共 235 局');
  });

  it('keeps the route and catalog mounted across page and filter changes', async () => {
    await render('/history');
    const wrapper = container.querySelector('.bpp-route-page');
    expect(wrapper).not.toBeNull();
    expect(commandClient.getCardCatalog).toHaveBeenCalled();
    vi.mocked(commandClient.getCardCatalog).mockClear();
    vi.mocked(listHistoryRuns).mockClear();

    await click('下一页');
    expect(route()).toBe('/history?page=2');
    expect(container.querySelector('.bpp-route-page')).toBe(wrapper);
    expect(listHistoryRuns).toHaveBeenCalledOnce();
    expect(commandClient.getCardCatalog).not.toHaveBeenCalled();

    vi.mocked(listHistoryRuns).mockClear();
    await act(async () => heroButton('Vanessa').click());
    expect(route()).toBe('/history?hero=Vanessa');
    expect(container.querySelector('.bpp-route-page')).toBe(wrapper);
    expect(listHistoryRuns).toHaveBeenCalledOnce();
    expect(commandClient.getCardCatalog).not.toHaveBeenCalled();
  });

  it('keeps old rows until a page fails and retries that same page', async () => {
    await render('/history');
    const first = container.querySelector('.bpp-history-run-card');
    let fail!: () => void;
    vi.mocked(listHistoryRuns).mockReturnValueOnce(
      new Promise((_, reject) => {
        fail = () =>
          reject({
            code: 'history_read_failed',
            params: {},
            diagnostic: null
          });
      })
    );
    await click('下一页');
    expect(first?.getAttribute('href')).toBe('/history/run-1');
    expect(container.querySelector('.bpp-history-run-card')).toBe(first);
    expect(
      container
        .querySelector('.bpp-history-run-list')
        ?.getAttribute('aria-busy')
    ).toBe('true');
    expect(container.textContent).toContain('第 1–10 局，共 235 局');
    expect(container.textContent).not.toContain('读取战绩中');
    await act(async () => fail());
    expect(container.querySelectorAll('.bpp-history-run-card')).toHaveLength(0);
    expect(container.textContent).toContain('读取本地战绩失败');
    await click('重试');
    expect(container.textContent).toContain('第 11–20 局，共 235 局');
  });

  it('moves to the last available page after the record count shrinks', async () => {
    vi.mocked(listHistoryRuns).mockImplementation(async (_limit, offset) =>
      loadedPage(offset ?? 0, 12)
    );
    await render('/history?page=5');
    expect(container.querySelectorAll('.bpp-history-run-card')).toHaveLength(2);
    expect(container.textContent).toContain('第 11–12 局，共 12 局');
    expect(container.querySelector('[data-testid="route"]')?.textContent).toBe(
      '/history?page=2'
    );
  });

  it('refreshes the current page when recovery started on an older page', async () => {
    let finishRecovery!: (result: boolean) => void;
    vi.mocked(endGameProcess).mockReturnValueOnce(
      new Promise<boolean>((resolve) => {
        finishRecovery = resolve;
      })
    );
    await render('/history');
    vi.mocked(listHistoryRuns).mockRejectedValueOnce({
      code: 'history_read_blocked_by_game',
      params: { game_path: '/game' },
      diagnostic: null
    });
    await click('刷新');
    await click('结束游戏进程');
    expect(endGameProcess).toHaveBeenCalledWith('/game');
    await click('下一页');
    expect(
      container.querySelector('.bpp-history-run-card')?.getAttribute('href')
    ).toBe('/history/run-11');

    await act(async () => finishRecovery(true));

    expect(listHistoryRuns).toHaveBeenLastCalledWith(10, 10, UNFILTERED);
    expect(
      container.querySelector('.bpp-history-run-card')?.getAttribute('href')
    ).toBe('/history/run-11');
    expect(container.textContent).toContain('第 11–20 局，共 235 局');
  });

  it('treats an invalid page parameter as the first page', async () => {
    await render('/history?page=Infinity');
    expect(container.textContent).toContain('第 1–10 局，共 235 局');
  });

  it('does not refresh an unmounted page when recovery completes after navigation', async () => {
    let finishRecovery!: (result: boolean) => void;
    vi.mocked(endGameProcess).mockReturnValueOnce(
      new Promise<boolean>((resolve) => {
        finishRecovery = resolve;
      })
    );
    await render('/history');
    const wrapper = container.querySelector('.bpp-route-page');
    vi.mocked(listHistoryRuns).mockRejectedValueOnce({
      code: 'history_read_blocked_by_game',
      params: { game_path: '/game' },
      diagnostic: null
    });
    await click('刷新');
    await click('结束游戏进程');
    const run = container.querySelector<HTMLAnchorElement>(
      '.bpp-history-run-card'
    )!;
    await act(async () => run.click());
    expect(route()).toBe('/history/run-1');
    expect(container.querySelector('.bpp-route-page')).not.toBe(wrapper);
    expect(container.querySelector('.bpp-history-run-card')).toBeNull();
    vi.mocked(listHistoryRuns).mockClear();

    await act(async () => finishRecovery(true));

    expect(listHistoryRuns).not.toHaveBeenCalled();
  });
});

const thumbnailUrl = (source: number, shot = 'shot-1') =>
  `http://127.0.0.1:17654/history/${source}/images/${shot}/strip`;
const thumbnailPage = (source: number, hero: string) => ({
  ...loadedPage(0, 1),
  runs: [
    {
      ...runs[0],
      hero,
      screenshot_id: 'shot-1',
      thumbnail_url: thumbnailUrl(source)
    }
  ]
});

describe('History thumbnails', () => {
  const item = {
    instance_id: 'first',
    template_id: 'card-marlon',
    name: 'Marlon',
    name_zh: '马龙鱼',
    tier: 'Gold',
    enchant: null,
    size: 2,
    slot: 4,
    attributes: { DamageAmount: 75, Ammo: 1, AmmoMax: 4 }
  };
  it('renders ten noninteractive slots, including an empty capture, without a screenshot', async () => {
    vi.mocked(listHistoryRuns).mockResolvedValue({
      ...loadedPage(0, 2),
      runs: [
        { ...runs[0], final_board: [item] },
        { ...runs[1], final_board: [] }
      ]
    });
    await render('/history');
    expect(container.querySelectorAll('.bpp-board-slot')).toHaveLength(20);
    expect(container.querySelector('.bpp-board-empty')).not.toBeNull();
    expect(
      container.querySelector('.bpp-history-run-card button, .bpp-board-span')
    ).toBeNull();
    const tile = container.querySelector('.bpp-board-card')!;
    expect(tile.textContent).toContain('马龙鱼');
    expect(tile.textContent).toContain('1/4');
    expect(tile.textContent).toContain('75');
    await act(async () => (tile as HTMLElement).click());
    expect(route()).toBe('/history/run-1');
  });

  it('replaces the screenshot fallback and its warning only after the index loads', async () => {
    const page = thumbnailPage(0, 'Vanessa');
    vi.mocked(listHistoryRuns).mockResolvedValue({
      ...page,
      runs: [{ ...page.runs[0], final_board: [item] }]
    });
    vi.mocked(commandClient.getCardCatalog).mockResolvedValue({
      revision: 'history-board',
      current: true,
      gameFound: true,
      progress: null,
      failed: false,
      lastError: null,
      exportedAtMs: null,
      files: 1,
      bytes: 1
    });
    let finish!: (response: Response) => void;
    const index = new Promise<Response>((resolve) => {
      finish = resolve;
    });
    vi.stubGlobal(
      'fetch',
      vi.fn(() => index)
    );
    vi.mocked(prepareHistoryThumbnails).mockRejectedValue({
      code: 'history_thumbnails_unavailable',
      params: {},
      diagnostic: null
    });
    await render('/history');
    expect(container.textContent).toContain('缩略图服务无法启动');
    expect(container.querySelector('.bpp-board')).toBeNull();
    await act(async () =>
      finish(
        Response.json({
          version: 4,
          cards: { 'card-marlon': '0123456789abcdef0123.webp' }
        })
      )
    );
    expect(container.querySelector('.bpp-board-card img')).not.toBeNull();
    expect(container.textContent).not.toContain('缩略图服务无法启动');
    expect(container.querySelector('.bpp-history-run-card button')).toBeNull();
  });
  it('loads the list before preparation completes, then displays the prepared image', async () => {
    let ready!: () => void;
    const preparing = new Promise<null>((resolve) => {
      ready = () => resolve(null);
    });
    vi.mocked(listHistoryRuns).mockResolvedValue(thumbnailPage(0, 'Vanessa'));
    vi.mocked(prepareHistoryThumbnails).mockReturnValue(preparing);
    await render('/history');
    expect(container.textContent).toContain('凡妮莎');
    expect(container.textContent).toContain('正在加载截图…');
    expect(container.textContent).not.toContain('刷新页面可重试');
    expect(container.querySelector('.bpp-history-run-preview img')).toBeNull();
    await act(async () => ready());
    expect(
      container
        .querySelector('.bpp-history-run-preview img')
        ?.getAttribute('src')
    ).toBe(thumbnailUrl(0));
    expect(container.querySelector('a[href="/stream"]')).toBeNull();
  });

  it.each([
    ['zh', '暂无截图', '缩略图不可用；刷新页面可重试。', '刷新'],
    [
      'en',
      'No screenshot',
      'Thumbnail unavailable; refresh to retry.',
      'Refresh'
    ]
  ] as const)(
    'keeps missing screenshots distinct from failed thumbnails in %s',
    async (locale, empty, failed, refresh) => {
      localStorage.setItem(LOCALE_STORAGE_KEY, locale);
      vi.mocked(listHistoryRuns).mockResolvedValue({
        ...loadedPage(0, 2),
        runs: [runs[1], ...thumbnailPage(0, 'Vanessa').runs]
      });
      vi.mocked(prepareHistoryThumbnails).mockRejectedValue(
        new Error('unavailable')
      );
      await render('/history');
      const cards = container.querySelectorAll('.bpp-history-run-card');
      expect(cards[0].textContent).toContain(empty);
      expect(cards[0].textContent).not.toContain(failed);
      expect(cards[1].textContent).toContain(failed);

      vi.mocked(prepareHistoryThumbnails).mockResolvedValue(null);
      await click(refresh);
      expect(cards[0].textContent).toContain(empty);
      expect(cards[0].querySelector('img')).toBeNull();
      expect(cards[1].querySelector('img')).not.toBeNull();
    }
  );

  it.each([
    ['zh', '缩略图不可用；刷新页面可重试。', '刷新'],
    ['en', 'Thumbnail unavailable; refresh to retry.', 'Refresh']
  ] as const)(
    'uses only the card fallback on failure in %s and retries the same image',
    async (locale, fallback, refresh) => {
      localStorage.setItem(LOCALE_STORAGE_KEY, locale);
      vi.mocked(listHistoryRuns).mockResolvedValue(thumbnailPage(0, 'Vanessa'));
      vi.mocked(prepareHistoryThumbnails).mockRejectedValue(
        new Error('port occupied')
      );
      await render('/history');
      expect(container.textContent).toContain(
        locale === 'zh' ? '凡妮莎' : 'Vanessa'
      );
      expect(container.textContent).toContain(fallback);
      expect(container.textContent).not.toMatch(
        /Stream|service|服务|直播|port occupied/
      );
      expect(container.querySelector('a[href="/stream"]')).toBeNull();
      vi.mocked(prepareHistoryThumbnails).mockResolvedValue(null);
      await click(refresh);
      const image = container.querySelector('.bpp-history-run-preview img');
      expect(image).not.toBeNull();
      await act(async () => image!.dispatchEvent(new Event('error')));
      expect(
        container.querySelector('.bpp-history-run-preview img')
      ).toBeNull();
      expect(container.textContent).toContain(fallback);
      await click(refresh);
      expect(
        container
          .querySelector('.bpp-history-run-preview img')
          ?.getAttribute('src')
      ).toBe(thumbnailUrl(0));
    }
  );

  it.each([
    [
      'zh',
      '缩略图服务无法启动，本地端口可能被占用；战绩仍可正常浏览。',
      '缩略图不可用；刷新页面可重试。',
      '刷新'
    ],
    [
      'en',
      "Thumbnails can't load: the local image service couldn't start (its port may be in use). History still works.",
      'Thumbnail unavailable; refresh to retry.',
      'Refresh'
    ]
  ] as const)(
    'tells %s readers when the image service cannot start, above cards that keep their fallback',
    async (locale, notice, fallback, refresh) => {
      localStorage.setItem(LOCALE_STORAGE_KEY, locale);
      vi.mocked(listHistoryRuns).mockResolvedValue(thumbnailPage(0, 'Vanessa'));
      vi.mocked(prepareHistoryThumbnails).mockRejectedValue({
        code: 'history_thumbnails_unavailable',
        params: { operation: 'prepare_history_thumbnails' },
        diagnostic: 'Address already in use (os error 48)'
      });
      await render('/history');
      const status = [...container.querySelectorAll('[role="status"]')].find(
        (element) => element.textContent?.includes(notice)
      );
      expect(status).toBeDefined();
      expect(status!.querySelector('button, a')).toBeNull();
      expect(
        status!.compareDocumentPosition(
          container.querySelector('.bpp-history-run-list')!
        ) & Node.DOCUMENT_POSITION_FOLLOWING
      ).toBeTruthy();
      expect(container.textContent).toContain(
        locale === 'zh' ? '凡妮莎' : 'Vanessa'
      );
      expect(
        container.querySelector('.bpp-history-run-preview-empty')?.textContent
      ).toBe(fallback);

      vi.mocked(prepareHistoryThumbnails).mockResolvedValue(null);
      await click(refresh);
      expect(container.textContent).not.toContain(notice);
      expect(
        container
          .querySelector('.bpp-history-run-preview img')
          ?.getAttribute('src')
      ).toBe(thumbnailUrl(0));
    }
  );

  it('keeps loaded thumbnails through a focus refresh and retries only failed ones', async () => {
    vi.mocked(listHistoryRuns).mockResolvedValue({
      ...loadedPage(0, 2),
      runs: [
        { ...runs[0], screenshot_id: 'shot-1', thumbnail_url: thumbnailUrl(0) },
        {
          ...runs[1],
          screenshot_id: 'shot-2',
          thumbnail_url: thumbnailUrl(0, 'shot-2')
        }
      ]
    });
    await render('/history');
    const [loaded, broken] = container.querySelectorAll(
      '.bpp-history-run-preview img'
    );
    await act(async () => broken.dispatchEvent(new Event('error')));
    expect(
      container.querySelectorAll('.bpp-history-run-preview img')
    ).toHaveLength(1);

    let ready!: () => void;
    vi.mocked(prepareHistoryThumbnails).mockReturnValueOnce(
      new Promise<null>((resolve) => {
        ready = () => resolve(null);
      })
    );
    await act(async () => window.dispatchEvent(new Event('focus')));
    expect(container.querySelector('.bpp-history-run-preview img')).toBe(
      loaded
    );
    await act(async () => ready());
    const images = container.querySelectorAll('.bpp-history-run-preview img');
    expect(images).toHaveLength(2);
    expect(images[0]).toBe(loaded);
    expect(images[1]).not.toBe(broken);
    expect(images[1].getAttribute('src')).toBe(thumbnailUrl(0, 'shot-2'));
  });

  it('refreshes the current list and images when the same window becomes visible or regains focus', async () => {
    vi.useFakeTimers();
    vi.mocked(listHistoryRuns).mockResolvedValue(
      thumbnailPage(0, 'Installation A')
    );
    await render('/history');
    const visibility = vi.spyOn(document, 'visibilityState', 'get');
    visibility.mockReturnValue('hidden');
    await act(async () =>
      document.dispatchEvent(new Event('visibilitychange'))
    );
    vi.mocked(listHistoryRuns).mockResolvedValue(
      thumbnailPage(1, 'Installation B')
    );
    visibility.mockReturnValue('visible');
    await act(async () =>
      document.dispatchEvent(new Event('visibilitychange'))
    );
    expect(container.textContent).toContain('Installation B');
    expect(container.textContent).not.toContain('Installation A');
    expect(
      container
        .querySelector('.bpp-history-run-preview img')
        ?.getAttribute('src')
    ).toBe(thumbnailUrl(1));
    vi.mocked(prepareHistoryThumbnails).mockRejectedValue(new Error('stopped'));
    vi.advanceTimersByTime(101);
    await act(async () => window.dispatchEvent(new Event('focus')));
    expect(container.querySelector('.bpp-history-run-preview img')).toBeNull();
    vi.mocked(prepareHistoryThumbnails).mockResolvedValue(null);
    vi.advanceTimersByTime(101);
    await act(async () => window.dispatchEvent(new Event('focus')));
    expect(
      container.querySelector('.bpp-history-run-preview img')
    ).not.toBeNull();
  });
});

const v5Only = (
  overrides: Partial<LegacyDataPresence>
): LegacyDataPresence => ({
  game_path: '/Games/The Bazaar',
  roots: ['BazaarPlusPlusV5'],
  installed_mod_data_root: 'current',
  ...overrides
});

function installLink() {
  return [...container.querySelectorAll('a')].find(
    (link) =>
      link.getAttribute('href')?.startsWith('/#') ||
      link.getAttribute('href') === '/'
  );
}

describe('history without a current database', () => {
  beforeEach(() => {
    vi.mocked(listHistoryRuns).mockRejectedValue({
      code: 'history_unavailable',
      params: {},
      diagnostic: null
    });
  });

  it('points at the reinstall hint when the mod still writes an old folder', async () => {
    vi.mocked(commandClient.getLegacyDataPresence).mockResolvedValue(
      v5Only({ installed_mod_data_root: 'reinstall_required' })
    );
    await render('/history');

    expect(container.textContent).toContain(
      formatMessage('zh', 'historyUnavailableReinstall')
    );
    expect(installLink()?.getAttribute('href')).toBe('/#legacy-data');
  });

  it('keeps the plain Install link when the mod writes the current folder', async () => {
    vi.mocked(commandClient.getLegacyDataPresence).mockResolvedValue(
      v5Only({})
    );
    await render('/history');

    expect(commandClient.getLegacyDataPresence).toHaveBeenCalledWith(null);
    expect(container.textContent).toContain(
      formatMessage('zh', 'historyProblemUnavailable')
    );
    expect(installLink()?.getAttribute('href')).toBe('/');
  });

  it('keeps the plain Install link without V5 history', async () => {
    vi.mocked(commandClient.getLegacyDataPresence).mockRejectedValue(
      new Error('unreadable')
    );
    await render('/history');

    expect(container.textContent).toContain(
      formatMessage('zh', 'historyProblemUnavailable')
    );
    const link = installLink();
    expect(link?.getAttribute('href')).toBe('/');
    expect(link?.textContent).toBe(formatMessage('zh', 'historyOpenInstall'));
  });
});
