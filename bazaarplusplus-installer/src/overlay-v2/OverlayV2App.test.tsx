// @vitest-environment jsdom

import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, expect, it, vi } from 'vite-plus/test';
import { publishedCardSource } from '@bazaarplusplus/ui/game';
import { OverlayV2App } from './OverlayV2App';
import { liveCardStats as liveStats } from '@bazaarplusplus/ui/game';
import { readOptions } from './options';
import * as badges from './badges';
import { reconcileHistory, type OverlayState } from './state';

const art = '0123456789abcdef0123.webp';
const index = {
  version: 4,
  names: { fish: 'Pufferfish' },
  cards: { fish: art },
  heroes: { TheDragons: { portrait: art }, Vanessa: { portrait: art } },
  cardChrome: { 'frame-gold-2': art, 'frame-diamond-2': art },
  fx: { fish: 'fx-0123456789abcdef0123.json' },
  text: { zh: 'text-zh-11111111111111111111.json' }
};

const sampleCard = {
  instance_id: 'a',
  template_id: 'fish',
  name: 'Pufferfish',
  name_zh: '河豚',
  size: 2 as const,
  slot: 0,
  tier: 'Gold',
  enchant: 'Fiery',
  attributes: {
    DamageAmount: 120,
    BurnApplyAmount: 18,
    Multicast: 2,
    AmmoMax: 4,
    Ammo: 0
  }
};

const live: OverlayState = {
  mode: 'live',
  settings: {
    display_mode: 'current',
    show_stash: true,
    show_days: true,
    show_history: true
  },
  run: {
    hero: 'Vanessa',
    day: 3,
    victories: 1,
    losses: 1,
    prestige: 14,
    player_rating: 1064
  },
  battles: [
    { battle_id: 'b1', day: 1, result: 'win', opponent_hero: 'TheDragons' },
    { battle_id: 'b2', day: 2, result: 'loss', opponent_hero: 'Dooley' }
  ],
  stash_available: true,
  unlocked_stash_sockets_mask: 515,
  stash_cards: [sampleCard],
  history_runs: [
    {
      run_id: 'hist-1',
      hero: 'TheDragons',
      victories: 10,
      losses: 0,
      prestige: 20,
      battle_count: 10,
      board_cards: [
        {
          ...sampleCard,
          instance_id: 'h1',
          tier: 'Diamond',
          enchant: 'Obsidian'
        }
      ],
      strip_url: '/images/shot-1/strip'
    }
  ],
  catalog_revision: 'local'
};

let container: HTMLDivElement;
let root: Root;
const fetchState = vi.fn<(init: RequestInit) => Promise<Response>>();
const fetchCatalog = vi.fn(async (_url: string) => Response.json(index));
function response(state: OverlayState) {
  return Response.json(state, { headers: { ETag: '"first"' } });
}

beforeEach(() => {
  vi.useFakeTimers();
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  fetchState.mockReset().mockResolvedValueOnce(response(live));
  fetchCatalog.mockClear();
  vi.stubGlobal('fetch', (url: string, init: RequestInit) =>
    url === '/api/overlay/v2/state' ? fetchState(init) : fetchCatalog(url)
  );
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
});
afterEach(async () => {
  await act(async () => root.unmount());
  container.remove();
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

async function render(search = '', state?: OverlayState) {
  if (state) fetchState.mockReset().mockResolvedValueOnce(response(state));
  await act(async () =>
    root.render(<OverlayV2App options={readOptions(search)} />)
  );
}

it('keeps empty and partially spent ammo together with live gems and multicast', () => {
  expect(liveStats(live.stash_cards[0].attributes)).toEqual({
    gems: [
      { kind: 'damage', value: 120 },
      { kind: 'burn', value: 18 }
    ],
    multicast: 2,
    ammo: { current: 0, max: 4 }
  });
  expect(liveStats({ AmmoMax: 3, Ammo: 1 })?.ammo).toEqual({
    current: 1,
    max: 3
  });
  expect(liveStats({ AmmoMax: 3 })?.ammo).toEqual({ current: 3, max: 3 });
  expect(liveStats({ AmmoMax: 0 })).toBeUndefined();
});

it('renders the v1 shell, full-width live stash, clean daily strip, and ui-kit session history', async () => {
  await render('', { ...live, catalog_revision: 'native' });
  expect(fetchCatalog).toHaveBeenCalledExactlyOnceWith(
    '/card-catalog/index.json'
  );
  expect(container.querySelector('.v2-header-brand')?.textContent).toBe(
    'BazaarPlusPlus'
  );
  expect(container.querySelector('.v2-status-line')?.textContent).toBe('Live');
  expect(container.querySelector('.run-header')).toBeNull();

  // Live Stash has leading STASH rail, 10 slots with locks & WebGL FX always on
  const stashRow = container.querySelector('.v2-stash-row')!;
  expect(stashRow.querySelector('.v2-rail-label')?.textContent).toBe('STASH');
  const stashBoard = stashRow.querySelector('.bpp-board')!;
  expect(stashBoard.getAttribute('data-fx')).toBe('1');
  const slots = stashBoard.querySelectorAll('.bpp-board-slot');
  expect(slots).toHaveLength(10);
  expect(stashBoard.querySelectorAll('[data-occupied="true"]')).toHaveLength(2);
  expect(stashBoard.querySelectorAll('[data-locked="true"] svg')).toHaveLength(
    7
  );
  expect(slots[9].getAttribute('data-locked')).toBe('false');
  // Empty, locked and occupied sockets share the board's equal 10-column grid.
  expect((stashBoard as HTMLElement).style.gridTemplateColumns).toBe('');
  slots.forEach((slot, column) =>
    expect((slot as HTMLElement).style.gridColumn).toBe(String(column + 1))
  );
  expect(
    stashBoard
      .querySelector('.bpp-tier-gold[data-frame="native"] img[alt="河豚"]')
      ?.getAttribute('src')
  ).toBe('/card-catalog/' + art);
  expect(stashBoard.querySelector('canvas.bpp-card-fx')).not.toBeNull();

  // Daily PvP strip has VS rail, 13-col fluid grid, portrait + result bar on settled days and pending day number
  expect(
    container.querySelector('.v2-day-strip .v2-rail-label')?.textContent
  ).toBe('VS');
  expect(container.querySelector('.v2-days')?.getAttribute('style')).toContain(
    '--v2-day-cols: 13'
  );
  const dayTiles = container.querySelectorAll('.v2-day');
  expect(dayTiles).toHaveLength(3);
  expect(dayTiles[0].querySelector('.v2-day-num')).toBeNull();
  expect(dayTiles[0].getAttribute('aria-label')).toContain('第 1 天');
  expect(dayTiles[2].getAttribute('aria-current')).toBe('step');
  expect(dayTiles[2].textContent).toBe('3');
  expect(container.querySelector('.mark')).toBeNull();
  expect(container.querySelector('.bpp-card-stats')).toBeNull();
  expect(container.querySelector('.v2-section-divider')).not.toBeNull();

  // Session history uses authentic v1 SVG badges + ui-kit board
  const historyRows = container.querySelectorAll('.v2-run-row');
  expect(historyRows).toHaveLength(1);
  const badgeImgs = historyRows[0].querySelectorAll<HTMLImageElement>(
    '.v2-metric-badge-svg'
  );
  expect(badgeImgs).toHaveLength(2);
  expect(badgeImgs[0].getAttribute('src')).toBe(
    '/assets/badges/wins/wins-10-dia.svg'
  );
  expect(badgeImgs[1].getAttribute('src')).toBe(
    '/assets/badges/info/info-dra-10.svg'
  );
  expect(historyRows[0].querySelector('.v2-board-embedded')).not.toBeNull();
});

it('honors persisted server-side module switches, display_mode, and css frame fallback', async () => {
  await render('?lang=en&frame=css', {
    ...live,
    settings: {
      display_mode: 'herohalf',
      show_stash: true,
      show_days: false,
      show_history: true
    },
    history_runs: [
      {
        ...live.history_runs![0],
        board_cards: [],
        strip_url: '/images/shot-1/strip'
      }
    ]
  });
  expect(container.querySelector('.v2-day-strip')).toBeNull();
  expect(
    container.querySelector('.v2-stash-row .bpp-board')?.getAttribute('data-fx')
  ).toBe('1');
  expect(container.querySelector('.bpp-card-frame')).toBeNull();
  expect(container.querySelector('.bpp-card')?.getAttribute('title')).toContain(
    'Pufferfish'
  );
  expect(container.textContent).toContain('Fiery');
  expect(container.querySelector('.bpp-card-stats')).toBeNull();
  expect(container.querySelector('[data-stat="ammo"]')).toBeNull();
  expect(container.querySelector('[data-stat="damage"]')).toBeNull();
  // History row obeys display_mode='herohalf' and falls back to strip_url when board_cards is empty
  expect(
    container.querySelector('.v2-meta-stack.mode-herohalf')
  ).not.toBeNull();
  expect(
    container
      .querySelectorAll<HTMLImageElement>('.v2-metric-badge-svg')[1]
      .getAttribute('src')
  ).toBe('/assets/badges/herohalf/herohalf-dra.svg');
  expect(
    container
      .querySelector<HTMLImageElement>('.v2-strip-stage img')
      ?.getAttribute('src')
  ).toBe('/images/shot-1/strip');
});

it('clears the current-day pending tile once that day settles and hides current-run modules when not live', async () => {
  await render('?lang=en', {
    ...live,
    settings: {
      display_mode: 'current',
      show_stash: false,
      show_days: true,
      show_history: true
    }
  });
  expect(container.querySelector('.v2-stash-row')).toBeNull();
  expect(
    container
      .querySelector('.v2-day[data-result="win"]')
      ?.getAttribute('aria-label')
  ).toBe('Day 1 · The Dragons · Win');
  expect(container.querySelector('[aria-current]')?.textContent).toBe('3');
  fetchState.mockResolvedValueOnce(
    response({
      ...live,
      settings: {
        display_mode: 'current',
        show_stash: false,
        show_days: true,
        show_history: true
      },
      battles: [
        ...live.battles,
        { battle_id: 'b3', day: 3, result: 'win', opponent_hero: 'Mak' }
      ]
    })
  );
  await tick();
  expect(container.querySelector('[aria-current]')).toBeNull();
  expect(container.querySelectorAll('.v2-day')).toHaveLength(3);

  // Between runs (mode === 'recent'): only session history remains, current-run modules disappear
  fetchState.mockResolvedValueOnce(
    response({
      ...live,
      mode: 'recent',
      catalog_revision: null
    })
  );
  await tick();
  expect(fetchCatalog).toHaveBeenCalledWith(
    publishedCardSource.base + 'index.json'
  );
  expect(container.querySelector('.v2-stash-row')).toBeNull();
  expect(container.querySelector('.v2-day-strip')).toBeNull();
  expect(container.querySelector('.v2-section-divider')).toBeNull();
  expect(container.querySelectorAll('.v2-run-row')).toHaveLength(1);
});

it('shows waiting status in the v1 shell when idle and no session history exists', async () => {
  await render('?lang=en', {
    ...live,
    mode: 'idle',
    run: null,
    history_runs: []
  });
  expect(container.querySelector('.v2-status-line')?.textContent).toBe(
    'Waiting'
  );
  expect(container.querySelector('.v2-empty-title')?.textContent).toBe(
    'Waiting for match…'
  );
});

async function tick() {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(350);
  });
}

it('revalidates every 350ms, keeps the frame on 304 and transient errors, and aborts on unmount', async () => {
  await render();
  const tile = container.querySelector('.v2-stash-row .bpp-card');
  fetchState
    .mockResolvedValueOnce(new Response(null, { status: 304 }))
    .mockRejectedValueOnce(new Error('restart'))
    .mockResolvedValueOnce(new Response(null, { status: 503 }))
    .mockResolvedValueOnce(
      response({ ...live, mode: 'idle', run: null, history_runs: [] })
    );
  for (let i = 0; i < 3; i += 1) {
    await tick();
    expect(fetchState).toHaveBeenLastCalledWith(
      expect.objectContaining({ headers: { 'If-None-Match': '"first"' } })
    );
    expect(container.querySelector('.v2-stash-row .bpp-card')).toBe(tile);
  }
  await tick();
  expect(container.querySelector('.v2-empty-title')?.textContent).toBe(
    '等待对局开始…'
  );
  const signal = fetchState.mock.calls[0][0].signal;
  await act(async () => root.render(null));
  expect(signal?.aborted).toBe(true);
  await tick();
  expect(fetchState).toHaveBeenCalledTimes(5);
});

it('omits tier bars on both boards', async () => {
  await render();
  expect(container.querySelectorAll('.bpp-board')).toHaveLength(2);
  expect(container.querySelector('.bpp-board-span')).toBeNull();
});

it('hides unavailable stash without a placeholder and keeps days and history', async () => {
  await render('', { ...live, stash_available: false, stash_cards: [] });
  expect(container.querySelector('.v2-stash-row')).toBeNull();
  expect(container.textContent).not.toContain('等待背包数据');
  expect(container.querySelector('.v2-day-strip')).not.toBeNull();
  expect(container.querySelector('.v2-run-row')).not.toBeNull();
});

it('aligns history row badge stack height and width to rendered card frame height including stack gap', async () => {
  const originalGetRect = HTMLElement.prototype.getBoundingClientRect;
  const originalGetComputedStyle = window.getComputedStyle;
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(
    function (this: HTMLElement) {
      if (this.classList.contains('bpp-card-frame')) {
        return new DOMRect(0, 10, 40, 103);
      }
      if (this.classList.contains('v2-run-visual')) {
        return new DOMRect(0, 0, 400, 120);
      }
      return originalGetRect.call(this);
    }
  );
  vi.spyOn(window, 'getComputedStyle').mockImplementation((el, pseudo) => {
    const style = originalGetComputedStyle(el, pseudo);
    if (el instanceof HTMLElement && el.classList.contains('v2-meta-stack')) {
      return new Proxy(style, {
        get(target, prop) {
          return prop === 'rowGap' ? '3px' : Reflect.get(target, prop);
        }
      });
    }
    return style;
  });

  try {
    await render('', { ...live, catalog_revision: 'native' });
    const meta = container.querySelector<HTMLElement>('.v2-run-meta')!;
    expect(meta.style.height).toBe('103px');
    // (103 - 3) * 0.5 = 50px so each 1:1 badge is 50x50 with a 3px gap -> 103px total
    expect(meta.style.width).toBe('50px');
  } finally {
    vi.restoreAllMocks();
  }
});

it.each([
  ['/overlay', 1],
  ['/overlay/v2', 0]
] as const)('handles a switch to classic on %s', async (path, count) => {
  const original = window.location.href;
  window.history.replaceState(null, '', path);
  try {
    const onVersionSwitch = vi.fn();
    fetchState
      .mockReset()
      .mockResolvedValueOnce(
        response({ ...live, settings: { overlay_version: 'v1' } })
      );
    await act(async () =>
      root.render(
        <OverlayV2App
          options={readOptions('')}
          onVersionSwitch={onVersionSwitch}
        />
      )
    );
    expect(onVersionSwitch).toHaveBeenCalledTimes(count);
  } finally {
    window.history.replaceState(null, '', original);
  }
});

it('reuses history rows by ID across insertions but detects nested changes', () => {
  expect(reconcileHistory(live, structuredClone(live)).history_runs).toBe(
    live.history_runs
  );
  const old = live.history_runs![0];
  const copy = structuredClone(old);
  const next = { ...live, history_runs: [{ ...copy, run_id: 'new' }, copy] };
  expect(reconcileHistory(live, next).history_runs![1]).toBe(old);
  copy.board_cards[0].attributes.DamageAmount++;
  expect(reconcileHistory(live, next).history_runs![1]).toBe(copy);
});

it('skips unchanged history row renders on live updates', async () => {
  const badge = vi.spyOn(badges, 'secondaryBadgeAsset');
  try {
    await render();
    expect(badge).toHaveBeenCalled();
    badge.mockClear();
    fetchState.mockResolvedValueOnce(
      response({ ...live, run: { ...live.run!, day: 5 } })
    );
    await act(() => vi.advanceTimersByTimeAsync(350));
    expect(badge).not.toHaveBeenCalled();
    fetchState.mockResolvedValueOnce(
      response({
        ...live,
        history_runs: [{ ...live.history_runs![0], victories: 8 }]
      })
    );
    await act(() => vi.advanceTimersByTimeAsync(350));
    expect(badge).toHaveBeenCalledTimes(1);
  } finally {
    badge.mockRestore();
  }
});
