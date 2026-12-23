// @vitest-environment jsdom

import { act, useRef, type ReactNode } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  it,
  vi
} from 'vite-plus/test';
import {
  Dialog,
  DialogBody,
  DialogCard,
  DialogFooter,
  DialogHeader,
  Field,
  FilterPill,
  Input,
  PageHeader,
  Select,
  StatusBanner
} from '../src/index';
import { DecisionOptions, DecisionRow } from '../src/game/Decision';
import {
  CardCatalog,
  CardTile,
  DecisionReplay,
  EncounterArt,
  EncounterTile,
  createCardCatalogClient,
  useCardCatalog,
  type CardFx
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
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

async function render(node: ReactNode) {
  await act(async () => root.render(node));
}

describe('Form primitives and StatusBanner', () => {
  it('renders FilterPill, Input, Select, Field, PageHeader, and StatusBanner classes', async () => {
    let inputEl: HTMLInputElement | null = null;
    let selectEl: HTMLSelectElement | null = null;
    const captureInput = (el: HTMLInputElement | null) => {
      inputEl = el;
    };
    const captureSelect = (el: HTMLSelectElement | null) => {
      selectEl = el;
    };

    function Probe() {
      const iRef = useRef<HTMLInputElement>(null);
      const sRef = useRef<HTMLSelectElement>(null);
      return (
        <div>
          <PageHeader
            title="Codex"
            headingLevel={1}
            className="custom-header"
          />
          <StatusBanner tone="warning" message="Warn" />
          <FilterPill pressed className="custom-pill">
            Vanessa
          </FilterPill>
          <Field label="Search" row className="custom-field">
            {(id) => (
              <Input
                id={id}
                ref={(el) => {
                  iRef.current = el;
                  captureInput(el);
                }}
                placeholder="Type"
              />
            )}
          </Field>
          <Select
            aria-label="Tier"
            className="custom-select-wrap"
            ref={(el) => {
              sRef.current = el;
              captureSelect(el);
            }}
            defaultValue="Gold"
          >
            <option value="Gold">Gold</option>
          </Select>
        </div>
      );
    }

    await render(<Probe />);
    expect(container.querySelector('h1.bpp-page-title')?.textContent).toBe(
      'Codex'
    );
    expect(
      container.querySelector('.bpp-page-header.custom-header')
    ).not.toBeNull();
    expect(
      container.querySelector('.bpp-banner.bpp-selectable')
    ).not.toBeNull();
    expect(
      container
        .querySelector('.bpp-filter-pill.custom-pill')
        ?.getAttribute('aria-pressed')
    ).toBe('true');

    const label = container.querySelector<HTMLLabelElement>(
      '.bpp-field.custom-field label.bpp-field-label'
    );
    expect(label?.htmlFor).toBeTruthy();
    expect((inputEl as HTMLInputElement | null)?.id).toBe(label?.htmlFor);
    expect(
      container.querySelector('.bpp-field-row input.bpp-input')
    ).not.toBeNull();
    expect(
      container.querySelector(
        '.bpp-select-wrap.custom-select-wrap select.bpp-select'
      )
    ).toBe(selectEl);
  });
});

describe('Dialog nested scroll lock & accessibility', () => {
  it('reference-counts scroll lock across nested dialogs and compensates scrollbar width', async () => {
    const innerWidthDesc = Object.getOwnPropertyDescriptor(
      window,
      'innerWidth'
    );
    const clientWidthDesc = Object.getOwnPropertyDescriptor(
      document.documentElement,
      'clientWidth'
    );
    Object.defineProperty(window, 'innerWidth', {
      configurable: true,
      value: 1020
    });
    Object.defineProperty(document.documentElement, 'clientWidth', {
      configurable: true,
      value: 1005
    });

    try {
      await render(
        <Dialog onClose={() => {}} ariaLabel="Outer" describedBy="desc-1">
          <DialogCard>
            <DialogHeader titleId="t1" title="Outer" className="custom-head" />
            <DialogBody>
              <p id="desc-1">Outer body</p>
            </DialogBody>
            <DialogFooter className="custom-foot">Foot</DialogFooter>
          </DialogCard>
        </Dialog>
      );
      const outer = container.querySelector('dialog');
      expect(outer?.getAttribute('aria-label')).toBe('Outer');
      expect(outer?.getAttribute('aria-describedby')).toBe('desc-1');
      expect(
        container.querySelector('.bpp-dialog-header.custom-head')
      ).not.toBeNull();
      expect(
        container.querySelector('.bpp-dialog-footer.custom-foot')
      ).not.toBeNull();
      expect(document.body.style.overflow).toBe('hidden');
      expect(document.body.style.paddingRight).toBe('15px');

      await render(
        <>
          <Dialog onClose={() => {}} ariaLabel="Outer">
            <p>Outer</p>
          </Dialog>
          <Dialog onClose={() => {}} ariaLabel="Inner">
            <p>Inner</p>
          </Dialog>
        </>
      );
      expect(document.body.style.overflow).toBe('hidden');
      expect(document.body.style.paddingRight).toBe('15px');

      await render(
        <Dialog onClose={() => {}} ariaLabel="Outer">
          <p>Outer</p>
        </Dialog>
      );
      expect(document.body.style.overflow).toBe('hidden');
      expect(document.body.style.paddingRight).toBe('15px');

      await render(null);
      expect(document.body.style.overflow).toBe('');
      expect(document.body.style.paddingRight).toBe('');
    } finally {
      if (innerWidthDesc)
        Object.defineProperty(window, 'innerWidth', innerWidthDesc);
      if (clientWidthDesc)
        Object.defineProperty(
          document.documentElement,
          'clientWidth',
          clientWidthDesc
        );
    }
  });
});

function CardStatsProbe() {
  const { card } = useCardCatalog();
  const base = card({
    templateId: 'cannon',
    tier: 'Gold',
    size: 2,
    enchant: null
  });
  const stats = {
    gems: [{ kind: 'damage' as const, value: 40 }],
    multicast: 3,
    ammo: { current: 5, max: 10 }
  };
  const staticCard = { ...base, onOpen: undefined, stats };
  return (
    <div>
      <CardTile card={{ ...base, stats }} />
      <CardTile card={{ ...base, stats }} frame="css" />
      <CardTile card={staticCard} />
      <CardTile card={{ ...base, stats: { multicast: 6 } }} />
      <CardTile
        card={{ ...base, stats: { gems: [], multicast: 2 } }}
        frame="css"
      />
    </div>
  );
}

function RewardChoices() {
  const { card } = useCardCatalog();
  const input = {
    templateId: 'Note',
    tier: 'Gold',
    enchant: null,
    name: 'C'
  };
  const explicit = card({
    ...input,
    templateId: null,
    type: 'EncounterStep'
  });
  const inferred = card(input);
  const generic = card({ ...input, type: 'EventEncounter' });
  return (
    <>
      <EncounterTile encounter={explicit} />
      <DecisionRow
        step={{
          card: { card: inferred, title: 'C' },
          verb: 'Pick',
          result: null,
          status: null,
          amount: null
        }}
      />
      <DecisionOptions
        label="Options"
        options={[{ id: 'c', card: generic, price: null }]}
        formatPrice={String}
      />
    </>
  );
}

describe('EncounterArt native frames', () => {
  const frame = '11111111111111111111.webp';
  const mask = '22222222222222222222.webp';
  const encounter = { art: '/scene.webp', tier: 'Gold' } as const;

  it('keeps explicit and indexed rewards out of arches, item tiles and layered art', async () => {
    const reward = '33333333333333333333.webp';
    const rewardMask = '44444444444444444444.webp';
    const client = createCardCatalogClient({
      fetch: async () =>
        Response.json({
          version: 4,
          cards: { note: 'aaaaaaaaaaaaaaaaaaaa.webp' },
          encounterSteps: ['NOTE'],
          encounterArt: { note: { background: frame, portrait: mask } },
          cardChrome: {
            'frame-gold-encounter': frame,
            'frame-encounter-mask': mask,
            'frame-reward': reward,
            'frame-reward-mask': rewardMask
          }
        })
    });
    await render(
      <CardCatalog source={{ base: '/c/' }} locale="en" client={client}>
        <RewardChoices />
      </CardCatalog>
    );
    expect(container.querySelectorAll('.bpp-reward-frame')).toHaveLength(3);
    expect(
      container.querySelectorAll('.bpp-reward-art[data-compact]')
    ).toHaveLength(2);
    expect(
      container.querySelector(
        '.bpp-card, .bpp-encounter-scene, .bpp-encounter-portrait'
      )
    ).toBeNull();
    expect(container.querySelector('.bpp-card-fallback')).not.toBeNull();
    expect(container.querySelector('img[src="/c/' + mask + '"]')).toBeNull();
    const option = container.querySelector<HTMLElement>(
      '.bpp-moment-offers button'
    )!;
    expect(
      option.querySelector<HTMLElement>('.bpp-reward-icon')!.style.maskImage
    ).toContain(rewardMask);
    await act(async () => option.click());
    expect(
      document.body.querySelector('.bpp-card-detail .bpp-reward-frame')
    ).not.toBeNull();
    await act(async () => {
      option.querySelector('img[hidden]')!.dispatchEvent(new Event('error'));
    });
    expect(
      option.querySelector('.bpp-reward-frame, .bpp-encounter-scene')
    ).toBeNull();
    expect(
      option.querySelector<HTMLElement>('.bpp-reward-icon')!.style.maskImage
    ).toBe('');
    expect(option.querySelector('.bpp-card-art')).not.toBeNull();
  });

  it('falls back to a round reward when only doorway chrome is available', async () => {
    const client = createCardCatalogClient({
      fetch: async () =>
        Response.json({
          version: 4,
          cards: {},
          cardChrome: {
            'frame-gold-encounter': frame,
            'frame-encounter-mask': mask
          }
        })
    });
    await render(
      <CardCatalog source={{ base: '/c/' }} locale="en" client={client}>
        <EncounterArt encounter={{ ...encounter, encounterKind: 'step' }} />
        <EncounterArt encounter={{ ...encounter, encounterKind: 'monster' }} />
      </CardCatalog>
    );
    expect(container.querySelectorAll('.bpp-encounter-frame')).toHaveLength(1);
    expect(
      container
        .querySelector('.bpp-reward-art .bpp-card-art')
        ?.getAttribute('src')
    ).toBe(encounter.art);
    expect(container.querySelector('.bpp-reward-art img[hidden]')).toBeNull();
  });

  it('resolves a tierless PvE battle from its encounter definition', async () => {
    const client = createCardCatalogClient({
      fetch: async (url) =>
        Response.json(
          url.endsWith('index.json')
            ? {
                version: 4,
                cards: {},
                names: { beast: 'Beast' },
                encounters: { en: 'encounters-en-11111111111111111111.json' },
                cardChrome: {
                  'frame-gold-encounter': frame,
                  'frame-encounter-mask': mask
                }
              }
            : {
                version: 1,
                encounters: {
                  beast: { kind: 'monster', title: 'Beast', tier: 'Gold' }
                }
              }
        )
    });
    await render(
      <CardCatalog source={{ base: '/c/' }} locale="en" client={client}>
        <DecisionReplay
          replay={[
            {
              visit: {
                order: 0,
                day: null,
                hour: null,
                kind: 'monster',
                encounter: null,
                battleId: 'fight',
                gold: null,
                health: null,
                gap: false
              },
              steps: [
                {
                  seq: 1,
                  verb: 'monster',
                  count: 1,
                  card: null,
                  result: null,
                  amount: null,
                  status: null,
                  moment: null
                }
              ]
            }
          ]}
          battles={
            new Map([
              [
                'fight',
                {
                  encounterId: 'BEAST',
                  opponentHero: null,
                  opponentName: 'Beast',
                  outcome: 'win'
                }
              ]
            ])
          }
        />
      </CardCatalog>
    );
    await vi.waitFor(() =>
      expect(
        container
          .querySelector(
            '.bpp-combatant .bpp-encounter-art[data-compact] .bpp-encounter-frame'
          )
          ?.getAttribute('src')
      ).toBe('/c/' + frame)
    );
  });

  it.each(['frame', 'mask'])(
    'falls back to the CSS arch if the %s fails',
    async (failed) => {
      const client = createCardCatalogClient({
        fetch: async () =>
          Response.json({
            version: 4,
            cards: {},
            names: {},
            cardChrome: {
              'frame-gold-encounter': frame,
              'frame-encounter-mask': mask
            }
          })
      });
      await render(
        <CardCatalog source={{ base: '/c/' }} locale="en" client={client}>
          <EncounterArt encounter={encounter} />
          <EncounterArt
            compact
            encounter={{
              ...encounter,
              encounterArt: {
                background: '/background.webp',
                portrait: '/portrait.webp',
                fullBleed: true
              }
            }}
          />
          <EncounterArt encounter={{ ...encounter, tier: 'Bronze' }} />
          <EncounterArt encounter={{ ...encounter, tier: null }} />
        </CardCatalog>
      );
      await vi.waitFor(() =>
        expect(
          container.querySelectorAll('[data-frame="native"]')
        ).toHaveLength(2)
      );
      const [single, layered] =
        container.querySelectorAll('.bpp-encounter-art');
      const window = single.querySelector<HTMLElement>(
        '.bpp-encounter-window'
      )!;
      expect(window.style.maskImage).toContain(mask);
      expect(
        layered.querySelector('.bpp-encounter-portrait[data-full-bleed]')
      ).not.toBeNull();
      const file = failed === 'frame' ? frame : mask;
      await act(async () => {
        single
          .querySelector(`img[src="/c/${file}"]`)!
          .dispatchEvent(new Event('error'));
      });
      expect(single.hasAttribute('data-frame')).toBe(false);
      expect(window.style.maskImage).toBe('');
      expect(single.querySelector('.bpp-card-art')?.getAttribute('src')).toBe(
        encounter.art
      );
      expect(layered.querySelector('.bpp-encounter-frame')).not.toBeNull();
    }
  );
});

describe('CardStats dual-mode, compact high-ammo, fallback & a11y', () => {
  const frameFile = '11111111111111111111.webp';
  const gemFile = '22222222222222222222.webp';
  const pipFile = '33333333333333333333.webp';
  const ammoBarFile = '44444444444444444444.webp';
  const damageIcon = '55555555555555555555.webp';

  it('renders native gem <img> with error fallback, compact high ammo, flat mode, and span a11y', async () => {
    const client = createCardCatalogClient({
      fetch: async () =>
        Response.json({
          version: 4,
          cards: { cannon: 'aaaaaaaaaaaaaaaaaaaa.webp' },
          names: { cannon: 'Cannon' },
          icons: { damage: damageIcon },
          cardChrome: {
            'frame-gold-2': frameFile,
            'gem-damage': gemFile,
            'ammo-bar': ammoBarFile,
            'ammo-pip-glow': pipFile,
            'ammo-pip-empty': pipFile
          }
        })
    });

    await render(
      <CardCatalog source={{ base: '/c/' }} locale="en" client={client}>
        <CardStatsProbe />
      </CardCatalog>
    );
    await vi.waitFor(() =>
      expect(
        container.querySelector('.bpp-card-stats[data-mode="native"]')
      ).not.toBeNull()
    );

    const tiles = container.querySelectorAll('.bpp-card');
    const nativeStats = tiles[0].querySelector('.bpp-card-stats')!;
    expect(nativeStats.getAttribute('data-mode')).toBe('native');
    const gem = nativeStats.querySelector('.bpp-card-gem')!;
    expect(gem.getAttribute('data-textured')).toBe('true');
    const gemImg = gem.querySelector<HTMLImageElement>('img.bpp-card-gem-bg')!;
    expect(gemImg.getAttribute('src')).toBe('/c/' + gemFile);
    expect(gemImg.getAttribute('loading')).toBe('lazy');
    expect(gem.querySelector('.bpp-card-gem-value')?.textContent).toBe('40');

    const ammo = nativeStats.querySelector('.bpp-card-ammo')!;
    expect(ammo.getAttribute('data-compact')).toBe('true');
    expect(ammo.querySelectorAll('.bpp-card-ammo-pip')).toHaveLength(1);
    expect(ammo.querySelector('.bpp-card-ammo-count')?.textContent).toBe(
      '5/10'
    );

    await act(async () => {
      gemImg.dispatchEvent(new Event('error'));
    });
    expect(gem.getAttribute('data-textured')).toBeNull();
    expect(gem.querySelector('img.bpp-card-gem-bg')).toBeNull();

    const flatStats = tiles[1].querySelector('.bpp-card-stats')!;
    expect(flatStats.getAttribute('data-mode')).toBe('flat');
    expect(flatStats.querySelectorAll('.bpp-card-stat-pill')).toHaveLength(3);
    expect(
      flatStats
        .querySelector('.bpp-card-stat-pill[data-stat="damage"] img')
        ?.getAttribute('src')
    ).toBe('/c/' + damageIcon);

    expect(container.querySelectorAll('[data-solo-multicast]')).toHaveLength(2);
    expect(
      tiles[3].querySelector('.bpp-card-stats-top[data-solo-multicast]')
        ?.textContent
    ).toBe('×6');
    expect(
      tiles[4].querySelector('.bpp-card-stats-flat-top[data-solo-multicast]')
        ?.textContent
    ).toBe('×2');

    expect(tiles[2].tagName).toBe('SPAN');
    expect(tiles[2].getAttribute('aria-description')).toBeNull();
    expect(tiles[2].querySelector('.bpp-tier-label')?.textContent).toContain(
      'Damage 40'
    );
  });
});

describe('HoverPreview fallback, lazy factory, and Escape dismissal', () => {
  it('uses data-fallback when showPopover is absent, defers factory call, and dismisses on Escape', async () => {
    vi.useFakeTimers();
    const factory = vi.fn(() => <div>Lazy Preview Body</div>);

    await render(
      <CardTile
        card={{
          name: 'Cutlass',
          art: null,
          tier: 'Bronze',
          tierLabel: 'Bronze',
          enchant: null,
          enchantLabel: '',
          onOpen: () => {},
          preview: factory
        }}
      />
    );
    expect(factory).not.toHaveBeenCalled();

    const btn = container.querySelector<HTMLButtonElement>('button.bpp-card')!;
    await act(async () => {
      btn.dispatchEvent(new MouseEvent('pointerover', { bubbles: true }));
      // React listens to pointerover/pointerenter via synthetic PointerEvent
      const enter = new Event('pointerover', { bubbles: true });
      Object.defineProperty(enter, 'pointerType', { value: 'mouse' });
      btn.dispatchEvent(enter);
    });
    expect(document.querySelector('.bpp-card-preview')).toBeNull();

    await act(async () => {
      vi.advanceTimersByTime(170);
    });

    const preview = document.querySelector('.bpp-card-preview');
    expect(preview).not.toBeNull();
    expect(preview?.getAttribute('data-fallback')).toBe('true');
    expect(preview?.textContent).toContain('Lazy Preview Body');
    expect(factory).toHaveBeenCalled();

    // WCAG 1.4.13: Escape dismisses open preview without cancelling an enclosing dialog
    const escapeEvent = new KeyboardEvent('keydown', {
      key: 'Escape',
      cancelable: true
    });
    await act(async () => {
      window.dispatchEvent(escapeEvent);
    });
    expect(escapeEvent.defaultPrevented).toBe(true);
    expect(document.querySelector('.bpp-card-preview')).toBeNull();
  });
});

describe('CardCatalog stability, fullBleed, skeleton, and dialog stack', () => {
  it('preserves CardFx reference across zhText load and respects explicit fullBleed boolean', async () => {
    const fxFile = `fx-${'a'.repeat(20)}.json`;
    const zhFile = `text-zh-${'b'.repeat(20)}.json`;
    const bgFile = '0123456789abcdef0123.webp';
    const portraitExplicitTrue = 'fedcba9876543210fedc.webp';
    const legacyPortrait = 'e2ecd4d3e29b434ac3d5.webp';

    let resolveZh!: (res: Response) => void;
    const zhPromise = new Promise<Response>((resolve) => {
      resolveZh = resolve;
    });

    const client = createCardCatalogClient({
      fetch: async (url) => {
        if (url.endsWith('index.json')) {
          return Response.json({
            version: 4,
            cards: { item1: bgFile },
            names: {
              item1: 'Cutlass',
              enc1: 'Lord',
              enc2: 'Legacy',
              enc3: 'ExplicitFalse'
            },
            fx: { item1: fxFile },
            encounterArt: {
              enc1: {
                background: bgFile,
                portrait: portraitExplicitTrue,
                fullBleed: true
              },
              enc2: { background: bgFile, portrait: legacyPortrait },
              enc3: {
                background: bgFile,
                portrait: legacyPortrait,
                fullBleed: false
              }
            },
            text: { zh: zhFile }
          });
        }
        if (url.endsWith(zhFile)) return zhPromise;
        return new Response(null, { status: 404 });
      }
    });

    const seenFx: Array<CardFx | undefined> = [];

    function Probe() {
      const { card } = useCardCatalog();
      const item = card({
        templateId: 'item1',
        tier: 'Gold',
        size: 2,
        enchant: 'Shiny'
      });
      if (item.fx) seenFx.push(item.fx);
      return (
        <div>
          <span data-name>{item.name}</span>
          <CardTile card={item} />
          <EncounterTile
            encounter={card({
              templateId: 'enc1',
              type: 'CombatEncounter',
              tier: null,
              enchant: null
            })}
          />
          <EncounterTile
            encounter={card({
              templateId: 'enc2',
              type: 'CombatEncounter',
              tier: null,
              enchant: null
            })}
          />
          <EncounterTile
            encounter={card({
              templateId: 'enc3',
              type: 'CombatEncounter',
              tier: null,
              enchant: null
            })}
          />
        </div>
      );
    }

    await render(
      <CardCatalog source={{ base: '/fx/' }} locale="zh" client={client}>
        <Probe />
      </CardCatalog>
    );
    await vi.waitFor(() =>
      expect(container.querySelector('[data-name]')?.textContent).toBe(
        'Cutlass'
      )
    );
    expect(seenFx.length).toBeGreaterThan(0);
    const fxBeforeZh = seenFx.at(-1);

    const portraits = container.querySelectorAll('.bpp-encounter-portrait');
    expect(portraits[0]?.getAttribute('data-full-bleed')).toBe('true');
    expect(portraits[1]?.getAttribute('data-full-bleed')).toBe('true');
    expect(portraits[2]?.getAttribute('data-full-bleed')).toBeNull();

    await act(async () => {
      container.querySelector<HTMLElement>('.bpp-card')!.click();
    });
    expect(document.querySelector('.bpp-detail-skeleton')).not.toBeNull();
    expect(document.querySelector('.bpp-catalog-dialog-bar')).not.toBeNull();

    await act(async () => {
      resolveZh(
        Response.json({
          version: 2,
          enchantments: [],
          cards: {
            item1: {
              title: '弯刀',
              size: 'Medium',
              tags: [],
              startingTier: 'Gold',
              attributes: {},
              lines: [],
              enchantments: {}
            }
          },
          tagLabels: {}
        })
      );
      await Promise.resolve();
    });

    await vi.waitFor(() =>
      expect(container.querySelector('[data-name]')?.textContent).toBe('弯刀')
    );
    expect(seenFx.at(-1)).toBe(fxBeforeZh);
    expect(document.querySelector('.bpp-detail-skeleton')).toBeNull();
    expect(document.querySelector('dialog h2')?.textContent).toBe('弯刀');

    const body = document.querySelector<HTMLElement>('.bpp-dialog-body')!;
    body.scrollTop = 120;
    await act(async () => {
      container.querySelectorAll<HTMLElement>('.bpp-encounter-tile')[0].click();
    });
    expect(body.scrollTop).toBe(0);
    expect(
      document.querySelector('.bpp-catalog-dialog-bar')?.textContent
    ).toContain('返回');
  });

  it('evicts oldest unreferenced entries when maxEntries is exceeded', async () => {
    let calls = 0;
    const client = createCardCatalogClient({
      maxEntries: 2,
      fetch: async () => {
        calls += 1;
        return Response.json({
          version: 4,
          cards: {},
          names: { s: `S${calls}` }
        });
      }
    });

    const mountRev = async (revision: string, expectedCalls: number) => {
      await render(
        <CardCatalog
          source={{ base: '/lru/', revision }}
          locale="en"
          client={client}
        >
          <div />
        </CardCatalog>
      );
      await vi.waitFor(() => expect(calls).toBe(expectedCalls));
      await render(null);
    };

    await mountRev('r1', 1);
    await mountRev('r2', 2);
    await mountRev('r3', 3);

    await mountRev('r1', 4);
  });
});
