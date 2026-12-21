// @vitest-environment jsdom

import { act, type ReactNode } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  it,
  vi
} from 'vite-plus/test';
import { Dialog } from '../src/index';
import {
  CardCatalog,
  CardTile,
  EncounterTile,
  FrameInspector,
  RunReplay,
  createCardCatalogClient,
  useCardCatalog,
  type ReplayDayLabels,
  type ReplayDayView,
  type ReplayJumpTarget,
  type ReplayVisitView
} from '../src/game/index';

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
    configurable: true,
    value: function (this: HTMLDialogElement) {
      this.open = true;
    }
  });
  Object.defineProperty(HTMLDialogElement.prototype, 'close', {
    configurable: true,
    value: function (this: HTMLDialogElement) {
      this.open = false;
    }
  });
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
});

afterEach(async () => {
  await act(async () => root.unmount());
  container.remove();
  document.body.style.overflow = '';
  document.body.style.paddingRight = '';
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  Reflect.deleteProperty(HTMLElement.prototype, 'showPopover');
  Reflect.deleteProperty(HTMLElement.prototype, 'hidePopover');
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

async function render(node: ReactNode) {
  await act(async () => root.render(node));
}

function dispatchPointer(
  target: HTMLElement,
  type: 'pointerover' | 'pointerout',
  pointerType: 'mouse' | 'touch' | 'pen'
) {
  const event = new Event(type, { bubbles: true });
  Object.defineProperty(event, 'pointerType', { value: pointerType });
  target.dispatchEvent(event);
}

const dayLabels: ReplayDayLabels = {
  nav: 'Days',
  previousDay: 'Previous day',
  nextDay: 'Next day',
  added: 'Added',
  upgraded: 'Upgraded',
  skills: 'Skills',
  removed: 'Removed'
};

function makeVisits(): ReplayVisitView[] {
  return [
    {
      key: 'v0',
      kind: 'shop',
      day: 'Day 1',
      title: 'Shop A',
      hour: 'Hour 1',
      gold: null,
      health: null,
      gap: null,
      steps: [
        {
          verb: 'Bought',
          kind: 'bought',
          card: null,
          result: null,
          status: null,
          amount: null,
          alternatives: {
            label: '1 alternative',
            caption: 'Alt',
            formatPrice: (price) => `${price}g`,
            options: [
              {
                id: 'opt-1',
                price: null,
                card: {
                  name: 'Dagger',
                  art: null,
                  tier: 'Bronze',
                  tierLabel: 'Bronze',
                  enchant: null,
                  enchantLabel: ''
                }
              }
            ]
          }
        },
        {
          verb: 'Sold',
          kind: 'sold',
          card: null,
          result: null,
          status: null,
          amount: null
        }
      ]
    },
    {
      key: 'v1',
      kind: 'pvp',
      day: 'Day 1',
      title: 'PvP 1',
      hour: 'Hour 6',
      gold: null,
      health: null,
      gap: null,
      steps: [
        {
          verb: 'PvP',
          kind: 'pvp',
          card: null,
          result: null,
          status: null,
          amount: null
        }
      ]
    },
    {
      key: 'v2',
      kind: 'shop',
      day: 'Day 3',
      title: 'Shop B',
      hour: 'Hour 1',
      gold: null,
      health: null,
      gap: null,
      steps: [
        {
          verb: 'Bought',
          kind: 'bought',
          card: null,
          result: null,
          status: null,
          amount: null
        },
        {
          verb: 'PvP (failed)',
          kind: 'pvp',
          card: null,
          result: null,
          status: 'Failed',
          amount: null
        }
      ]
    }
  ];
}

function cardWithPreview(name: string, factory: () => ReactNode) {
  return {
    name,
    art: null,
    tier: 'Silver' as const,
    tierLabel: 'Silver',
    enchant: null,
    enchantLabel: '',
    onOpen: () => {},
    preview: factory
  };
}

function NameProbe() {
  const { card } = useCardCatalog();
  return (
    <span data-card-name>
      {
        card({
          templateId: 'sword',
          tier: 'Silver',
          enchant: null
        }).name
      }
    </span>
  );
}

function StackProbe() {
  const { card } = useCardCatalog();
  return (
    <div>
      <CardTile
        card={card({
          templateId: 'card1',
          tier: 'Bronze',
          enchant: null
        })}
      />
      <EncounterTile
        encounter={card({
          templateId: 'enc1',
          type: 'CombatEncounter',
          tier: null,
          enchant: null
        })}
      />
    </div>
  );
}

function makeDays(): ReplayDayView[] {
  return [
    { key: 'day-1', label: 'Day 1', visitIndices: [0, 1] },
    { key: 'day-2', label: 'Day 2', visitIndices: [] },
    { key: 'day-3', label: 'Day 3', visitIndices: [2] }
  ];
}

describe('RunReplay navigation, empty days, keyboard, and jumpTarget boundaries', () => {
  it('selects the last clean battle before a failed PvP in the same visit', async () => {
    const visits = makeVisits();
    const battle = visits[1].steps[0];
    visits[2] = { ...visits[2], steps: [battle, battle, visits[2].steps[1]] };
    await render(
      <RunReplay
        visits={visits}
        days={makeDays()}
        dayLabels={dayLabels}
        previous="Prev"
        next="Next"
        render={(visit, step) => <div data-pos={`${visit}:${step}`} />}
      />
    );
    await act(async () =>
      container.querySelectorAll<HTMLButtonElement>('.bpp-day-tab')[2].click()
    );
    expect(
      container.querySelector('[data-pos]')?.getAttribute('data-pos')
    ).toBe('2:1');
  });

  it('switches days (landing on clean PvP or first step), renders empty days, and recovers via jumpTarget', async () => {
    const visits = makeVisits();
    const days = makeDays();
    const renderReplay = (jumpTarget: ReplayJumpTarget | null = null) => (
      <RunReplay
        visits={visits}
        days={days}
        dayLabels={dayLabels}
        previous="Prev"
        next="Next"
        jumpTarget={jumpTarget}
        render={(visit, step, context) => (
          <div data-rendered={`${visit}:${step}:${context}`} />
        )}
        renderEmptyDay={(dayIndex) => (
          <div data-empty-day={String(dayIndex)}>Empty day {dayIndex + 1}</div>
        )}
      />
    );

    await render(renderReplay());
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('0:0:Day 1 · Hour 1');
    expect(container.querySelector('.bpp-replay-position')?.textContent).toBe(
      '1 / 5'
    );
    expect(
      container.querySelector('.bpp-replay-alternatives')?.textContent
    ).toContain('Alt');

    const dayTabs = () =>
      container.querySelectorAll<HTMLButtonElement>('.bpp-day-tab');

    // Day 2 has zero visits: switches to renderEmptyDay
    await act(async () => {
      dayTabs()[1].click();
    });
    expect(
      container
        .querySelector('[data-empty-day]')
        ?.getAttribute('data-empty-day')
    ).toBe('1');
    expect(container.querySelector('[data-rendered]')).toBeNull();

    // Day 3 has a failed PvP step (status !== null): must land on first step (visit 2, step 0), not the failed PvP
    await act(async () => {
      dayTabs()[2].click();
    });
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('2:0:Day 3 · Hour 1');
    expect(container.querySelector('.bpp-replay-position')?.textContent).toBe(
      '4 / 5'
    );

    // Day 1 has a clean PvP step (visit 1, step 0): clicking Day 1 tab lands on its clean PvP battle
    await act(async () => {
      dayTabs()[0].click();
    });
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('1:0:Day 1 · Hour 6');
    expect(container.querySelector('.bpp-replay-position')?.textContent).toBe(
      '3 / 5'
    );

    // Move to empty Day 2, then jump directly to Day 1 step 1 via jumpTarget
    await act(async () => {
      dayTabs()[1].click();
    });
    expect(container.querySelector('[data-empty-day]')).not.toBeNull();

    await render(renderReplay({ visitIndex: 0, stepIndex: 1, nonce: 1 }));
    expect(container.querySelector('[data-empty-day]')).toBeNull();
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('0:1:Day 1 · Hour 1');

    // User moves manually to next step; re-rendering with the SAME nonce must NOT yank selection back
    await act(async () => {
      container
        .querySelector<HTMLButtonElement>('button[aria-label="Next"]')!
        .click();
    });
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('1:0:Day 1 · Hour 6');

    await render(renderReplay({ visitIndex: 0, stepIndex: 1, nonce: 1 }));
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('1:0:Day 1 · Hour 6');

    // Out-of-bounds jumpTarget with a new nonce is safely ignored without disturbing current selection
    await render(renderReplay({ visitIndex: 99, stepIndex: 0, nonce: 2 }));
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('1:0:Day 1 · Hour 6');
    await render(renderReplay({ visitIndex: 0, stepIndex: 99, nonce: 3 }));
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('1:0:Day 1 · Hour 6');

    // A new valid nonce jumps again
    await render(renderReplay({ visitIndex: 0, stepIndex: 0, nonce: 4 }));
    expect(
      container.querySelector('[data-rendered]')?.getAttribute('data-rendered')
    ).toBe('0:0:Day 1 · Hour 1');
  });

  it('supports ArrowUp/ArrowDown roving focus with clamping and survives shrinking visits', async () => {
    const visits = makeVisits();
    await render(
      <RunReplay
        visits={visits}
        previous="Prev"
        next="Next"
        render={(visit, step) => <div data-pos={`${visit}:${step}`} />}
      />
    );

    const stepButtons = () =>
      container.querySelectorAll<HTMLButtonElement>(
        '.bpp-replay-steps button[aria-controls]'
      );
    expect(stepButtons()).toHaveLength(5);
    expect(stepButtons()[0].tabIndex).toBe(0);
    expect(stepButtons()[1].tabIndex).toBe(-1);

    // ArrowUp at step 0 clamps at 0
    await act(async () => {
      stepButtons()[0].dispatchEvent(
        new KeyboardEvent('keydown', {
          key: 'ArrowUp',
          bubbles: true,
          cancelable: true
        })
      );
    });
    expect(
      container.querySelector('[data-pos]')?.getAttribute('data-pos')
    ).toBe('0:0');

    // ArrowDown advances and moves focus to step 1
    await act(async () => {
      stepButtons()[0].dispatchEvent(
        new KeyboardEvent('keydown', {
          key: 'ArrowDown',
          bubbles: true,
          cancelable: true
        })
      );
    });
    expect(
      container.querySelector('[data-pos]')?.getAttribute('data-pos')
    ).toBe('0:1');
    expect(stepButtons()[1].tabIndex).toBe(0);
    expect(stepButtons()[0].tabIndex).toBe(-1);
    expect(document.activeElement).toBe(stepButtons()[1]);

    // Jump to last step (index 4) and shrink visits to only 1 visit (2 steps): active must clamp cleanly
    await act(async () => {
      stepButtons()[4].click();
    });
    expect(
      container.querySelector('[data-pos]')?.getAttribute('data-pos')
    ).toBe('2:1');

    await render(
      <RunReplay
        visits={[visits[0]]}
        previous="Prev"
        next="Next"
        render={(visit, step) => <div data-pos={`${visit}:${step}`} />}
      />
    );
    expect(
      container.querySelector('[data-pos]')?.getAttribute('data-pos')
    ).toBe('0:1');
    expect(container.querySelector('.bpp-replay-position')?.textContent).toBe(
      '2 / 2'
    );
  });
});

describe('HoverPreview pointer, timer cancellation, warm window, and popover fallback', () => {
  it('associates a keyboard preview with its trigger for assistive technology', async () => {
    const factory = vi.fn(() => <div>Keyboard preview</div>);

    await render(<CardTile card={cardWithPreview('Cutlass', factory)} />);
    const btn = container.querySelector<HTMLButtonElement>('button.bpp-card')!;
    const nativeMatches = btn.matches.bind(btn);
    vi.spyOn(btn, 'matches').mockImplementation((selector) =>
      selector === ':focus-visible' ? true : nativeMatches(selector)
    );

    await act(async () => btn.focus());

    const preview = document.querySelector('.bpp-card-preview');
    expect(preview?.getAttribute('role')).toBe('tooltip');
    expect(preview?.hasAttribute('aria-hidden')).toBe(false);
    expect(btn.getAttribute('aria-describedby')).toBe(preview?.id);

    await act(async () => btn.blur());
    expect(document.querySelector('.bpp-card-preview')).toBeNull();
  });

  it('ignores touch/pen pointers and cancels pending hover when mouse leaves before 160ms', async () => {
    vi.useFakeTimers();
    const factory = vi.fn(() => <div>Preview</div>);

    await render(<CardTile card={cardWithPreview('Cutlass', factory)} />);
    const btn = container.querySelector<HTMLButtonElement>('button.bpp-card')!;

    await act(async () => {
      dispatchPointer(btn, 'pointerover', 'touch');
      dispatchPointer(btn, 'pointerover', 'pen');
      vi.advanceTimersByTime(300);
    });
    expect(document.querySelector('.bpp-card-preview')).toBeNull();
    expect(factory).not.toHaveBeenCalled();

    // Mouse enters, then leaves at 100ms before 160ms delay completes
    await act(async () => {
      dispatchPointer(btn, 'pointerover', 'mouse');
      vi.advanceTimersByTime(100);
      dispatchPointer(btn, 'pointerout', 'mouse');
      vi.advanceTimersByTime(200);
    });
    expect(document.querySelector('.bpp-card-preview')).toBeNull();
    expect(factory).not.toHaveBeenCalled();
  });

  it('opens immediately within the warm window after a recent preview closes, and goes cold afterwards', async () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-01-01T00:00:00.000Z'));

    await render(
      <div>
        <CardTile
          card={cardWithPreview('Card A', () => (
            <div>Preview A</div>
          ))}
        />
        <CardTile
          card={cardWithPreview('Card B', () => (
            <div>Preview B</div>
          ))}
        />
      </div>
    );
    const [btnA, btnB] =
      container.querySelectorAll<HTMLButtonElement>('button.bpp-card');

    // Cold open on A requires full 160ms delay
    await act(async () => {
      dispatchPointer(btnA, 'pointerover', 'mouse');
      vi.advanceTimersByTime(165);
    });
    expect(document.querySelector('.bpp-card-preview')?.textContent).toBe(
      'Preview A'
    );

    // Leave A and hover B within 250ms warm window -> opens immediately with zero timer advance
    await act(async () => {
      dispatchPointer(btnA, 'pointerout', 'mouse');
      vi.advanceTimersByTime(100);
      dispatchPointer(btnB, 'pointerover', 'mouse');
    });
    expect(document.querySelector('.bpp-card-preview')?.textContent).toBe(
      'Preview B'
    );

    // Leave B and wait past 250ms warm window -> back to cold 160ms delay
    await act(async () => {
      dispatchPointer(btnB, 'pointerout', 'mouse');
      vi.advanceTimersByTime(300);
      dispatchPointer(btnA, 'pointerover', 'mouse');
    });
    expect(document.querySelector('.bpp-card-preview')).toBeNull();

    await act(async () => {
      vi.advanceTimersByTime(165);
    });
    expect(document.querySelector('.bpp-card-preview')?.textContent).toBe(
      'Preview A'
    );
  });

  it('falls back to portal when showPopover throws, and calls hidePopover on cleanup when supported', async () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-01-01T00:01:00.000Z'));

    const showPopover = vi.fn(() => {
      throw new Error('popover blocked');
    });
    Object.defineProperty(HTMLElement.prototype, 'showPopover', {
      configurable: true,
      value: showPopover
    });

    await render(
      <CardTile
        card={cardWithPreview('Card Fallback', () => (
          <div>Fallback OK</div>
        ))}
      />
    );
    const btn = container.querySelector<HTMLButtonElement>('button.bpp-card')!;

    await act(async () => {
      dispatchPointer(btn, 'pointerover', 'mouse');
      vi.advanceTimersByTime(170);
    });
    const preview = document.querySelector('.bpp-card-preview');
    expect(showPopover).toHaveBeenCalled();
    expect(preview?.getAttribute('data-fallback')).toBe('true');
    expect(preview?.textContent).toBe('Fallback OK');

    await act(async () => {
      dispatchPointer(btn, 'pointerout', 'mouse');
    });
    expect(document.querySelector('.bpp-card-preview')).toBeNull();
  });
});

describe('Dialog backdrop dismissal, focusContainerOnOpen, and rerender stability', () => {
  it('closes on backdrop click only when dismissible, never on inner child clicks', async () => {
    const onClose = vi.fn();

    await render(
      <Dialog onClose={onClose} dismissible={false} ariaLabel="Locked">
        <button type="button" className="inner-btn">
          Inner
        </button>
      </Dialog>
    );
    const dialog = container.querySelector<HTMLDialogElement>('dialog')!;
    const inner = container.querySelector<HTMLButtonElement>('.inner-btn')!;

    await act(async () => {
      dialog.click();
    });
    expect(onClose).not.toHaveBeenCalled();

    await render(
      <Dialog onClose={onClose} dismissible ariaLabel="Open">
        <button type="button" className="inner-btn">
          Inner
        </button>
      </Dialog>
    );
    await act(async () => {
      inner.click();
    });
    expect(onClose).not.toHaveBeenCalled();

    await act(async () => {
      dialog.click();
    });
    expect(onClose).toHaveBeenCalledOnce();
  });

  it('focuses the dialog container when focusContainerOnOpen is true and does not steal focus on rerender', async () => {
    const showModalSpy = vi.fn(function (this: HTMLDialogElement) {
      this.open = true;
    });
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value: showModalSpy
    });

    await render(
      <Dialog onClose={() => {}} focusContainerOnOpen ariaLabel="Initial">
        <button type="button" className="child-btn">
          Child
        </button>
      </Dialog>
    );
    const dialog = container.querySelector<HTMLDialogElement>('dialog')!;
    const child = container.querySelector<HTMLButtonElement>('.child-btn')!;
    expect(dialog.tabIndex).toBe(-1);
    expect(document.activeElement).toBe(dialog);
    expect(showModalSpy).toHaveBeenCalledOnce();

    // User moves focus to inner button; prop update must not reopen or steal focus back
    child.focus();
    expect(document.activeElement).toBe(child);

    await render(
      <Dialog onClose={() => {}} focusContainerOnOpen ariaLabel="Updated">
        <button type="button" className="child-btn">
          Child
        </button>
      </Dialog>
    );
    expect(showModalSpy).toHaveBeenCalledOnce();
    expect(document.activeElement).toBe(child);
  });
});

describe('CardCatalog stale async race, dialog stack back/close, and failed text retry', () => {
  it('ignores a slow stale revision response when a newer revision already resolved', async () => {
    let resolveRev1!: (response: Response) => void;
    let resolveRev2!: (response: Response) => void;
    let callCount = 0;

    const client = createCardCatalogClient({
      fetch: async () => {
        callCount += 1;
        if (callCount === 1) {
          return await new Promise<Response>((resolve) => {
            resolveRev1 = resolve;
          });
        }
        return await new Promise<Response>((resolve) => {
          resolveRev2 = resolve;
        });
      }
    });

    await render(
      <CardCatalog
        source={{ base: '/race/', revision: 'v1' }}
        locale="en"
        client={client}
      >
        <NameProbe />
      </CardCatalog>
    );
    await render(
      <CardCatalog
        source={{ base: '/race/', revision: 'v2' }}
        locale="en"
        client={client}
      >
        <NameProbe />
      </CardCatalog>
    );

    // Newer revision resolves first
    await act(async () => {
      resolveRev2(
        Response.json({
          version: 4,
          cards: {},
          names: { sword: 'New Sword' }
        })
      );
      await Promise.resolve();
    });
    await vi.waitFor(() =>
      expect(container.querySelector('[data-card-name]')?.textContent).toBe(
        'New Sword'
      )
    );

    // Slow older revision resolves later -> must not overwrite New Sword
    await act(async () => {
      resolveRev1(
        Response.json({
          version: 4,
          cards: {},
          names: { sword: 'Stale Sword' }
        })
      );
      await Promise.resolve();
    });
    expect(container.querySelector('[data-card-name]')?.textContent).toBe(
      'New Sword'
    );
  });

  it('pops one level on Back, clears the full stack on Close, and retries failed text on reopen', async () => {
    const enFile = `text-en-${'c'.repeat(20)}.json`;
    let textAttempts = 0;
    let failText = true;

    const client = createCardCatalogClient({
      fetch: async (url) => {
        if (url.endsWith('index.json')) {
          return Response.json({
            version: 4,
            cards: {},
            names: { card1: 'First Card', enc1: 'Boss Encounter' },
            text: { en: enFile }
          });
        }
        if (url.endsWith(enFile)) {
          textAttempts += 1;
          if (failText) return new Response(null, { status: 500 });
          return Response.json({
            version: 2,
            enchantments: [],
            cards: {
              card1: {
                title: 'First Card Loaded',
                size: 'Small',
                tags: [],
                startingTier: 'Bronze',
                attributes: {},
                lines: [],
                enchantments: {}
              }
            },
            tagLabels: {}
          });
        }
        return new Response(null, { status: 404 });
      }
    });

    await render(
      <CardCatalog source={{ base: '/stack/' }} locale="en" client={client}>
        <StackProbe />
      </CardCatalog>
    );
    await vi.waitFor(() =>
      expect(
        container.querySelector('.bpp-card')?.getAttribute('aria-label')
      ).toContain('First Card')
    );

    // Open card1 while text endpoint returns 500 -> shows unavailable, not infinite skeleton
    await act(async () => {
      container.querySelector<HTMLElement>('.bpp-card')!.click();
    });
    await vi.waitFor(() =>
      expect(document.querySelector('.bpp-card-unavailable')).not.toBeNull()
    );
    expect(document.querySelector('.bpp-detail-skeleton')).toBeNull();
    expect(textAttempts).toBe(1);

    // Push enc1 on top of card1, then click Back to pop to card1, then Close to clear
    await act(async () => {
      container.querySelector<HTMLElement>('.bpp-encounter-tile')!.click();
    });
    expect(document.querySelector('dialog h2')?.textContent).toBe(
      'Boss Encounter'
    );
    const backBtn = document.querySelector<HTMLButtonElement>(
      '.bpp-catalog-dialog-bar button:not(.bpp-catalog-dialog-close)'
    )!;
    expect(backBtn).not.toBeNull();

    await act(async () => {
      backBtn.click();
    });
    expect(document.querySelector('dialog h2')?.textContent).toBe('First Card');
    expect(
      document.querySelector(
        '.bpp-catalog-dialog-bar button:not(.bpp-catalog-dialog-close)'
      )
    ).toBeNull();

    // Push enc1 again and click Close -> closes entire stack at once
    await act(async () => {
      container.querySelector<HTMLElement>('.bpp-encounter-tile')!.click();
    });
    await act(async () => {
      document
        .querySelector<HTMLButtonElement>('.bpp-catalog-dialog-close')!
        .click();
    });
    expect(document.querySelector('dialog')).toBeNull();

    // Unmounting the failed text consumer evicted the failed entry; reopening retries and succeeds
    const attemptsBeforeReopen = textAttempts;
    failText = false;
    await act(async () => {
      container.querySelector<HTMLElement>('.bpp-card')!.click();
    });
    await vi.waitFor(() =>
      expect(document.querySelector('dialog h2')?.textContent).toBe(
        'First Card Loaded'
      )
    );
    expect(textAttempts).toBe(attemptsBeforeReopen + 1);
  });
});

describe('FrameInspector lazy decode, frame switching, and async export busy state', () => {
  const labels = {
    rawFrames: 'Raw frames',
    frame: 'Frame',
    downloadBytes: 'Download bytes',
    downloadAll: 'Download all'
  };

  it('decodes lazily on open, falls back when selected seq disappears, and manages busy state during export', async () => {
    const read = vi.fn(
      (frame: { seq: number; message: Uint8Array | null }) =>
        `{"seq":${frame.seq}}`
    );
    const download = vi.fn();
    let resolveExport!: (parts: string[]) => void;
    const exportFrames = vi.fn(
      () =>
        new Promise<string[]>((resolve) => {
          resolveExport = resolve;
        })
    );
    const frames = [
      { seq: 10, message: new Uint8Array([1, 2]) },
      { seq: 20, message: null }
    ];

    await render(
      <FrameInspector
        frames={frames}
        read={read}
        download={download}
        exportFrames={exportFrames}
        labels={labels}
      />
    );
    // Closed <details> must not decode eagerly
    expect(read).not.toHaveBeenCalled();

    const details = container.querySelector<HTMLDetailsElement>('details')!;
    await act(async () => {
      details.open = true;
      details.dispatchEvent(new Event('toggle'));
    });
    expect(container.querySelector('pre.bpp-frame-json')?.textContent).toBe(
      '{"seq":10}'
    );

    // Download raw bytes for seq 10
    const buttons = () =>
      container.querySelectorAll<HTMLButtonElement>('.bpp-field-row button');
    expect(buttons()).toHaveLength(2);
    await act(async () => {
      buttons()[0].click();
    });
    expect(download).toHaveBeenCalledWith('frame-10.bin', [frames[0].message]);

    // Switch to seq 20 (message === null -> Download bytes button hides)
    const select = container.querySelector<HTMLSelectElement>('select')!;
    await act(async () => {
      Object.getOwnPropertyDescriptor(
        HTMLSelectElement.prototype,
        'value'
      )?.set?.call(select, '20');
      select.dispatchEvent(new Event('change', { bubbles: true }));
    });
    expect(container.querySelector('pre.bpp-frame-json')?.textContent).toBe(
      '{"seq":20}'
    );
    expect(buttons()).toHaveLength(1);

    // Replace frames without seq 20 -> falls back cleanly to new first frame (seq 30)
    await render(
      <FrameInspector
        frames={[{ seq: 30, message: new Uint8Array([9]) }]}
        read={read}
        download={download}
        exportFrames={exportFrames}
        labels={labels}
      />
    );
    expect(container.querySelector('pre.bpp-frame-json')?.textContent).toBe(
      '{"seq":30}'
    );

    // Click Download all -> button becomes busy until exportFrames resolves
    const downloadAllBtn = buttons()[1];
    await act(async () => {
      downloadAllBtn.click();
    });
    expect(downloadAllBtn.getAttribute('aria-busy')).toBe('true');
    expect(downloadAllBtn.disabled).toBe(true);

    await act(async () => {
      resolveExport(['[', ']']);
      await Promise.resolve();
    });
    await vi.waitFor(() =>
      expect(downloadAllBtn.getAttribute('aria-busy')).toBeNull()
    );
    expect(downloadAllBtn.disabled).toBe(false);
    expect(download).toHaveBeenLastCalledWith('run-message-stream.json', [
      '[',
      ']'
    ]);
  });
});
