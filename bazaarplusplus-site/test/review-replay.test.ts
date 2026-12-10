import type {
  ReplayCardRef,
  ReplayStep,
  ReplayVisit,
  ReplayVisitKind
} from '@bazaarplusplus/ui/game';
import { createElement, Fragment } from 'react';
import { flushSync } from 'react-dom';
import { createRoot } from 'react-dom/client';
import { describe, expect, test } from 'vite-plus/test';

import { reviewStepMarks } from '../src/features/runs/RunReview';
import {
  alignReviewToReplay,
  decodeRunReview,
  replayStepKey
} from '../src/features/runs/run-review';

function ref(
  templateId: string,
  instanceId = `i-${templateId}`
): ReplayCardRef {
  return {
    size: null,
    tag: null,
    instanceId,
    templateId,
    type: 'EventEncounter',
    tier: null,
    enchant: null,
    price: null
  };
}

function step(
  verb: ReplayStep['verb'],
  offer: ReplayCardRef[] | null = null,
  chosen: ReplayCardRef | null = null,
  status: ReplayStep['status'] = null
): ReplayStep {
  return {
    seq: 0,
    verb,
    count: 1,
    card: chosen,
    result: null,
    amount: null,
    status,
    moment: offer
      ? {
          responseSeq: null,
          snapshot: null,
          encounter: null,
          offer,
          chosen: chosen?.instanceId ?? null
        }
      : null
  };
}

function visit(
  day: number,
  hour: number,
  steps: ReplayStep[],
  kind: ReplayVisitKind = 'event'
): ReplayVisit {
  return {
    visit: {
      order: 0,
      day,
      hour,
      kind,
      encounter: null,
      battleId: null,
      gold: null,
      health: null,
      gap: false
    },
    steps
  };
}

/** A choice of `offers` recorded at hour `h` (the replay shows it at h + 1), picking `p`. */
function choice(d: number, h: number, offers: string[], p: number, r = p) {
  return {
    d,
    h,
    k: 'e',
    ok: 1,
    p,
    r,
    o: offers.map((id, i) => [id, 'top', null, i === r ? 1 : null])
  };
}

function review(choices: unknown[], hl: number[] = []) {
  return decodeRunReview({ n: 0, t1: 0, t2: 0, c: choices, hl });
}

describe('review to replay alignment', () => {
  test('pairs a choice with the chosen step of the same day and hour', () => {
    const a = ref('a');
    const b = ref('b');
    const replay = [
      visit(1, 1, [step('start')]),
      visit(1, 2, [step('chose', [a, b], b), step('bought')])
    ];
    const aligned = alignReviewToReplay(
      review([choice(1, 1, ['a', 'b'], 1)], [0]),
      replay
    );
    expect(aligned.byChoiceIndex.get(0)).toEqual({
      visitIndex: 1,
      stepIndex: 0
    });
    expect(aligned.byStepKey.get(replayStepKey(1, 0))?.index).toBe(0);
    expect([...aligned.highlightedDays]).toEqual([1]);
  });

  test('an instant visit recorded an hour early still pairs', () => {
    const rest = ref('rest');
    const shop = ref('shop');
    const replay = [
      visit(3, 4, [step('chose', [rest, shop], rest)], 'activity')
    ];
    const aligned = alignReviewToReplay(
      review([choice(3, 4, ['rest', 'shop'], 0)]),
      replay
    );
    expect(aligned.byChoiceIndex.get(0)).toEqual({
      visitIndex: 0,
      stepIndex: 0
    });
  });

  test('a repeated offer pairs each choice with its own step, in order', () => {
    const first = [ref('a', 'a1'), ref('b', 'b1')];
    const second = [ref('a', 'a2'), ref('b', 'b2')];
    const replay = [
      visit(2, 2, [step('chose', first, first[0])]),
      visit(2, 3, [step('chose', second, second[1])])
    ];
    const aligned = alignReviewToReplay(
      review([choice(2, 1, ['a', 'b'], 0), choice(2, 2, ['a', 'b'], 1)]),
      replay
    );
    expect(aligned.byChoiceIndex.get(0)?.visitIndex).toBe(0);
    expect(aligned.byChoiceIndex.get(1)?.visitIndex).toBe(1);
  });

  test('a failed step, another day or no shared offer leaves the choice unpaired', () => {
    const a = ref('a');
    const b = ref('b');
    const replay = [
      visit(1, 2, [step('chose', [a, b], a, 'attempted')]),
      visit(2, 2, [step('chose', [a, b], a)]),
      visit(1, 2, [step('chose', [ref('c'), ref('d')], ref('c'))])
    ];
    const aligned = alignReviewToReplay(
      review([choice(1, 1, ['a', 'b'], 0)]),
      replay
    );
    expect(aligned.byChoiceIndex.size).toBe(0);
    expect(aligned.byStepKey.size).toBe(0);
  });
});

describe('review marks on the replay', () => {
  test('a repeated template maps the chosen card to the picked offer and marks the AI picks', () => {
    // Offers: a (picked), a (AI 1st), b (AI 2nd on an alt line).
    const picked = ref('a', 'p');
    const twin = ref('a', 't');
    const other = ref('b', 'o');
    const replay = [
      visit(1, 2, [step('chose', [twin, picked, other], picked)])
    ];
    const decoded = decodeRunReview({
      c: [
        {
          d: 1,
          h: 1,
          k: 'e',
          ok: 1,
          p: 0,
          r: 1,
          o: [
            ['a', 'alt', null, null],
            ['a', 'top', 95, 1],
            ['b', 'alt', null, 2]
          ]
        }
      ]
    });
    const mark = reviewStepMarks(alignReviewToReplay(decoded, replay), 'zh');
    const marks = mark({
      visitIndex: 0,
      stepIndex: 0,
      visit: replay[0],
      step: replay[0].steps[0]
    });
    expect(marks?.options?.get('p')).toEqual({ meta: null });
    expect(marks?.options?.get('t')).toEqual({
      meta: '胜率约 95%',
      badge: 'AI 一选',
      highlight: 'primary'
    });
    expect(marks?.options?.get('o')).toEqual({
      meta: null,
      badge: 'AI 二选',
      highlight: 'secondary'
    });
    expect(
      mark({
        visitIndex: 0,
        stepIndex: 1,
        visit: replay[0],
        step: replay[0].steps[0]
      })
    ).toBeNull();
  });

  test('a bold 2nd pick is still marked, and the win-rate change sits on the chosen step', () => {
    const picked = ref('a', 'p');
    const first = ref('b', 'f');
    const second = ref('c', 's');
    const replay = [
      visit(1, 2, [step('chose', [picked, first, second], picked)])
    ];
    const decoded = decodeRunReview({
      c: [
        {
          d: 1,
          h: 1,
          k: 'e',
          ok: 1,
          p: 0,
          r: 1,
          o: [
            ['a', 'alt', null, null],
            ['b', 'top', null, 1],
            ['c', 'bold', null, 2]
          ],
          wr: 50,
          dw: 50
        }
      ]
    });
    const marks = reviewStepMarks(
      alignReviewToReplay(decoded, replay),
      'zh'
    )({
      visitIndex: 0,
      stepIndex: 0,
      visit: replay[0],
      step: replay[0].steps[0]
    });
    expect(marks?.options?.get('s')).toEqual({
      meta: null,
      badge: 'AI 二选',
      highlight: 'secondary'
    });
    const container = document.createElement('div');
    const root = createRoot(container);
    flushSync(() =>
      root.render(createElement(Fragment, null, marks?.annotations))
    );
    const pill = container.querySelector('.bpp-review-dw');
    expect(pill?.textContent).toBe('十胜 +50%');
    expect(pill?.getAttribute('title')).toBe('十胜概率 50% → 100%');
    root.unmount();
  });
});
