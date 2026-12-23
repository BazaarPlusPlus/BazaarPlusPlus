import { act, createElement, type FunctionComponent } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { CardCatalog } from '@bazaarplusplus/ui/game';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  test,
  vi
} from 'vite-plus/test';

import { getSiteCopy } from '../src/content/site-copy';
import {
  REVIEW_CRAB_ID,
  REVIEW_RUN_ID,
  REVIEW_UNKNOWN_ID,
  SHARE_ID,
  sampleRunReview,
  sampleSharedReview
} from './fixtures/run-review';
import {
  AccountHttpError,
  createRunReviewShare,
  fetchSharedRunReview,
  loadReviewAchievements,
  loadRunReview
} from '../src/features/account/account-api';
import { RunReviewView } from '../src/features/runs/RunReview';
import { ReviewIcon } from '../src/features/runs/ReviewIcon';
import { ReviewCatalogContent } from '../src/features/runs/ReviewCatalog';
import {
  dayChoices,
  decodeRunReview,
  highlightChoices,
  highlightJump,
  isSecondPick,
  isTopTie,
  lastReviewDay,
  decodeSharedReviewMeta,
  matchHeadline,
  offerMark,
  REVIEW_FILTERS,
  reviewDays,
  selectedDay,
  signedPercent,
  winRateAfter,
  winRateCurve,
  winRateSwing
} from '../src/features/runs/run-review';
import {
  ACHIEVEMENT_TOTAL,
  displayRunBadges,
  earnedAchievements,
  REVIEW_BADGE_RARITY,
  REVIEW_BADGES,
  REVIEW_TAGS,
  REVIEW_TITLES
} from '../src/features/runs/review-ids';

const RUN_ID = REVIEW_RUN_ID;
const CRAB = REVIEW_CRAB_ID;
const UNKNOWN = REVIEW_UNKNOWN_ID;
const payload = sampleRunReview;

const review = () => decodeRunReview(payload());
const indices = (day: number, filter: (typeof REVIEW_FILTERS)[number]) =>
  dayChoices(review(), day, filter).map(({ index }) => index);

async function click(element: Element | null | undefined) {
  expect(element).toBeTruthy();
  await act(async () => (element as HTMLElement).click());
}

/** `createElement` takes the children as arguments; the component's own type requires the prop. */
const Catalog = CardCatalog as FunctionComponent<{
  source: { base: string; revision: string };
  locale: 'zh' | 'en';
}>;

afterEach(() => vi.unstubAllGlobals());

describe('loadRunReview', () => {
  const signal = new AbortController().signal;

  test('returns the review body of a 200', async () => {
    const fetch = vi.fn(async () => Response.json(payload()));
    vi.stubGlobal('fetch', fetch);
    expect(await loadRunReview(RUN_ID, signal)).toEqual(payload());
    expect(fetch.mock.calls[0]).toEqual([
      `/api/runs/${RUN_ID}/review`,
      { credentials: 'same-origin', signal, cache: 'no-store' }
    ]);
  });

  test('a 404 means the Run has no review', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () =>
        Response.json({ error: { code: 'not_found' } }, { status: 404 })
      )
    );
    expect(await loadRunReview(RUN_ID, signal)).toBeNull();
  });

  test.each([401, 500, 503])('a %s stays an error', async (status) => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => Response.json({ error: { code: 'x' } }, { status }))
    );
    await expect(loadRunReview(RUN_ID, signal)).rejects.toBeInstanceOf(
      AccountHttpError
    );
  });
});

describe('displayRunBadges', () => {
  test('the badge list runs from the rarest tier down', () => {
    const tiers = ['legendary', 'epic', 'rare', 'style'];
    const order = REVIEW_BADGES.map((id) =>
      tiers.indexOf(REVIEW_BADGE_RARITY[id])
    );
    expect(order).toEqual([...order].sort((a, b) => a - b));
  });

  test('drops unknown ids, sorts rarest first and shows at most four', () => {
    expect(
      displayRunBadges([
        'gold_hoarder',
        'future_badge',
        'giant_slayer',
        'expeditioner',
        'flawless_sovereign',
        'iron_head',
        'contrarian_ace'
      ])
    ).toEqual([
      'flawless_sovereign',
      'contrarian_ace',
      'giant_slayer',
      'iron_head'
    ]);
  });

  test('a buzzer beater hides the comeback and overtime badges it implies', () => {
    expect(
      displayRunBadges([
        'marathon_veteran',
        'comeback_king',
        'xp_maniac',
        'buzzer_beater'
      ])
    ).toEqual(['buzzer_beater', 'xp_maniac']);
    expect(displayRunBadges(['marathon_veteran', 'comeback_king'])).toEqual([
      'comeback_king',
      'marathon_veteran'
    ]);
  });
});

describe('review copy', () => {
  const copies = (['zh', 'en'] as const).map(
    (locale) => [locale, getSiteCopy(locale).account.review] as const
  );

  test('the id lists hold every title, badge and moment tag', () => {
    expect(REVIEW_TITLES).toHaveLength(6);
    expect(REVIEW_BADGES).toHaveLength(15);
    expect(REVIEW_TAGS).toHaveLength(6);
    for (const ids of [REVIEW_TITLES, REVIEW_BADGES, REVIEW_TAGS]) {
      expect(new Set(ids).size).toBe(ids.length);
    }
  });

  test.each(copies)('%s names and describes every id', (_, copy) => {
    expect(Object.keys(copy.titles).sort()).toEqual([...REVIEW_TITLES].sort());
    expect(Object.keys(copy.badges).sort()).toEqual([...REVIEW_BADGES].sort());
    expect(Object.keys(copy.tags).sort()).toEqual([...REVIEW_TAGS].sort());
    expect(Object.keys(copy.filters).sort()).toEqual(
      [...REVIEW_FILTERS].sort()
    );
    for (const { name, description } of [
      ...Object.values(copy.titles),
      ...Object.values(copy.badges)
    ]) {
      expect(name.trim()).not.toBe('');
      expect(description.trim()).not.toBe('');
    }
    for (const label of Object.values(copy.tags)) {
      expect(label.trim()).not.toBe('');
    }
  });

  test('no two ids share a name within a locale', () => {
    for (const [, copy] of copies) {
      const names = [
        ...Object.values(copy.titles),
        ...Object.values(copy.badges)
      ].map(({ name }) => name);
      expect(new Set(names).size).toBe(names.length);
      const tags = Object.values(copy.tags);
      expect(new Set(tags).size).toBe(tags.length);
    }
  });
});

describe('decodeRunReview', () => {
  test('reads the summary and each choice', () => {
    const decoded = review();
    expect(decoded).toMatchObject({
      score: 83,
      title: 'god_hand_master',
      badges: ['comeback_king', 'giant_slayer'],
      scoredChoices: 5,
      highlights: [4, 0],
      top1Hits: 2,
      top2Hits: 5
    });
    expect(decoded.choices[1]).toEqual({
      index: 1,
      day: 1,
      hour: 3,
      kind: 'monster',
      scorable: true,
      picked: 1,
      recommended: 0,
      offers: [
        { templateId: CRAB, band: 'top', winRate: 90, rank: 1 },
        { templateId: UNKNOWN, band: 'bold', winRate: 50, rank: 2 }
      ],
      tag: 'giant_slay',
      risky: true,
      pveWon: true,
      winRateBefore: null,
      winRateDelta: null
    });
  });

  test('numbers the hour as the Run replay does: the encounter the choice opens', () => {
    expect(review().choices.map(({ day, hour }) => [day, hour])).toEqual([
      [1, 1],
      [1, 3],
      [1, 6],
      [2, 2],
      [3, 2],
      [3, 3]
    ]);
  });

  test('a review with too few choices has no score or title', () => {
    const decoded = decodeRunReview(
      payload({ s: null, title: null, badges: [], hl: [] })
    );
    expect(decoded).toMatchObject({
      score: null,
      title: null,
      badges: [],
      highlights: []
    });
  });

  test('keeps every badge and ids it does not know', () => {
    const decoded = decodeRunReview(
      payload({
        title: 'future_title',
        badges: ['a', 'b', 'c', 'd', 'e', 7]
      })
    );
    expect(decoded.title).toBe('future_title');
    expect(decoded.badges).toEqual(['a', 'b', 'c', 'd', 'e']);
  });

  test('a malformed choice is dropped without shifting the key moments', () => {
    const raw = payload();
    const decoded = decodeRunReview({
      ...raw,
      hl: [4, 0, 2, 99, -1, 'x'],
      c: raw.c.map((entry, index) => (index === 2 ? { d: 'day' } : entry))
    });
    expect(decoded.choices.map(({ index }) => index)).toEqual([0, 1, 3, 4, 5]);
    expect(decoded.highlights).toEqual([4, 0]);
    expect(highlightChoices(decoded).map(({ tag }) => tag)).toEqual([
      'brilliant',
      'masterstroke'
    ]);
  });

  test('an offer without a template drops the marks, never points at another offer', () => {
    const raw = payload();
    const decoded = decodeRunReview({
      ...raw,
      c: [{ ...raw.c[1], o: [[null, 'top', 90, 1], raw.c[1].o[1]] }]
    });
    expect(decoded.choices[0]).toMatchObject({
      picked: null,
      recommended: null,
      offers: [{ templateId: UNKNOWN }]
    });
  });

  test('an out-of-range pick is no pick', () => {
    const raw = payload();
    const decoded = decodeRunReview({
      ...raw,
      c: [{ ...raw.c[0], p: 3, r: null }]
    });
    expect(decoded.choices[0]).toMatchObject({
      picked: null,
      recommended: null
    });
  });

  test.each([null, [], 'review', { c: 'none' }])('rejects %j', (value) => {
    expect(() => decodeRunReview(value)).toThrow('Invalid Run review');
  });
});

describe('day and filter selection', () => {
  test('every filter lists its days and marks those with a key moment', () => {
    expect(reviewDays(review(), 'all')).toEqual([
      { day: 1, highlighted: true },
      { day: 2, highlighted: false },
      { day: 3, highlighted: true }
    ]);
    expect(reviewDays(review(), 'highlights')).toEqual([
      { day: 1, highlighted: true },
      { day: 3, highlighted: true }
    ]);
    expect(reviewDays(review(), 'pve')).toEqual([
      { day: 1, highlighted: false },
      { day: 3, highlighted: false }
    ]);
  });

  test('a filter narrows the choices of the day', () => {
    expect(indices(1, 'all')).toEqual([0, 1, 2]);
    expect(indices(1, 'highlights')).toEqual([0]);
    expect(indices(1, 'pve')).toEqual([1]);
    expect(indices(2, 'pve')).toEqual([]);
    expect(indices(3, 'highlights')).toEqual([4]);
  });

  test('the selected day falls back to the first day the filter shows', () => {
    const days = reviewDays(review(), 'pve');
    expect(selectedDay(days, 3)).toBe(3);
    expect(selectedDay(days, 2)).toBe(1);
    expect(selectedDay(days, null)).toBe(1);
    expect(selectedDay([], 2)).toBeNull();
  });

  test('a key moment jump keeps a filter that shows it and clears one that hides it', () => {
    expect(highlightJump(review(), 4, 'all')).toEqual({
      day: 3,
      filter: 'all'
    });
    expect(highlightJump(review(), 4, 'highlights')).toEqual({
      day: 3,
      filter: 'highlights'
    });
    expect(highlightJump(review(), 4, 'pve')).toEqual({
      day: 3,
      filter: 'all'
    });
    expect(highlightJump(review(), 99, 'all')).toBeNull();
  });
});

describe('the review on the page', () => {
  let container: HTMLDivElement;
  let root: Root;

  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
    // The catalog names one template; every other card file is missing.
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) =>
        url.endsWith('/index.json')
          ? Response.json({
              version: 4,
              cards: {},
              heroes: {},
              icons: {},
              names: { [CRAB]: 'Coconut Crab' },
              encounterSteps: ['start-a'],
              encounters: { en: 'encounters-en-11111111111111111111.json' },
              text: {}
            })
          : url.includes('encounters-en-')
            ? Response.json({
                version: 1,
                encounters: {
                  event: {
                    kind: 'event',
                    title: 'Event',
                    options: [{ id: 'start-b', title: 'Reward' }]
                  }
                }
              })
            : new Response(null, { status: 404 })
      )
    );
    container = document.createElement('div');
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(async () => {
    await act(async () => root.unmount());
    container.remove();
  });

  async function render(value: unknown, locale: 'zh' | 'en' = 'zh') {
    await act(async () =>
      root.render(
        createElement(
          Catalog,
          { source: { base: '/catalog/', revision: 'test' }, locale },
          createElement(RunReviewView, {
            review: decodeRunReview(value),
            locale
          })
        )
      )
    );
  }

  const texts = (selector: string) =>
    [...container.querySelectorAll(selector)].map((node) =>
      node.textContent?.trim()
    );
  const pressedDay = () =>
    container.querySelector('.bpp-review-days [aria-pressed="true"]')
      ?.textContent;
  const checkedFilter = () =>
    container.querySelector<HTMLInputElement>('.bpp-segmented-input:checked')
      ?.value;

  test('shows the title, match headline and badges', async () => {
    await render(payload());
    const copy = getSiteCopy('zh').account.review;
    expect(container.textContent).toContain(copy.titles.god_hand_master.name);
    expect(texts('.bpp-review-score > span').slice(0, 3)).toEqual([
      'AI 一选吻合',
      '2 / 5',
      '40% · 前二 100%'
    ]);
    expect(texts('.bpp-review-badge')).toEqual([
      copy.badges.comeback_king.name,
      copy.badges.giant_slayer.name
    ]);
  });

  test('a badge explains how it is earned when pressed', async () => {
    await render(payload());
    const copy = getSiteCopy('zh').account.review;
    const badge = container.querySelector('.bpp-review-badge');
    expect(badge?.getAttribute('title')).toBe(
      copy.badges.comeback_king.description
    );
    expect(container.textContent).not.toContain(
      copy.badges.comeback_king.description
    );
    await click(badge);
    expect(badge?.getAttribute('aria-expanded')).toBe('true');
    expect(container.textContent).toContain(
      copy.badges.comeback_king.description
    );
  });

  test('marks the pick and the recommendation, once when they are the same', async () => {
    await render(payload(), 'en');
    const copy = getSiteCopy('en').account.review;
    const [start, monster] = [
      ...container.querySelectorAll('.bpp-review-choice')
    ];
    expect(
      [...start.querySelectorAll('.bpp-review-offer')].map((offer) =>
        offer.getAttribute('data-mark')
      )
    ).toEqual(['matched', 'second', null]);
    expect(markLabels(start)).toEqual([copy.matched, copy.second]);
    expect(markLabels(monster)).toEqual([copy.recommended, copy.matchedSecond]);
    expect(monster.textContent).toContain('About 90% to win');
    expect(monster.textContent).toContain(copy.risky);
    expect(monster.textContent).toContain(copy.tags.giant_slay);
  });

  test('puts the fight result on the picked monster and leaves a PvP hour bare', async () => {
    await render(payload(), 'en');
    const [, monster, pvp] = [
      ...container.querySelectorAll('.bpp-review-choice')
    ];
    const offers = [...monster.querySelectorAll('.bpp-review-offer')];
    expect(offers.map((offer) => offer.getAttribute('data-mark'))).toEqual([
      'recommended',
      'matchedSecond'
    ]);
    expect(offers[0].textContent).not.toContain('Win');
    expect(offers[1].textContent).toContain('Win');
    expect(pvp.querySelector('.bpp-review-offer')).toBeNull();
    expect(pvp.hasAttribute('data-quiet')).toBe(true);
  });

  test('a day pill clears the jumped-to hour', async () => {
    await render(payload());
    await click(container.querySelectorAll('.bpp-review-moment')[0]);
    expect(
      container.querySelector('.bpp-review-choice[data-active]')
    ).not.toBeNull();
    await click(container.querySelectorAll('.bpp-review-days button')[0]);
    expect(
      container.querySelector('.bpp-review-choice[data-active]')
    ).toBeNull();
  });

  test('shows indexed and legacy step offers as rewards without changing monster frames', async () => {
    await render(payload(), 'en');
    const [start, monster] = container.querySelectorAll('.bpp-review-choice');
    expect(start.querySelectorAll('.bpp-reward-art')).toHaveLength(2);
    expect(start.querySelectorAll('.bpp-encounter-scene')).toHaveLength(1);
    expect(monster.querySelectorAll('.bpp-encounter-scene')).toHaveLength(2);
  });

  test('names an encounter from the catalog and falls back to a short id', async () => {
    await render(payload(), 'en');
    const monster = container.querySelectorAll('.bpp-review-choice')[1];
    expect(texts('.bpp-review-choice:nth-child(2) strong')).toEqual([
      'Coconut Crab',
      UNKNOWN.slice(0, 8)
    ]);
    expect(monster.textContent).not.toContain(UNKNOWN);
  });

  test('a key moment switches to its day and focuses its hour', async () => {
    await render(payload());
    expect(pressedDay()).toBe('第 1 天');
    const moments = container.querySelectorAll('.bpp-review-moment');
    expect(moments).toHaveLength(2);
    expect(moments[0].textContent).toContain('第 3 天 · 第 2 小时');
    await click(moments[0]);
    expect(pressedDay()).toBe('第 3 天');
    const target = container.querySelector('.bpp-review-choice[data-active]');
    expect(target?.textContent).toContain('第 2 小时');
    expect(document.activeElement).toBe(target);
  });

  test('a key moment clears a filter that hides it', async () => {
    await render(payload());
    await click(container.querySelector('.bpp-segmented-input[value="pve"]'));
    expect(checkedFilter()).toBe('pve');
    expect(texts('.bpp-review-days button')).toEqual(['第 1 天', '第 3 天']);
    expect(container.querySelectorAll('.bpp-review-choice')).toHaveLength(1);
    await click(container.querySelectorAll('.bpp-review-moment')[0]);
    expect(checkedFilter()).toBe('all');
    expect(pressedDay()).toBe('第 3 天');
    expect(document.activeElement).toBe(
      container.querySelector('.bpp-review-choice[data-active]')
    );
  });

  test('the day pills and the filter narrow the hours shown', async () => {
    await render(payload());
    expect(container.querySelectorAll('.bpp-review-choice')).toHaveLength(3);
    await click(container.querySelectorAll('.bpp-review-days button')[1]);
    expect(container.querySelectorAll('.bpp-review-choice')).toHaveLength(1);
    await click(
      container.querySelector('.bpp-segmented-input[value="highlights"]')
    );
    // Day 2 has no key moment, so the first day that has one is shown.
    expect(pressedDay()).toBe('第 1 天');
    expect(container.querySelectorAll('.bpp-review-choice')).toHaveLength(1);
  });

  test('a review with too few choices and unknown ids still renders', async () => {
    await render(
      payload({
        s: null,
        title: 'future_title',
        badges: ['future_badge'],
        hl: [],
        c: [
          {
            ...payload().c[0],
            tag: 'future_tag',
            o: [['start-a', 'future_band', null, 1]]
          }
        ]
      })
    );
    const copy = getSiteCopy('zh').account.review;
    expect(container.textContent).toContain(copy.tooFew);
    expect(container.textContent).toContain(copy.heading);
    expect(container.querySelector('.bpp-review-badge')).toBeNull();
    expect(container.querySelector('.bpp-review-moment')).toBeNull();
    expect(container.textContent).not.toContain('future_');
    expect(container.querySelectorAll('.bpp-review-choice')).toHaveLength(1);
  });

  test('a review without choices shows only the overview', async () => {
    await render(payload({ c: [], hl: [] }));
    expect(container.querySelector('.bpp-review-overview')).not.toBeNull();
    expect(container.querySelector('.bpp-review-days')).toBeNull();
  });
});

const markLabels = (row: Element) =>
  [...row.querySelectorAll('.bpp-review-mark')].map((mark) => mark.textContent);

const offerMarks = (row: Element) =>
  [...row.querySelectorAll('.bpp-review-offer')].map((offer) => [
    offer.getAttribute('data-mark'),
    offer.querySelector('.bpp-review-mark')?.textContent ?? null
  ]);

describe('offer ranks', () => {
  test('an offer carries rank 1, 2 or null', () => {
    expect(review().choices[3].offers.map(({ rank }) => rank)).toEqual([
      1,
      null,
      2
    ]);
    const malformed = decodeRunReview(
      sampleRunReview({
        c: [
          {
            ...payload().c[0],
            o: [
              ['a', 'top', null, 0],
              ['b', 'alt', null, 'x'],
              ['c', 'bold', null, 3]
            ]
          }
        ]
      })
    );
    expect(malformed.choices[0].offers.map(({ rank }) => rank)).toEqual([
      null,
      null,
      null
    ]);
  });

  test('the headline shows the producer t1 over n with the 1st and top-2 rates', () => {
    expect(matchHeadline(review())).toEqual({
      value: '2 / 5',
      rates: { top1: 40, top2: 100 }
    });
    expect(
      matchHeadline(decodeRunReview(sampleRunReview({ t1: 9, t2: 9 })))
    ).toEqual({ value: '5 / 5', rates: { top1: 100, top2: 100 } });
  });

  test('too few choices give no headline', () => {
    expect(matchHeadline(decodeRunReview(sampleRunReview({ s: null })))).toBe(
      null
    );
    expect(matchHeadline(decodeRunReview(sampleRunReview({ n: 0 })))).toBe(
      null
    );
  });

  test('the 2nd pick is marked on any line: the ranks show an order', () => {
    const [start, monster, , shop, event, lastMonster] = review().choices;
    expect([0, 1, 2].map((i) => offerMark(start, i))).toEqual([
      'matched',
      'second',
      null
    ]);
    // A bold 2nd pick is still the 2nd pick.
    expect(isSecondPick(monster, 1)).toBe(true);
    expect([0, 1].map((i) => offerMark(monster, i))).toEqual([
      'recommended',
      'matchedSecond'
    ]);
    expect([0, 1, 2].map((i) => offerMark(shop, i))).toEqual([
      'recommended',
      null,
      'matchedSecond'
    ]);
    // An unranked pick carries only the pick mark.
    expect(offerMark({ ...shop, picked: 1 }, 1)).toBe('picked');
    expect([0, 1].map((i) => offerMark(event, i))).toEqual([
      'recommended',
      'matchedSecond'
    ]);
    // Only a 2nd pick on the same top line as the 1st reads as a tie.
    expect(isTopTie(monster)).toBe(false);
    expect(isTopTie(shop)).toBe(false);
    expect(isTopTie(lastMonster)).toBe(true);
  });

  test('a choice that does not count marks no 2nd pick', () => {
    const decoded = decodeRunReview(
      sampleRunReview({ c: [{ ...sampleRunReview().c[0], ok: 0 }] })
    );
    expect(offerMark(decoded.choices[0], 1)).toBeNull();
  });

  test('the last review day and the shared Run facts', () => {
    expect(lastReviewDay(review())).toBe(3);
    expect(
      lastReviewDay(decodeRunReview(sampleRunReview({ c: [], hl: [] })))
    ).toBeNull();
    expect(decodeSharedReviewMeta(sampleSharedReview(), 'other')).toEqual({
      shareId: SHARE_ID,
      hero: 'Jules',
      wins: 10,
      losses: 2,
      prestige: 20,
      days: 12
    });
    expect(
      decodeSharedReviewMeta({ hero: '', wins: -1, days: 0 }, SHARE_ID)
    ).toEqual({
      shareId: SHARE_ID,
      hero: null,
      wins: null,
      losses: null,
      prestige: null,
      days: null
    });
  });
});

describe('review share API', () => {
  const signal = new AbortController().signal;

  test('minting posts to the Run and returns the share id', async () => {
    const fetch = vi.fn(async () =>
      Response.json({ shareId: SHARE_ID, expiresAtMs: 5 })
    );
    vi.stubGlobal('fetch', fetch);
    expect(await createRunReviewShare(RUN_ID)).toEqual({
      shareId: SHARE_ID,
      expiresAtMs: 5
    });
    expect(fetch.mock.calls[0]).toEqual([
      `/api/runs/${RUN_ID}/review/share`,
      { credentials: 'same-origin', method: 'POST' }
    ]);
  });

  test('minting fails on an error or a body without a share id', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () =>
        Response.json({ error: { code: 'not_found' } }, { status: 404 })
      )
    );
    await expect(createRunReviewShare(RUN_ID)).rejects.toBeInstanceOf(
      AccountHttpError
    );
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => Response.json({}))
    );
    await expect(createRunReviewShare(RUN_ID)).rejects.toBeInstanceOf(
      AccountHttpError
    );
  });

  test('a shared review loads without a session; a 404 means unknown or expired', async () => {
    const fetch = vi.fn(async () => Response.json(sampleSharedReview()));
    vi.stubGlobal('fetch', fetch);
    expect(await fetchSharedRunReview(SHARE_ID, signal)).toEqual(
      sampleSharedReview()
    );
    expect(fetch).toHaveBeenCalledWith(
      `/api/reviews/shared/${SHARE_ID}`,
      expect.objectContaining({ credentials: 'same-origin' })
    );
    vi.stubGlobal(
      'fetch',
      vi.fn(async () =>
        Response.json({ error: { code: 'not_found' } }, { status: 404 })
      )
    );
    expect(await fetchSharedRunReview(SHARE_ID, signal)).toBeNull();
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => Response.json({}, { status: 503 }))
    );
    await expect(fetchSharedRunReview(SHARE_ID, signal)).rejects.toBeInstanceOf(
      AccountHttpError
    );
  });
});

describe('the review headline and marks on the page', () => {
  let container: HTMLDivElement;
  let root: Root;

  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) =>
        url.endsWith('/index.json')
          ? Response.json({
              version: 4,
              cards: {},
              heroes: {},
              icons: {},
              names: {},
              text: {}
            })
          : new Response(null, { status: 404 })
      )
    );
    container = document.createElement('div');
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(async () => {
    await act(async () => root.unmount());
    container.remove();
  });

  const scoreTexts = () =>
    [...container.querySelectorAll('.bpp-review-score > span')].map((node) =>
      node.textContent?.trim()
    );

  async function render(
    value: unknown,
    locale: 'zh' | 'en' = 'zh',
    share = false
  ) {
    await act(async () =>
      root.render(
        createElement(
          Catalog,
          { source: { base: '/catalog/', revision: 'test' }, locale },
          createElement(RunReviewView, {
            review: decodeRunReview(value),
            locale,
            share: share
              ? {
                  hero: 'Jules',
                  wins: 10,
                  losses: 2,
                  days: 12,
                  shareId: SHARE_ID
                }
              : undefined
          })
        )
      )
    );
  }

  test('labels the 1st and the 2nd pick and one mark for a picked 2nd pick', async () => {
    await render(sampleRunReview());
    const copy = getSiteCopy('zh').account.review;
    const [start, monster] = [
      ...container.querySelectorAll('.bpp-review-choice')
    ];
    expect(offerMarks(start)).toEqual([
      ['matched', copy.matched],
      ['second', copy.second],
      [null, null]
    ]);
    expect(offerMarks(monster)).toEqual([
      ['recommended', copy.recommended],
      ['matchedSecond', copy.matchedSecond]
    ]);
    await click(container.querySelectorAll('.bpp-review-days button')[1]);
    const [shop] = [...container.querySelectorAll('.bpp-review-choice')];
    expect(offerMarks(shop)).toEqual([
      ['recommended', copy.recommended],
      [null, null],
      ['matchedSecond', copy.matchedSecond]
    ]);
  });

  test('a 2nd pick on the same top line carries the tie cue', async () => {
    await render(sampleRunReview());
    const copy = getSiteCopy('zh').account.review;
    await click(container.querySelectorAll('.bpp-review-days button')[2]);
    const last = [...container.querySelectorAll('.bpp-review-choice')].at(
      -1
    ) as Element;
    const second = last.querySelector('[data-mark="second"]');
    expect(second?.hasAttribute('data-tie')).toBe(true);
    expect(
      second?.querySelector('.bpp-review-mark')?.getAttribute('title')
    ).toBe(copy.tie);
  });

  test('the headline is a count of matched choices, not a rate', async () => {
    await render(sampleRunReview(), 'en');
    expect(scoreTexts().slice(0, 3)).toEqual([
      'AI 1st match',
      '2 / 5',
      '40% · Top 2 100%'
    ]);
    await render(sampleRunReview({ s: null }), 'en');
    expect(scoreTexts().slice(1, 3)).toEqual(['Too few choices', '5 choices']);
  });

  test('public copy never leaks internal model or bot terms', () => {
    for (const locale of ['zh', 'en'] as const) {
      const copy = getSiteCopy(locale).account.review;
      const text = JSON.stringify(copy);
      expect(text).not.toMatch(/\bmodel\b|\bbot\b|k9xxl|obs[78]|模型|机器人/i);
    }
  });

  test('the share action shows only with a share source', async () => {
    await render(sampleRunReview());
    const copy = getSiteCopy('zh').account.review;
    expect(container.textContent).not.toContain(copy.share.open);
    await render(sampleRunReview(), 'zh', true);
    expect(
      [...container.querySelectorAll('.bpp-review-actions button')].map(
        (button) => button.textContent
      )
    ).toEqual([copy.catalog.open, copy.share.open]);
  });

  test('the win-rate curve, the moment pills and the hourly readouts', async () => {
    await render(winRateReview());
    const copy = getSiteCopy('zh').account.review;
    const chart = container.querySelector('.bpp-winrate');
    expect(chart?.querySelector('h3')?.textContent).toBe(copy.winRateChart);
    expect(chart?.querySelector('.bpp-winrate-summary')?.textContent).toBe(
      '最高 100% · 最终 100%'
    );
    // One line through the Run, with a tick where days 2 and 3 start.
    expect(chart?.querySelectorAll('polyline')).toHaveLength(1);
    expect(chart?.querySelectorAll('.bpp-winrate-tick')).toHaveLength(2);
    expect(
      [...container.querySelectorAll('.bpp-winrate-days > span')].map(
        (label) => label.textContent
      )
    ).toEqual(['第 1 天', '第 2 天', '第 3 天']);
    // Key moments: hl [4, 0] in the fixture.
    expect(
      [...container.querySelectorAll('.bpp-review-moment-wr')].map(
        (pill) => pill.textContent
      )
    ).toEqual(['50% → 100%十胜 +50%', '8% → 12%十胜 +4%']);
    expect(
      container
        .querySelector('.bpp-review-moment .bpp-review-dw')
        ?.getAttribute('title')
    ).toBe('十胜概率 50% → 100%');

    const slider = chart?.querySelector('[role="slider"]') as HTMLElement;
    await act(async () => {
      slider.focus();
      slider.dispatchEvent(
        new KeyboardEvent('keydown', { key: 'End', bubbles: true })
      );
    });
    expect(chart?.querySelector('.bpp-winrate-head')?.textContent).toContain(
      '十胜概率 100%'
    );
    await act(async () =>
      slider.dispatchEvent(
        new KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true })
      )
    );
    expect(chart?.querySelector('.bpp-winrate-rate')?.textContent).toBe(
      '十胜概率 50% → 100%（+50%）'
    );
    // Enter jumps to that hour's row on day 3.
    await act(async () =>
      slider.dispatchEvent(
        new KeyboardEvent('keydown', { key: 'Enter', bubbles: true })
      )
    );
    expect(
      container.querySelector('.bpp-review-choice[data-active] .bpp-review-wr')
        ?.textContent
    ).toBe('50% → 100%十胜 +50%');
    await click(container.querySelectorAll('.bpp-review-days button')[0]);
    expect(
      [...container.querySelectorAll('.bpp-review-choice .bpp-review-wr')].map(
        (readout) => readout.textContent
      )
    ).toEqual(['8% → 12%十胜 +4%', '12% → 50%十胜 +38%']);
  });

  test('a review without win rates draws no curve and no pills', async () => {
    await render(sampleRunReview());
    expect(container.querySelector('.bpp-winrate')).toBeNull();
    expect(container.querySelector('.bpp-review-dw')).toBeNull();
    expect(container.querySelector('.bpp-review-wr')).toBeNull();
  });

  test('the catalog opens from the review and marks what this Run earned', async () => {
    HTMLDialogElement.prototype.showModal ??= function (
      this: HTMLDialogElement
    ) {
      this.setAttribute('open', '');
    };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) {
      this.removeAttribute('open');
    };
    await render(winRateReview());
    const copy = getSiteCopy('zh').account.review;
    await click(container.querySelector('.bpp-review-actions button'));
    await vi.waitFor(() =>
      expect(document.querySelector('.bpp-review-catalog')).toBeTruthy()
    );
    const items = [
      ...document.querySelectorAll('.bpp-review-catalog-item')
    ] as HTMLElement[];
    expect(items).toHaveLength(27);
    const earned = items
      .filter((item) => item.dataset.state === 'earned')
      .map((item) => item.querySelector('strong')?.textContent);
    expect(earned).toEqual([
      copy.titles.god_hand_master.name,
      copy.badges.comeback_king.name,
      copy.badges.giant_slayer.name,
      copy.tags.brilliant,
      copy.tags.giant_slay,
      copy.tags.masterstroke
    ]);
    expect(document.body.textContent).not.toContain(copy.catalog.locked);
  });

  test('with lifetime achievements the catalog counts each earned one and leaves tags unmarked', async () => {
    await act(async () =>
      root.render(
        createElement(ReviewCatalogContent, {
          locale: 'zh',
          layout: 'page',
          achievements: {
            totalReviewed: 42,
            titles: { god_hand_master: 8, grand_calculator: 14 },
            badges: { comeback_king: 6 }
          }
        })
      )
    );
    expect(
      container.querySelector('.bpp-review-catalog-progress')?.textContent
    ).toBe('已点亮 3 / 21');
    expect(container.textContent).toContain('累计复盘 42 局');
    const states = [
      ...container.querySelectorAll<HTMLElement>('.bpp-review-catalog-item')
    ].map((item) => item.dataset.state ?? 'none');
    expect(states.filter((state) => state === 'count')).toHaveLength(3);
    expect(states.filter((state) => state === 'locked')).toHaveLength(18);
    expect(states.filter((state) => state === 'none')).toHaveLength(6);
  });

  test('without achievement counts the catalog shows no progress and no marks', async () => {
    await act(async () =>
      root.render(
        createElement(ReviewCatalogContent, {
          locale: 'zh',
          achievements: null
        })
      )
    );
    expect(container.querySelector('.bpp-review-catalog-summary')).toBeNull();
    expect(container.querySelector('.bpp-review-catalog-mark')).toBeNull();
    expect(container.querySelectorAll('.bpp-review-catalog-item')).toHaveLength(
      27
    );
  });
});

describe('ReviewIcon', () => {
  let container: HTMLDivElement;
  let root: Root;

  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
    container = document.createElement('div');
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(async () => {
    await act(async () => root.unmount());
    container.remove();
  });

  async function show(id: string, fallback?: string) {
    await act(async () =>
      root.render(
        createElement(ReviewIcon, {
          kind: 'badges',
          id,
          fallback: fallback
            ? createElement('i', { className: fallback })
            : undefined
        })
      )
    );
  }

  test('holds the fallback until the icon decodes, then shows only the icon', async () => {
    await show('giant_slayer', 'dot');
    const icon = container.querySelector('.bpp-review-icon');
    const img = container.querySelector('img');
    expect(img?.getAttribute('src')).toBe(
      '/review-icons/badges/giant_slayer.png'
    );
    expect(img?.getAttribute('loading')).toBe('lazy');
    expect(img?.getAttribute('alt')).toBe('');
    expect(icon?.getAttribute('data-state')).toBe('loading');
    expect(container.querySelector('.dot')).not.toBeNull();
    await act(async () => img?.dispatchEvent(new Event('load')));
    expect(icon?.getAttribute('data-state')).toBe('loaded');
    expect(container.querySelector('.dot')).toBeNull();
  });

  test('a missing icon leaves the fallback and no image', async () => {
    await show('giant_slayer', 'dot');
    await act(async () =>
      container.querySelector('img')?.dispatchEvent(new Event('error'))
    );
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('.dot')).not.toBeNull();
    expect(
      container.querySelector('.bpp-review-icon')?.getAttribute('data-state')
    ).toBe('failed');
  });

  test('without a fallback a missing icon renders nothing, now and on the next mount', async () => {
    await show('iron_head');
    await act(async () =>
      container.querySelector('img')?.dispatchEvent(new Event('error'))
    );
    expect(container.innerHTML).toBe('');
    await act(async () => root.render(null));
    await show('iron_head');
    expect(container.innerHTML).toBe('');
  });
});

/** Three days of hours with the ten-win chance, as `wr` / `dw`. */
function winRateReview() {
  const base = sampleRunReview();
  const rates: Array<[number, number] | null> = [
    [8, 4],
    [12, 38],
    null,
    [29, 29],
    [50, 50],
    [100, 0]
  ];
  return {
    ...base,
    c: base.c.map((choice, i) =>
      rates[i]
        ? Object.assign({}, choice, { wr: rates[i][0], dw: rates[i][1] })
        : choice
    )
  };
}

describe('ten-win chance', () => {
  test('wr and dw decode as whole percents in range, else null', () => {
    const decoded = decodeRunReview(winRateReview());
    expect(
      decoded.choices.map(({ winRateBefore, winRateDelta }) => [
        winRateBefore,
        winRateDelta
      ])
    ).toEqual([
      [8, 4],
      [12, 38],
      [null, null],
      [29, 29],
      [50, 50],
      [100, 0]
    ]);
    const bad = decodeRunReview(
      sampleRunReview({
        c: [
          { ...payload().c[0], wr: 101, dw: 2.5 },
          { ...payload().c[1], wr: '50', dw: -101 },
          { ...payload().c[3], wr: 0, dw: -100 }
        ]
      })
    );
    expect(
      bad.choices.map(({ winRateBefore, winRateDelta }) => [
        winRateBefore,
        winRateDelta
      ])
    ).toEqual([
      [null, null],
      [null, null],
      [0, -100]
    ]);
  });

  test('the rate after clamps to 0–100 and needs both ends', () => {
    const [first] = decodeRunReview(winRateReview()).choices;
    expect(winRateAfter(first)).toBe(12);
    expect(
      winRateAfter({ ...first, winRateBefore: 90, winRateDelta: 40 })
    ).toBe(100);
    expect(winRateAfter({ ...first, winRateBefore: 5, winRateDelta: -9 })).toBe(
      0
    );
    expect(winRateAfter({ ...first, winRateDelta: null })).toBeNull();
    expect(
      winRateSwing({ ...first, winRateBefore: 90, winRateDelta: 40 })
    ).toEqual({ before: 90, after: 100, delta: 40, tone: 'up' });
    expect(
      winRateSwing({ ...first, winRateBefore: 5, winRateDelta: -9 })?.tone
    ).toBe('down');
    expect(
      winRateSwing({ ...first, winRateBefore: 40, winRateDelta: 0 })
    ).toBeNull();
    expect(winRateSwing({ ...first, winRateDelta: null })).toBeNull();
    expect(signedPercent(29, 'zh')).toBe('+29%');
    expect(signedPercent(-13, 'en')).toBe('-13%');
    expect(signedPercent(0, 'en')).toBe('0%');
  });

  test('the curve is one line through the Run; each day closes on its last rate after', () => {
    const curve = winRateCurve(decodeRunReview(winRateReview()));
    expect(curve?.points).toEqual([
      { slot: 0, value: 8 },
      { slot: 1, value: 12 },
      { slot: 2, value: 50 },
      { slot: 3, value: 29 },
      { slot: 4, value: 58 },
      { slot: 5, value: 50 },
      { slot: 6, value: 100 },
      { slot: 7, value: 100 }
    ]);
    expect(curve?.days).toEqual([
      { day: 1, slot: 0 },
      { day: 2, slot: 3 },
      { day: 3, slot: 5 }
    ]);
    expect(curve).toMatchObject({
      slots: 8,
      peak: 100,
      final: 100,
      outcome: null
    });
    expect(curve?.hours.map(({ choice, end }) => [choice.index, end])).toEqual([
      [0, { slot: 1, value: 12 }],
      [1, { slot: 2, value: 50 }],
      [3, { slot: 4, value: 58 }],
      [4, { slot: 6, value: 100 }],
      [5, { slot: 7, value: 100 }]
    ]);
    expect(winRateCurve(review())).toBeNull();
  });

  test('the final wins end the line on the outcome, outside peak and final', () => {
    const decoded = decodeRunReview(winRateReview());
    const won = winRateCurve(decoded, 10);
    expect(won?.points.at(-1)).toEqual({ slot: 8, value: 100 });
    expect(won).toMatchObject({ slots: 9, final: 100, outcome: 100 });
    const lost = winRateCurve(decoded, 7);
    expect(lost?.points.at(-1)).toEqual({ slot: 8, value: 0 });
    expect(lost).toMatchObject({ peak: 100, final: 100, outcome: 0 });
    expect(lost?.hours).toHaveLength(5);
    expect(winRateCurve(decoded, null)?.outcome).toBeNull();
  });
});

describe('review achievements', () => {
  test('earned achievements keep known ids with a count, titles first', () => {
    const earned = earnedAchievements({
      titles: { grand_calculator: 5, god_hand_master: 3, unknown_title: 9 },
      badges: { expeditioner: 2, comeback_king: 0, toString: 4 }
    });
    expect(earned).toEqual([
      { kind: 'titles', id: 'grand_calculator', count: 5 },
      { kind: 'titles', id: 'god_hand_master', count: 3 },
      { kind: 'badges', id: 'expeditioner', count: 2 }
    ]);
    expect(ACHIEVEMENT_TOTAL).toBe(21);
  });

  test('the achievements request keeps positive whole counts and gives null on failure', async () => {
    const fetch = vi.fn(async (_url: string) =>
      Response.json({
        totalReviewed: 12,
        titles: {
          iron_merchant: 4,
          bold_merchant: -1,
          unknown_title: 99
        },
        badges: { lucky_emperor: 4, giant_slayer: 'x', unknown_badge: 99 }
      })
    );
    vi.stubGlobal('fetch', fetch);
    expect(await loadReviewAchievements()).toEqual({
      totalReviewed: 12,
      titles: { iron_merchant: 4 },
      badges: { lucky_emperor: 4 }
    });
    expect(fetch.mock.calls[0][0]).toBe('/api/reviews/achievements');
    vi.stubGlobal(
      'fetch',
      vi.fn(async () =>
        Response.json({ error: { code: 'not_found' } }, { status: 404 })
      )
    );
    expect(await loadReviewAchievements()).toBeNull();
  });
});
