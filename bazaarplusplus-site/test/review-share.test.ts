import { act, createElement, type FunctionComponent } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { CardCatalog } from '@bazaarplusplus/ui/game';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  test,
  vi
} from 'vite-plus/test';

import { createSpaLocation } from '../src/app/router';
import { getSiteCopy } from '../src/content/site-copy';
import { RunReviewView } from '../src/features/runs/RunReview';
import { shareCardModel } from '../src/features/runs/ReviewShareModal';
import SharedReviewPage from '../src/features/runs/SharedReviewPage';
import {
  SHARE_CARD_HEIGHT,
  SHARE_CARD_WIDTH,
  drawReviewShareCard
} from '../src/features/runs/review-share-card';
import { decodeRunReview } from '../src/features/runs/run-review';
import {
  REVIEW_CRAB_ID,
  REVIEW_RUN_ID,
  SHARE_ID,
  sampleRunReview,
  sampleSharedReview
} from './fixtures/run-review';

const render = vi.hoisted(() => ({
  card: vi.fn(async () => new Blob(['png'], { type: 'image/png' }))
}));
vi.mock('../src/features/runs/review-share-card', async (importOriginal) => ({
  ...(await importOriginal<object>()),
  renderReviewShareCard: render.card
}));

const Catalog = CardCatalog as FunctionComponent<{
  source: { base: string; revision: string };
  locale: 'zh' | 'en';
}>;

const sample = () => decodeRunReview(sampleRunReview());
const names = (id: string) => (id === REVIEW_CRAB_ID ? 'Coconut Crab' : null);

/** A 2D context that records every call and every property it is given. */
/** Lets lazy chunks, queries and the card render finish. */
async function settle(rounds = 10) {
  if (rounds === 0) return;
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
  });
  await settle(rounds - 1);
}

function recordingContext() {
  const calls: Array<[string, unknown[]]> = [];
  const gradient = { addColorStop: () => undefined };
  const state: Record<string, unknown> = {};
  const ctx = new Proxy(state, {
    get(_, key: string) {
      if (key in state) return state[key];
      if (key === 'measureText') {
        return (text: string) => ({ width: text.length * 12 });
      }
      if (key === 'createLinearGradient' || key === 'createRadialGradient') {
        return () => gradient;
      }
      return (...args: unknown[]) => {
        calls.push([key, args]);
      };
    },
    set(_, key: string, value) {
      state[key] = value;
      return true;
    }
  });
  return { ctx: ctx as unknown as CanvasRenderingContext2D, calls };
}

describe('share card', () => {
  test('the model prints the Run, the rates, the moments and the link', () => {
    const model = shareCardModel({
      review: sample(),
      source: { hero: 'Jules', wins: 10, losses: 2, days: 12 },
      locale: 'zh',
      names,
      shareId: SHARE_ID,
      origin: 'https://bazaarplusplus.com'
    });
    const copy = getSiteCopy('zh').account.review;
    expect(model).toMatchObject({
      record: '10 胜 2 负 · 第 12 天',
      titleId: 'god_hand_master',
      titleName: copy.titles.god_hand_master.name,
      matchLabel: 'AI 一选吻合',
      score: '2 / 5',
      detail: '40% · 前二 100%',
      curveHeading: '十胜概率走势',
      curve: null,
      shareUrl: `https://bazaarplusplus.com/r/${SHARE_ID}`,
      shareUrlText: `bazaarplusplus.com/r/${SHARE_ID}`,
      shareIdText: `ID: ${SHARE_ID}`
    });
    expect(model.aiFirstLabel).toBe('AI 一选');
    expect(model.moments).toEqual([
      {
        when: '第 3 天 · 第 2 小时',
        winRateDelta: null,
        winRateTone: null,
        tag: 'brilliant',
        tagLabel: copy.tags.brilliant,
        name: '遭遇',
        pickedArt: null,
        altOptions: [{ name: '遭遇', art: null, aiFirst: true, winRate: null }]
      },
      {
        when: '第 1 天 · 第 1 小时',
        winRateDelta: null,
        winRateTone: null,
        tag: 'masterstroke',
        tagLabel: copy.tags.masterstroke,
        name: '开局',
        pickedArt: null,
        altOptions: [
          { name: '开局', art: null, aiFirst: false, winRate: null },
          { name: '开局', art: null, aiFirst: false, winRate: null }
        ]
      }
    ]);
    expect(JSON.stringify(model)).not.toMatch(/\bmodel\b|\bbot\b|模型|机器人/i);
  });

  test('without a share id the card has no link, and English keeps its own query', () => {
    const base = {
      review: sample(),
      source: { hero: null, wins: null, losses: null, days: null },
      names,
      origin: 'https://bazaarplusplus.com'
    };
    expect(
      shareCardModel({ ...base, locale: 'zh', shareId: null })
    ).toMatchObject({
      hero: '—',
      record: null,
      shareUrl: null,
      shareIdText: null
    });
    expect(
      shareCardModel({ ...base, locale: 'en', shareId: SHARE_ID }).shareUrl
    ).toBe(`https://bazaarplusplus.com/r/${SHARE_ID}?lang=en`);
  });

  test('draws every section and a QR code on a 1080 × 1350 canvas', () => {
    const model = shareCardModel({
      review: sample(),
      source: { hero: 'Jules', wins: 10, losses: 2, days: 12 },
      locale: 'zh',
      names,
      shareId: SHARE_ID,
      origin: 'https://bazaarplusplus.com'
    });
    const { ctx, calls } = recordingContext();
    drawReviewShareCard(ctx, model, {
      brand: null,
      title: null,
      badges: new Map()
    });
    expect([SHARE_CARD_WIDTH, SHARE_CARD_HEIGHT]).toEqual([1080, 1350]);
    const texts = calls
      .filter(([name]) => name === 'fillText')
      .map(([, [text]]) => text);
    for (const text of [
      'AI 一选吻合',
      '2 / 5',
      '40% · 前二 100%',
      `ID: ${SHARE_ID}`,
      `bazaarplusplus.com/r/${SHARE_ID}`,
      'BazaarPlusPlus',
      '第 3 天 · 第 2 小时'
    ]) {
      expect(texts).toContain(text);
    }
    // A version-3 code has 29 × 29 modules, about half of them dark.
    const modules = calls.filter(
      ([name, args]) =>
        name === 'fillRect' && args[2] === args[3] && Number(args[2]) < 10
    );
    expect(modules.length).toBeGreaterThan(200);
    expect(calls.some(([name]) => name === 'drawImage')).toBe(false);
  });

  test('a moment that moved the ten-win chance prints a labelled pill and the curve', () => {
    const base = sampleRunReview();
    const review = decodeRunReview({
      ...base,
      c: base.c.map((choice, i) =>
        i === 4
          ? Object.assign({}, choice, { wr: 29, dw: 29 })
          : i === 0
            ? Object.assign({}, choice, { wr: 42, dw: -13 })
            : choice
      )
    });
    const model = shareCardModel({
      review,
      source: { hero: 'Jules', wins: 10, losses: 2, days: 12 },
      locale: 'zh',
      names,
      shareId: SHARE_ID,
      origin: 'https://bazaarplusplus.com'
    });
    expect(
      model.moments.map(({ winRateDelta, winRateTone }) => [
        winRateDelta,
        winRateTone
      ])
    ).toEqual([
      ['十胜 +29%', 'up'],
      ['十胜 -13%', 'down']
    ]);
    // Two hours carry a chance: one line from day 1 to the outcome at 10 wins.
    expect(model.curve).toMatchObject({
      days: [
        { slot: 0, label: '第 1 天' },
        { slot: 2, label: '第 3 天' }
      ],
      summary: '最高 58% · 最终 100%'
    });
    expect(model.curve?.marks.map(({ tag }) => tag)).toEqual([
      'masterstroke',
      'brilliant'
    ]);
    const { ctx, calls } = recordingContext();
    drawReviewShareCard(ctx, model, {
      brand: null,
      title: null,
      badges: new Map()
    });
    const texts = calls
      .filter(([name]) => name === 'fillText')
      .map(([, [text]]) => text);
    expect(texts).toContain('十胜 +29%');
    expect(texts).toContain('十胜 -13%');
    expect(texts).toContain('十胜概率走势');
    expect(texts).toContain('最高 58% · 最终 100%');
    expect(texts).toContain('第 3 天');
    expect(calls.some(([name]) => name === 'setLineDash')).toBe(true);
  });

  test('draws the icons it has and the too-few label as text', () => {
    const model = shareCardModel({
      review: decodeRunReview(sampleRunReview({ s: null })),
      source: { hero: 'Jules', wins: 3, losses: 3, days: 4 },
      locale: 'en',
      names,
      shareId: null,
      origin: 'https://bazaarplusplus.com'
    });
    expect(model).toMatchObject({
      score: 'Too few choices',
      scoreMissing: true
    });
    const { ctx, calls } = recordingContext();
    const image = {} as CanvasImageSource;
    drawReviewShareCard(ctx, model, {
      brand: image,
      heroPortrait: image,
      title: image,
      badges: new Map([['comeback_king', image]])
    });
    expect(calls.filter(([name]) => name === 'drawImage')).toHaveLength(4);
    const texts = calls
      .filter(([name]) => name === 'fillText')
      .map(([, [text]]) => text);
    expect(texts).toContain('Too few choices');
    expect(texts).not.toContain('S');
  });
});

function stubApi(share: () => Response) {
  const fetch = vi.fn(async (url: string, init?: RequestInit) => {
    if (url.endsWith('/index.json')) {
      return Response.json({
        version: 4,
        cards: {},
        heroes: {},
        icons: {},
        names: {},
        text: {}
      });
    }
    if (url.startsWith('/api/runs/') && init?.method === 'POST') return share();
    if (url === `/api/reviews/shared/${SHARE_ID}`) {
      return Response.json(sampleSharedReview());
    }
    return Response.json({ error: { code: 'not_found' } }, { status: 404 });
  });
  vi.stubGlobal('fetch', fetch);
  return fetch;
}

describe('share dialog and shared page', () => {
  let container: HTMLDivElement;
  let root: Root;
  let client: QueryClient;
  const writeText = vi.fn(async () => undefined);

  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
    HTMLDialogElement.prototype.showModal ??= function (
      this: HTMLDialogElement
    ) {
      this.setAttribute('open', '');
    };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) {
      this.removeAttribute('open');
    };
    URL.createObjectURL = vi.fn(() => 'blob:card');
    URL.revokeObjectURL = vi.fn();
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText }
    });
    render.card.mockClear();
    writeText.mockClear();
    client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    container = document.createElement('div');
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(async () => {
    await act(async () => root.unmount());
    container.remove();
    vi.unstubAllGlobals();
    window.history.replaceState({}, '', '/');
  });

  async function openShare(share: () => Response) {
    const fetch = stubApi(share);
    await act(async () =>
      root.render(
        createElement(
          QueryClientProvider,
          { client },
          createElement(
            Catalog,
            { source: { base: '/catalog/', revision: 'test' }, locale: 'en' },
            createElement(RunReviewView, {
              review: sample(),
              locale: 'en',
              share: {
                hero: 'Jules',
                wins: 10,
                losses: 2,
                days: 3,
                runId: REVIEW_RUN_ID
              }
            })
          )
        )
      )
    );
    await act(async () =>
      (
        [...container.querySelectorAll('.bpp-review-actions button')].at(
          -1
        ) as HTMLElement
      ).click()
    );
    await settle();
    return fetch;
  }

  const button = (name: string) =>
    [...container.querySelectorAll('dialog button, dialog a')].find(
      (node) => node.textContent === name
    ) as HTMLElement | undefined;

  test('on the Run page the dialog mints the share id once and offers the card', async () => {
    const fetch = await openShare(() =>
      Response.json({ shareId: SHARE_ID, expiresAtMs: 1 })
    );
    const copy = getSiteCopy('en').account.review.share;
    const posts = fetch.mock.calls.filter(
      ([, init]) => init?.method === 'POST'
    );
    expect(posts.map(([url]) => url)).toEqual([
      `/api/runs/${REVIEW_RUN_ID}/review/share`
    ]);
    expect(render.card).toHaveBeenCalledTimes(1);
    expect(container.querySelector('dialog img')?.getAttribute('src')).toBe(
      'blob:card'
    );
    expect(button(copy.savePng)?.getAttribute('download')).toBe(
      `bpp-review-${SHARE_ID}.png`
    );
    expect(container.querySelector('dialog')?.textContent).toContain(
      `ID: ${SHARE_ID}`
    );

    await act(async () => button(copy.copyLink)?.click());
    expect(writeText).toHaveBeenLastCalledWith(
      `https://bazaarplusplus.com/r/${SHARE_ID}?lang=en`
    );
    expect(button(copy.copied)).toBeDefined();
    await act(async () => button(copy.copyId)?.click());
    expect(writeText).toHaveBeenLastCalledWith(SHARE_ID);

    // Without ClipboardItem the dialog says so instead of failing silently.
    await act(async () => button(copy.copyImage)?.click());
    expect(container.querySelector('dialog [role="status"]')?.textContent).toBe(
      copy.imageUnsupported
    );

    const dialog = container.querySelector('dialog') as HTMLDialogElement;
    await act(async () =>
      dialog.dispatchEvent(new Event('cancel', { cancelable: true }))
    );
    expect(container.querySelector('dialog')).toBeNull();
  });

  test('a failed mint still draws and saves the card, without a link', async () => {
    await openShare(() =>
      Response.json({ error: { code: 'storage_unavailable' } }, { status: 503 })
    );
    const copy = getSiteCopy('en').account.review.share;
    expect(container.querySelector('dialog')?.textContent).toContain(
      copy.linkError
    );
    expect(render.card).toHaveBeenCalledTimes(1);
    expect(button(copy.savePng)?.getAttribute('download')).toBe(
      'bpp-review-card.png'
    );
    expect(button(copy.copyLink)).toBeUndefined();
    expect(button(copy.copyId)).toBeUndefined();
  });

  async function showSharedPage(path: string) {
    window.history.replaceState({}, '', path);
    const location = createSpaLocation().current();
    await act(async () =>
      root.render(
        createElement(
          QueryClientProvider,
          { client },
          createElement(SharedReviewPage, { location })
        )
      )
    );
    await settle();
  }

  test('a shared review shows without sign-in', async () => {
    const fetch = stubApi(() => Response.json({}));
    await showSharedPage(`/r/${SHARE_ID}`);
    const copy = getSiteCopy('zh').account.review;
    expect(fetch.mock.calls.map(([url]) => url)).toContain(
      `/api/reviews/shared/${SHARE_ID}`
    );
    expect(fetch.mock.calls.map(([url]) => url)).not.toContain('/api/me');
    expect(container.querySelector('h1')?.textContent).toBe('朱尔斯');
    expect(container.textContent).toContain('10 胜 2 负');
    expect(container.textContent).toContain('第 12 天');
    expect(container.textContent).toContain(`ID: ${SHARE_ID}`);
    expect(container.textContent).toContain(copy.share.open);
    expect(container.textContent).toContain('40% · 前二 100%');
  });

  test('an unknown or expired share id says so', async () => {
    stubApi(() => Response.json({}));
    await showSharedPage('/r/Missing0001');
    expect(container.textContent).toContain(
      getSiteCopy('zh').account.review.shared.notFound
    );
    expect(container.querySelector('.bpp-review')).toBeNull();
  });
});
