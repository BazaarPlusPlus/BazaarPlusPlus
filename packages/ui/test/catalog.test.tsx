// @vitest-environment jsdom

import { act } from 'react';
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
  CardCatalog,
  CardText,
  CardTile,
  Board,
  SkillTile,
  createCardCatalogClient,
  useCardCatalog,
  type CardInput,
  type GameLocale
} from '../src/game/index';

const en = 'text-en-00000000000000000000.json';
const zh = 'text-zh-11111111111111111111.json';
const art = '0123456789abcdef0123.webp';
const stove = 'c017c0dd-af3c-47e0-b510-3661d9dcd7f2';
const cooler = 'd5515ae3-b98d-4272-8add-82f441969ffe';
const shiny = { tags: [], lines: [] };
const heavy = { tags: ['Weapon'], lines: [] };

let container: HTMLDivElement;
let root: Root;
let files: Record<string, unknown>;
let fetched: string[];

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
  fetched = [];
  files = {
    'index.json': {
      version: 4,
      cards: { RADAR: art, BAD: '../escape.webp' },
      heroes: {
        TheDragons: { portrait: art, emblem: 'fedcba9876543210fedc.webp' },
        BadHero: { portrait: '../escape.webp', emblem: '../escape.webp' }
      },
      icons: {
        burn: art,
        coins: art,
        shield: art,
        bad: '../escape.webp'
      },
      names: { RADAR: 'Radar Module', SWORD: 'Sword', AILA: 'Aila' },
      text: { en, zh }
    },
    [zh]: {
      version: 2,
      enchantments: [shiny, heavy],
      cards: {
        radar: {
          title: '雷达模块',
          size: 'Medium',
          tags: [],
          startingTier: 'Bronze',
          attributes: {},
          lines: [],
          enchantments: { Shiny: 0, Heavy: 1 }
        }
      },
      socketEffects: {
        '38686c0c-ef93-4fb3-81ce-4f5f6d918f11': {
          title: '音符 D（护盾）',
          socketEffect: {
            kind: 'musicNote',
            musicNote: 'D',
            tag: 'Shield',
            icon: 'shield'
          },
          lines: [
            {
              id: 0,
              available: true,
              resolved: 'full',
              tiers: ['Gold'],
              segments: [
                { text: '此处的' },
                { keyword: 'Shield', label: '护盾' },
                { text: '物品冷却时间缩短 ' },
                {
                  token: '{aura.0}',
                  unit: 'percent',
                  tiers: { Gold: 10 }
                },
                { text: '%' }
              ]
            }
          ],
          enchantments: {}
        }
      },
      names: { AILA: '爱伊拉', [stove]: '炉灶', [cooler]: '冷却器' },
      tagLabels: {}
    }
  };
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) => {
      fetched.push(url);
      const name = url.slice(url.lastIndexOf('/') + 1);
      return name in files
        ? Response.json(files[name])
        : new Response(null, { status: 404 });
    })
  );
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
});

afterEach(async () => {
  await act(async () => root.unmount());
  container.remove();
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  vi.unstubAllGlobals();
});

function HeroProbe() {
  const { heroIcon, icon } = useCardCatalog();
  return (
    <div
      data-portrait={heroIcon('The Dragons', 'portrait') ?? ''}
      data-emblem={heroIcon('Hero8', 'emblem') ?? ''}
      data-bad={heroIcon('BadHero', 'portrait') ?? ''}
      data-burn={icon('Burn') ?? ''}
      data-bad-icon={icon('bad') ?? ''}
    />
  );
}

function Cards({ cards }: { cards: CardInput[] }) {
  const { card } = useCardCatalog();
  return cards.map((item) => (
    <CardTile
      key={item.templateId ?? item.instanceId ?? ''}
      card={card(item)}
    />
  ));
}

function SocketCardProbe() {
  const { card } = useCardCatalog();
  return (
    <CardTile
      card={card({
        templateId: '38686c0c-ef93-4fb3-81ce-4f5f6d918f11',
        type: 'Item',
        tier: 'Gold',
        enchant: null
      })}
    />
  );
}

function SocketBoardProbe() {
  const { card } = useCardCatalog();
  const socket = {
    ...card({
      templateId: '38686c0c-ef93-4fb3-81ce-4f5f6d918f11',
      type: 'SocketEffect',
      tier: 'Gold',
      enchant: null
    }),
    id: 'socket',
    slot: 1,
    size: 1 as const
  };
  return <Board cards={[socket]} emptyLabel="Empty" missingLabel="Missing" />;
}

function SocketNameProbe() {
  const { name } = useCardCatalog();
  return (
    <div data-stove={name(stove) ?? ''} data-cooler={name(cooler) ?? ''} />
  );
}

const input = (templateId: string | null, extra: Partial<CardInput> = {}) => ({
  templateId,
  tier: 'Silver',
  enchant: 'Shiny',
  ...extra
});

async function render(
  locale: GameLocale,
  revision: string,
  cards: CardInput[]
) {
  await act(async () =>
    root.render(
      <CardCatalog source={{ base: '/catalog/', revision }} locale={locale}>
        <Cards cards={cards} />
      </CardCatalog>
    )
  );
}

const names = () =>
  [...container.querySelectorAll<HTMLElement>('.bpp-card')].map(
    (n) => n.getAttribute('aria-label')?.split(' · ')[0]
  );

function ChromeProbe() {
  const catalog = useCardCatalog();
  const item = {
    ...catalog.card({
      templateId: 'sword',
      tier: 'Diamond',
      size: 3,
      enchant: null
    }),
    stats: {
      gems: [{ kind: 'damage' as const, value: 35 }],
      multicast: 2,
      ammo: { current: 2, max: 3 }
    }
  };
  const skill = catalog.card({
    templateId: 'keen',
    type: 'Skill',
    tier: 'Gold',
    enchant: null
  });
  return (
    <div data-bad-chrome={catalog.chrome('bad') ?? ''}>
      <CardTile card={item} />
      <CardTile card={item} frame="css" />
      <CardTile card={item} nameLayout="below" />
      <SkillTile card={skill} showName />
      <SkillTile card={skill} showName frame="css" />
    </div>
  );
}

describe('CardCatalog', () => {
  it('spaces keyword icons only when they touch preceding content', async () => {
    const shield = { keyword: 'Shield', label: '护盾' };
    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/catalog', revision: 'icon-gap' }}
          locale="zh"
        >
          <CardText
            unavailable="Unavailable"
            line={{
              id: 0,
              available: true,
              resolved: 'full',
              tiers: ['Gold'],
              segments: [
                shield,
                { text: '获得' },
                shield,
                { text: '+1' },
                shield,
                { text: 'Gain 1 ' },
                { keyword: 'Shield', label: 'Shield' },
                { text: '\n' },
                shield,
                { token: 'amount', tiers: { Gold: 10 } },
                shield
              ]
            }}
          />
        </CardCatalog>
      )
    );
    expect(
      [...container.querySelectorAll('.bpp-keyword img')].map((icon) =>
        icon.hasAttribute('data-adjacent')
      )
    ).toEqual([false, true, true, false, false, true]);
  });

  it('distinguishes currency from Gold tier words and keeps localized tag chips', async () => {
    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/catalog', revision: 'keywords' }}
          locale="zh"
        >
          <CardText
            unavailable="Unavailable"
            keywords={{
              enchant: { label: 'Enchant', description: 'Add an enchantment' },
              gold: { label: 'Gold', description: 'Coins' },
              weapons: { label: 'Weapons', description: 'Deal damage' }
            }}
            line={{
              id: 0,
              available: true,
              resolved: 'full',
              tiers: ['Gold'],
              segments: [
                { keyword: 'Gold', label: '黄金' },
                { text: '级 ' },
                { keyword: 'Gold', label: 'Gold' },
                { text: '-tier ' },
                { keyword: 'Gold', label: 'Gold' },
                { text: ' tier ' },
                { keyword: 'Enchants', label: 'Enchants' },
                { keyword: 'small', label: 'Small' },
                { keyword: 'Weapons', label: 'Weapons' },
                { keyword: 'Gold', label: '金币' }
              ]
            }}
          />
        </CardCatalog>
      )
    );
    const tiers = container.querySelectorAll('.bpp-keyword-gold.bpp-tier-gold');
    expect([...tiers].map((node) => node.textContent)).toEqual([
      '黄金',
      'Gold',
      'Gold'
    ]);
    expect(
      container
        .querySelector('.bpp-keyword-enchants.bpp-keyword-enchant')
        ?.getAttribute('title')
    ).toBe('Add an enchantment');
    const coins = container.querySelectorAll('.bpp-keyword-gold img');
    expect(coins).toHaveLength(1);
    expect(coins[0].parentElement?.textContent).toBe('金币');
    expect(coins[0].parentElement?.title).toBe('Coins');
    expect(tiers[0].hasAttribute('title')).toBe(false);
    const chips = container.querySelectorAll('.bpp-keyword-chip');
    expect([...chips].map((node) => node.textContent)).toEqual([
      'Small',
      'Weapons'
    ]);
    expect(chips[0].hasAttribute('title')).toBe(false);
    expect(chips[1].getAttribute('title')).toBe('Deal damage');
  });

  it('names cards from the index in English, then from the Run, then by PvP or id', async () => {
    await render('en', 'en-names', [
      input('RADAR'),
      input('UNKNOWN-CARD-ID', { name: 'From snapshot' }),
      input('PVP-ENCOUNTER', { type: 'PvpEncounter' }),
      input('0123456789ab')
    ]);
    await vi.waitFor(() =>
      expect(names()).toEqual([
        'Radar Module',
        'From snapshot',
        'PvP',
        '01234567'
      ])
    );
    expect(container.querySelector('img')?.getAttribute('src')).toBe(
      '/catalog/' + art
    );
    expect(fetched).toEqual(['/catalog/index.json']);
  });

  it('names cards and encounters from Chinese Card Text and opens detail with enchantments', async () => {
    await render('zh', 'zh-names', [
      input('RADAR'),
      input('AILA'),
      input('SWORD')
    ]);
    await vi.waitFor(() =>
      expect(names()).toEqual(['雷达模块', '爱伊拉', 'Sword'])
    );
    await act(async () =>
      container.querySelector<HTMLElement>('.bpp-card')!.click()
    );
    const dialog = document.querySelector('dialog')!;
    expect(dialog.querySelector('h2')?.textContent).toBe('雷达模块');
    expect(dialog.textContent).toContain('闪亮');
  });

  it('uses localized socket-effect Card Text for a known template before falling back', async () => {
    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/catalog/', revision: 'socket' }}
          locale="zh"
        >
          <SocketCardProbe />
        </CardCatalog>
      )
    );
    await vi.waitFor(() =>
      expect(
        container.querySelector('.bpp-card')?.getAttribute('aria-label')
      ).toContain('音符 D（护盾）')
    );
    await act(async () =>
      container.querySelector<HTMLElement>('.bpp-card')?.click()
    );
    await vi.waitFor(() => {
      const dialog = document.querySelector('dialog');
      expect(dialog?.textContent).toContain('10%');
      expect(dialog?.textContent).toContain('护盾');
    });
  });

  it('uses the catalog attribute icon alongside the note label', async () => {
    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/catalog/', revision: 'socket-icon' }}
          locale="zh"
        >
          <SocketBoardProbe />
        </CardCatalog>
      )
    );
    await vi.waitFor(() =>
      expect(
        container.querySelector('.bpp-socket-effect-icon-image')
      ).not.toBeNull()
    );
    expect(
      container
        .querySelector<HTMLImageElement>('.bpp-socket-effect-icon-image')
        ?.getAttribute('src')
    ).toBe('/catalog/' + art);
    expect(
      container.querySelector('.bpp-socket-effect-note')?.textContent
    ).toBe('♪ D');
  });

  it('keeps catalog names consistent with localized socket-effect titles', async () => {
    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/catalog/', revision: 'socket-names' }}
          locale="zh"
        >
          <SocketNameProbe />
        </CardCatalog>
      )
    );
    await vi.waitFor(() =>
      expect(container.querySelector('[data-stove]')).not.toBeNull()
    );
    expect(
      container.querySelector('[data-stove]')?.getAttribute('data-stove')
    ).toBe('火位');
    expect(
      container.querySelector('[data-cooler]')?.getAttribute('data-cooler')
    ).toBe('冰位');
  });

  it('resolves portrait and emblem hero icons with alias normalization and rejects unsafe paths', async () => {
    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/catalog/', revision: 'heroes' }}
          locale="zh"
        >
          <HeroProbe />
        </CardCatalog>
      )
    );
    await vi.waitFor(() =>
      expect(
        container
          .querySelector('[data-portrait]')
          ?.getAttribute('data-portrait')
      ).toBe('/catalog/' + art)
    );
    expect(
      container.querySelector('[data-emblem]')?.getAttribute('data-emblem')
    ).toBe('/catalog/fedcba9876543210fedc.webp');
    expect(
      container.querySelector('[data-bad]')?.getAttribute('data-bad')
    ).toBe('');
    expect(
      container.querySelector('[data-burn]')?.getAttribute('data-burn')
    ).toBe('/catalog/' + art);
    expect(
      container.querySelector('[data-bad-icon]')?.getAttribute('data-bad-icon')
    ).toBe('');
  });

  it('does not use a file name outside the catalog', async () => {
    await render('en', 'bad-name', [input('BAD')]);
    await vi.waitFor(() => expect(fetched).toContain('/catalog/index.json'));
    expect(container.querySelector('img')).toBeNull();
  });

  it('reads a new index when the revision changes', async () => {
    await render('en', 'first', [input('SWORD')]);
    await vi.waitFor(() => expect(names()).toEqual(['Sword']));
    files['index.json'] = {
      version: 4,
      cards: {},
      names: { SWORD: 'Renamed Sword' }
    };
    await render('en', 'second', [input('SWORD')]);
    await vi.waitFor(() => expect(names()).toEqual(['Renamed Sword']));
  });

  it('retries a failed index fetch after remounting', async () => {
    const saved = files['index.json'];
    delete files['index.json'];
    await render('en', 'retry-case', [input('SWORD')]);
    await vi.waitFor(() => expect(fetched).toEqual(['/catalog/index.json']));
    expect(names()).toEqual(['SWORD']);

    await act(async () => root.render(null));
    files['index.json'] = saved;
    await render('en', 'retry-case', [input('SWORD')]);
    await vi.waitFor(() => expect(names()).toEqual(['Sword']));
    expect(fetched).toEqual(['/catalog/index.json', '/catalog/index.json']);
  });

  it('isolates custom clients, uses custom fetch, and clears cached entries', async () => {
    let calls = 0;
    let title = 'First Sword';
    const client = createCardCatalogClient({
      fetch: async () => {
        calls += 1;
        return Response.json({
          version: 4,
          cards: {},
          names: { SWORD: title }
        });
      }
    });
    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/custom/', revision: 'v1' }}
          locale="en"
          client={client}
        >
          <Cards cards={[input('SWORD')]} />
        </CardCatalog>
      )
    );
    await vi.waitFor(() => expect(names()).toEqual(['First Sword']));
    expect(calls).toBe(1);
    expect(fetched).toEqual([]);

    await act(async () => root.render(null));
    title = 'Refreshed Sword';
    client.clear();
    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/custom/', revision: 'v1' }}
          locale="en"
          client={client}
        >
          <Cards cards={[input('SWORD')]} />
        </CardCatalog>
      )
    );
    await vi.waitFor(() => expect(names()).toEqual(['Refreshed Sword']));
    expect(calls).toBe(2);
  });

  it('refreshes active catalog subscriptions when the client is cleared', async () => {
    let calls = 0;
    let title = 'Active Sword';
    const client = createCardCatalogClient({
      fetch: async () => {
        calls += 1;
        return Response.json({
          version: 4,
          cards: {},
          names: { SWORD: title }
        });
      }
    });

    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/active-clear/' }}
          locale="en"
          client={client}
        >
          <Cards cards={[input('SWORD')]} />
        </CardCatalog>
      )
    );
    await vi.waitFor(() => expect(names()).toEqual(['Active Sword']));

    title = 'Refreshed Active Sword';
    client.clear();
    await vi.waitFor(() => expect(names()).toEqual(['Refreshed Active Sword']));
    expect(calls).toBe(2);
  });

  it('resolves cardChrome for native frames and stats while keeping CSS fallback for named cards and frame=css', async () => {
    const frameFile = '11111111111111111111.webp';
    const skillFrameFile = '22222222222222222222.webp';
    const gemFile = '33333333333333333333.webp';
    const ammoBarFile = '44444444444444444444.webp';
    const pipGlowFile = '55555555555555555555.webp';
    const pipEmptyFile = '66666666666666666666.webp';
    const multicastFile = '77777777777777777777.webp';
    const client = createCardCatalogClient({
      fetch: async () =>
        Response.json({
          version: 4,
          cards: { sword: art, keen: art },
          names: { sword: 'Sword', keen: 'Keen Eye' },
          cardChrome: {
            'frame-diamond-3': frameFile,
            'frame-gold-skill': skillFrameFile,
            'gem-damage': gemFile,
            'ammo-bar': ammoBarFile,
            'ammo-pip-glow': pipGlowFile,
            'ammo-pip-empty': pipEmptyFile,
            'multicast-plate': multicastFile,
            bad: '../escape.webp'
          }
        })
    });

    await act(async () =>
      root.render(
        <CardCatalog
          source={{ base: '/chrome/', revision: 'v1' }}
          locale="zh"
          preloadLocaleText={false}
          client={client}
        >
          <ChromeProbe />
        </CardCatalog>
      )
    );
    await vi.waitFor(() =>
      expect(
        container.querySelector('.bpp-card[data-frame="native"]')
      ).not.toBeNull()
    );
    expect(
      container
        .querySelector('[data-bad-chrome]')
        ?.getAttribute('data-bad-chrome')
    ).toBe('');
    const tiles = container.querySelectorAll('.bpp-card');
    expect(tiles[0]?.getAttribute('data-frame')).toBe('native');
    expect(tiles[0]?.getAttribute('aria-description')).toBe(
      '伤害 35、多重释放 ×2、弹药 2/3'
    );
    expect(tiles[0]?.querySelector('img')?.getAttribute('src')).toBe(
      '/chrome/' + art
    );
    expect(
      tiles[0]?.querySelector('.bpp-card-frame')?.getAttribute('src')
    ).toBe('/chrome/' + frameFile);
    expect(
      tiles[0]?.querySelector('.bpp-card-gem')?.getAttribute('data-textured')
    ).toBe('true');
    expect(
      tiles[0]?.querySelector('.bpp-card-multicast-bg')?.getAttribute('src')
    ).toBe('/chrome/' + multicastFile);
    expect(tiles[0]?.querySelectorAll('.bpp-card-ammo-pip')).toHaveLength(3);
    expect(tiles[1]?.getAttribute('data-frame')).toBeNull();
    expect(tiles[2]?.getAttribute('data-frame')).toBeNull();
    const skillTiles = container.querySelectorAll('.bpp-skill-tile');
    expect(skillTiles[0]?.getAttribute('data-frame')).toBe('native');
    expect(
      skillTiles[0]?.querySelector('.bpp-skill-frame')?.getAttribute('src')
    ).toBe('/chrome/' + skillFrameFile);
    expect(skillTiles[1]?.getAttribute('data-frame')).toBeNull();
  });
});

function CoveredSockets() {
  const { card } = useCardCatalog();
  const item = {
    ...card(input('radar')),
    size: 3 as const,
    slot: 0,
    id: 'large'
  };
  const effect = (templateId: string, slot: number) => ({
    ...card(input(templateId, { type: 'SocketEffect', enchant: null })),
    id: String(slot),
    size: 1 as const,
    slot
  });
  return (
    <Board
      emptyLabel=""
      missingLabel=""
      cards={[
        item,
        effect(stove, 0),
        effect(stove, 1),
        { ...item, id: 'off', slot: 3, socketFx: null },
        { ...item, id: 'override', slot: 6, socketFx: 'chilled' }
      ]}
      socketEffects={[
        effect(cooler, 2),
        effect(stove, 3),
        effect(stove, 7),
        effect(cooler, 9)
      ]}
    />
  );
}

it('derives distinct covered sockets, respects overrides and stays lazy offscreen', async () => {
  const heated = 'fx-aaaaaaaaaaaaaaaaaaaa.json';
  const chilled = 'fx-bbbbbbbbbbbbbbbbbbbb.json';
  files['index.json'] = {
    version: 4,
    cards: {},
    socketFx: { heated, chilled }
  };
  await act(async () =>
    root.render(
      <CardCatalog locale="en" source={{ base: '/fx/' }}>
        <CoveredSockets />
      </CardCatalog>
    )
  );
  const cards = Array.from(container.querySelectorAll('.bpp-board-card'));
  expect(
    cards.map((c) => c.querySelectorAll('.bpp-card-socket-fx').length)
  ).toEqual([2, 0, 1]);
  expect(
    container.querySelectorAll('.bpp-board-slot .bpp-card-socket-fx')
  ).toHaveLength(0);
  expect(
    container.querySelector('.bpp-board-socket-slot[data-slot="9"]')
  ).toBeTruthy();
  expect(fetched).toEqual(['/fx/index.json']);
});
