// @vitest-environment jsdom

import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, expect, it, vi } from 'vite-plus/test';
import { publishedCardSource } from '@bazaarplusplus/ui/game';
import { OverlayV2App } from './OverlayV2App';
import { liveStats } from './LiveStashBoard';
import { readOptions } from './options';
import type { OverlayState } from './state';

const art = '0123456789abcdef0123.webp';
const index = {
  version: 4,
  names: { fish: 'Pufferfish' },
  cards: { fish: art },
  heroes: { TheDragons: { portrait: art }, Vanessa: { portrait: art } },
  cardChrome: { 'frame-gold-2': art },
  fx: { fish: 'fx-0123456789abcdef0123.json' },
  text: { zh: 'text-zh-11111111111111111111.json' }
};
const live: OverlayState = {
  mode: 'live',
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
  stash_cards: [
    {
      instance_id: 'a',
      template_id: 'fish',
      name: 'Pufferfish',
      name_zh: '河豚',
      size: 2,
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

it('defaults to both modules and renders local art, native frames, FX and non-contiguous socket bits', async () => {
  await render('', { ...live, catalog_revision: 'native' });
  expect(fetchCatalog).toHaveBeenCalledExactlyOnceWith(
    '/card-catalog/index.json'
  );
  expect(container.querySelector('.run-header')).toBeNull();
  expect(container.querySelectorAll('.day')).toHaveLength(3);
  const slots = container.querySelectorAll('.bpp-board-slot');
  expect(slots).toHaveLength(10);
  expect(container.querySelector('.bpp-board')?.getAttribute('data-fx')).toBe(
    '1'
  );
  expect(container.querySelectorAll('[data-occupied="true"]')).toHaveLength(2);
  expect(container.querySelectorAll('[data-locked="true"] svg')).toHaveLength(
    7
  );
  expect(slots[9].getAttribute('data-locked')).toBe('false');
  expect(
    container.querySelector('.bpp-board-card')?.getAttribute('style')
  ).toContain('1 / span 2');
  expect(
    container
      .querySelector('.bpp-tier-gold[data-frame="native"] img[alt="河豚"]')
      ?.getAttribute('src')
  ).toBe('/card-catalog/' + art);
  expect(container.querySelector('canvas.bpp-card-fx')).not.toBeNull();
  expect(container.querySelector('.bpp-card-stats')).not.toBeNull();
});

it('disables shaders independently of enchantments and supports flat frames in a stash-only source', async () => {
  await render('?view=stash&lang=en&fx=0&frame=css');
  expect(container.querySelector('.day-strip')).toBeNull();
  expect(container.querySelector('.bpp-board')?.getAttribute('data-fx')).toBe(
    '0'
  );
  expect(container.querySelector('.bpp-card-fx')).toBeNull();
  expect(container.querySelector('.bpp-card-frame')).toBeNull();
  expect(container.querySelector('.bpp-card')?.getAttribute('title')).toContain(
    'Pufferfish'
  );
  expect(container.textContent).toContain('Fiery');
  expect(container.querySelector('[data-stat="ammo"]')?.textContent).toBe(
    '0/4'
  );
  expect(container.querySelector('[data-stat="damage"]')?.textContent).toBe(
    '120'
  );
});

it('shows localized opponent portraits and a pending chip only until the current day is recorded', async () => {
  await render('?view=days&lang=en');
  expect(container.querySelector('.bpp-board')).toBeNull();
  expect(container.querySelector('.run-header')).toBeNull();
  expect(
    container.querySelector('[data-result="win"]')?.getAttribute('aria-label')
  ).toBe('D1 · The Dragons · Win');
  expect(
    container.querySelector('[data-result="win"] [data-variant="portrait"] img')
  ).not.toBeNull();
  expect(
    container.querySelector('[data-result="loss"] [title="Dooley"]')
  ).not.toBeNull();
  expect(container.querySelector('[aria-current]')?.textContent).toBe('D3');
  fetchState.mockResolvedValueOnce(
    response({
      ...live,
      battles: [
        ...live.battles,
        { battle_id: 'b3', day: 3, result: 'win', opponent_hero: 'Mak' }
      ]
    })
  );
  await tick();
  expect(container.querySelector('[aria-current]')).toBeNull();
  expect(container.querySelectorAll('.day')).toHaveLength(3);
});

it('falls back to published assets and keeps only the finished record after settlement', async () => {
  await render('?view=all&fx=1', {
    ...live,
    mode: 'recent',
    catalog_revision: null
  });
  expect(fetchCatalog).toHaveBeenCalledWith(
    publishedCardSource.base + 'index.json'
  );
  expect(container.querySelectorAll('.day')).toHaveLength(2);
  expect(container.querySelector('[title="双龙"]')).not.toBeNull();
  expect(container.querySelector('[aria-current], .bpp-board')).toBeNull();
});

it.each([
  [
    '?lang=en',
    { ...live, mode: 'idle' as const, run: null },
    'Waiting for match…'
  ],
  ['?view=stash', { ...live, mode: 'recent' as const }, '等待对局开始…'],
  ['?view=stash', { ...live, stash_available: false }, '等待背包数据…'],
  ['?view=stash&lang=en', { ...live, stash_cards: [] }, 'Empty stash']
] satisfies [string, OverlayState, string][])(
  'displays the correct waiting or empty message for case %#',
  async (search, state, message) => {
    await render(search, state);
    expect(container.textContent).toBe(message);
  }
);

async function tick() {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(350);
  });
}

it('revalidates every 350ms, keeps the frame on 304 and transient errors, and aborts on unmount', async () => {
  await render();
  const tile = container.querySelector('.bpp-card');
  fetchState
    .mockResolvedValueOnce(new Response(null, { status: 304 }))
    .mockRejectedValueOnce(new Error('restart'))
    .mockResolvedValueOnce(new Response(null, { status: 503 }))
    .mockResolvedValueOnce(response({ ...live, mode: 'idle', run: null }));
  for (let i = 0; i < 3; i += 1) {
    await tick();
    expect(fetchState).toHaveBeenLastCalledWith(
      expect.objectContaining({ headers: { 'If-None-Match': '"first"' } })
    );
    expect(container.querySelector('.bpp-card')).toBe(tile);
  }
  await tick();
  expect(container.textContent).toBe('等待对局开始…');
  const signal = fetchState.mock.calls[0][0].signal;
  await act(async () => root.render(null));
  expect(signal?.aborted).toBe(true);
  await tick();
  expect(fetchState).toHaveBeenCalledTimes(5);
});
