// @vitest-environment jsdom

import { act, StrictMode, type ReactNode } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { renderToStaticMarkup } from 'react-dom/server';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  it,
  vi
} from 'vite-plus/test';
import { Button, Dialog, StatusPanel } from '../src/index';
import { cardTiers } from '../src/game/catalog-keys';
import { CardStatsOverlay } from '../src/game/CardStats';
import {
  CardChip,
  CardDetail,
  CardTile,
  CardText,
  type CardTextLine,
  SkillStrip
} from '../src/game/index';

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  // jsdom has no modal dialog; model only the open flag the component reads.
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
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  vi.unstubAllGlobals();
});

/** Escape on a modal dialog fires `cancel`. */
function escape() {
  container
    .querySelector('dialog')
    ?.dispatchEvent(new Event('cancel', { cancelable: true }));
}

async function render(node: ReactNode) {
  await act(async () => root.render(<StrictMode>{node}</StrictMode>));
}

describe('Button', () => {
  it('blocks a busy button and names it busy', () => {
    const html = renderToStaticMarkup(<Button busy>Install</Button>);
    expect(html).toContain('disabled=""');
    expect(html).toContain('aria-busy="true"');
    expect(html).toContain('type="button"');
  });

  it('keeps a disabled link out of the tab order and ignores its clicks', async () => {
    const onClick = vi.fn();
    await render(
      <Button href="https://example.com" disabled onClick={onClick}>
        Open
      </Button>
    );
    const link = container.querySelector('a');
    expect(link?.getAttribute('aria-disabled')).toBe('true');
    expect(link?.getAttribute('tabindex')).toBe('-1');
    const event = new MouseEvent('click', { bubbles: true, cancelable: true });
    await act(async () => link?.dispatchEvent(event));
    expect(onClick).not.toHaveBeenCalled();
    expect(event.defaultPrevented).toBe(true);
  });
});

describe('StatusPanel', () => {
  it('titles the panel at the requested level, a page title at level 1', () => {
    expect(
      renderToStaticMarkup(<StatusPanel kind="empty" title="Nothing" />)
    ).toContain('<h2 class="bpp-status-panel-title">Nothing</h2>');
    expect(
      renderToStaticMarkup(
        <StatusPanel kind="not-found" title="Lost" headingLevel={1} />
      )
    ).toContain('<h1 class="bpp-status-panel-title is-page">Lost</h1>');
  });

  it('names the loading mark as a progress bar when given a label', () => {
    const html = renderToStaticMarkup(
      <StatusPanel
        kind="loading"
        title="Loading"
        progressLabel="Loading data"
      />
    );
    expect(html).toContain('role="progressbar"');
    expect(html).toContain('aria-label="Loading data"');
  });
});

describe('Dialog', () => {
  it('locks page scroll while open and returns focus to its opener', async () => {
    const opener = document.createElement('button');
    document.body.append(opener);
    opener.focus();

    await render(
      <Dialog onClose={() => undefined} labelledBy="t">
        <button type="button">Inside</button>
      </Dialog>
    );
    expect(container.querySelector('dialog')?.open).toBe(true);
    expect(document.body.style.overflow).toBe('hidden');
    container.querySelector<HTMLButtonElement>('dialog button')?.focus();

    await act(async () => root.render(<StrictMode>{null}</StrictMode>));
    expect(document.body.style.overflow).toBe('');
    expect(document.activeElement).toBe(opener);
    opener.remove();
  });

  it('closes on Escape unless dismissal is off', async () => {
    const onClose = vi.fn();

    await render(
      <Dialog onClose={onClose} dismissible={false}>
        <p>Busy</p>
      </Dialog>
    );
    await act(async () => escape());
    expect(onClose).not.toHaveBeenCalled();

    await render(
      <Dialog onClose={onClose}>
        <p>Idle</p>
      </Dialog>
    );
    await act(async () => escape());
    expect(onClose).toHaveBeenCalledOnce();
  });
});

function lineText(value: CardTextLine) {
  container.innerHTML = renderToStaticMarkup(
    <CardText line={value} unavailable="Unavailable" />
  );
  return container.textContent;
}

describe('Card Text', () => {
  const line: CardTextLine = {
    id: 0,
    available: true,
    resolved: 'full',
    tiers: ['Silver', 'Gold', 'Diamond'],
    segments: [
      {
        token: '{ability.0}',
        tiers: { Silver: 4, Gold: 8, Diamond: 12 },
        unit: 'percent'
      },
      { text: '% ' },
      { keyword: 'Crit Chance', label: '暴击率' }
    ]
  };
  it('keeps percent signs, localized keywords and the captured tier', async () => {
    await render(
      <CardText line={line} tier="Gold" unavailable="Unavailable" />
    );
    expect(container.textContent).toBe('4%»8%»12% 暴击率');
    expect(container.querySelector('strong.bpp-tier-gold')?.textContent).toBe(
      '8%'
    );
    expect(
      container.querySelector('.bpp-keyword-crit-chance')?.textContent
    ).toBe('暴击率');
  });
  it('renders clean placeholders for unresolved tokens and strips runtime brackets', () => {
    const partial: CardTextLine = {
      ...line,
      resolved: 'partial',
      segments: [{ token: '{aura.9}', tiers: { Gold: 1 } }]
    };
    expect(lineText(partial)).toBe('?»1»?');
    expect(
      lineText({
        ...line,
        resolved: 'none',
        segments: [{ text: 'Duration ' }, { token: '{aura.9}' }]
      })
    ).toBe('Duration ?');
    expect(
      lineText({
        ...line,
        resolved: 'partial',
        segments: [
          { text: '你的' },
          { keyword: 'Enraged', label: '暴怒' },
          { text: '时间缩短' },
          { token: '{aura.8}', tiers: { Silver: 1, Gold: 1, Diamond: 1 } },
          { text: '秒 [总持续时间：' },
          { token: '{aura.9}' },
          { text: ']' }
        ]
      })
    ).toBe('你的暴怒时间缩短1秒');
    expect(
      lineText({
        ...line,
        resolved: 'none',
        segments: [{ text: '+' }, { token: '{aura.0}' }, { text: '%' }]
      })
    ).toBe('+?%');
    expect(
      lineText({ ...line, available: false, resolved: 'none', segments: [] })
    ).toBe('Unavailable');
  });

  it('splits literal \\n\\n and real newlines into paragraphs and line breaks', async () => {
    await render(
      <CardText
        line={{
          id: 1,
          available: true,
          resolved: 'full',
          tiers: ['Bronze', 'Silver'],
          segments: [
            { text: '造成' },
            { token: '{ability.1}', tiers: { Bronze: 10, Silver: 20 } },
            { keyword: 'Damage', label: '伤害' },
            { text: '\\n\\n获得' },
            { token: '{ability.2}', tiers: { Bronze: 10, Silver: 20 } },
            { keyword: 'Shield', label: '护盾' },
            { text: '\n附加说明' }
          ]
        }}
        tier="Bronze"
        unavailable="Unavailable"
      />
    );
    const paragraphs = container.querySelectorAll('p.bpp-effect-line');
    expect(paragraphs).toHaveLength(2);
    expect(paragraphs[0]?.textContent).toBe('造成10»20伤害');
    expect(paragraphs[1]?.textContent).toBe('获得10»20护盾附加说明');
    expect(paragraphs[1]?.querySelectorAll('br')).toHaveLength(1);
    expect(container.textContent).not.toContain('\\n');
  });

  it('normalizes inflected keywords, styles Rage/Destroy, and appends missing stat labels', async () => {
    await render(
      <CardText
        line={{
          id: 2,
          available: true,
          resolved: 'full',
          tiers: ['Silver', 'Gold'],
          segments: [
            { text: '当你进入' },
            { keyword: 'Enraged', label: '暴怒' },
            { text: '或' },
            { keyword: 'Destroys', label: '摧毁' },
            { text: '时，获得' },
            {
              token: '{ability.0}',
              keyword: 'Poison',
              unit: 'number',
              tiers: { Silver: 3, Gold: 6 }
            },
            { text: '和' },
            { keyword: 'Damages', label: '造成伤害' }
          ]
        }}
        tier="Silver"
        unavailable="Unavailable"
        keywords={{
          poison: { label: '剧毒', description: '每秒造成剧毒伤害' },
          enraged: { label: '暴怒', description: '暴怒状态' }
        }}
      />
    );
    expect(container.querySelector('.bpp-keyword-enraged')?.textContent).toBe(
      '暴怒'
    );
    expect(
      container.querySelector('.bpp-keyword-enraged')?.getAttribute('title')
    ).toBe('暴怒状态');
    expect(container.querySelector('.bpp-keyword-destroy')?.textContent).toBe(
      '摧毁'
    );
    expect(container.querySelector('.bpp-keyword-damage')?.textContent).toBe(
      '造成伤害'
    );
    expect(container.querySelector('.bpp-keyword-poison')?.textContent).toBe(
      '剧毒'
    );
    expect(container.textContent).toBe(
      '当你进入暴怒或摧毁时，获得3»6 剧毒和造成伤害'
    );
  });

  it('does not append an inferred stat label when plain text already names it', async () => {
    await render(
      <CardText
        line={{
          id: 3,
          available: true,
          resolved: 'full',
          tiers: ['Bronze', 'Silver'],
          segments: [
            { text: 'Deal ' },
            {
              token: '{ability.0}',
              keyword: 'Damage',
              unit: 'number',
              tiers: { Bronze: 10, Silver: 20 }
            },
            { text: ' damage' }
          ]
        }}
        tier="Bronze"
        unavailable="Unavailable"
        keywords={{
          damage: { label: 'Damage', description: null }
        }}
      />
    );
    expect(container.textContent).toBe('Deal 10»20 damage');
    expect(container.querySelector('.bpp-keyword-damage')).toBeNull();
  });

  it('infers localized Tempo labels without duplicating existing text', async () => {
    const base = {
      id: 8,
      available: true as const,
      resolved: 'full' as const,
      tiers: ['Bronze'] as const,
      segments: [
        { token: '{TempoCost}', tiers: { Bronze: 4 }, keyword: 'Tempo' }
      ]
    } satisfies CardTextLine;
    await render(
      <CardText
        line={base}
        tier="Bronze"
        unavailable="Unavailable"
        keywords={{ tempo: { label: 'Tempo', description: null } }}
      />
    );
    expect(container.textContent).toBe('4 Tempo');

    await render(
      <CardText
        line={{
          ...base,
          segments: [
            { token: '{TempoCost}', tiers: { Bronze: 1 }, keyword: 'Tempo' },
            { text: ' 节奏' }
          ]
        }}
        tier="Bronze"
        unavailable="Unavailable"
        keywords={{ tempo: { label: '节奏', description: null } }}
      />
    );
    expect(container.textContent).toBe('1 节奏');
  });
});

describe('Card Detail quests and intrinsic stats', () => {
  const card = {
    name: 'Quest Card',
    art: null,
    tier: 'Gold' as const,
    tierLabel: 'Gold',
    enchant: null,
    enchantLabel: ''
  };
  const labels = {
    sizes: { Medium: 'Medium' },
    enchantments: 'Enchantments',
    allEnchantments: 'Show all',
    cooldown: 'Cooldown',
    ammo: 'Ammo',
    crit: 'Crit',
    multicast: 'Multicast',
    lifesteal: 'Lifesteal',
    quests: 'Quests',
    questOr: 'or',
    seconds: 's',
    unavailable: 'Unavailable'
  };
  const enchantLabels = {
    Deadly: '',
    Ethereal: '',
    Fiery: '',
    Golden: '',
    Heavy: '',
    Icy: '',
    Mystical: '',
    Obsidian: '',
    Radiant: '',
    Restorative: '',
    Shielded: '',
    Shiny: '',
    Tiny: '',
    Toxic: '',
    Turbo: '',
    Mossy: ''
  };
  const definition = {
    title: 'Quest Card',
    size: 'Medium',
    startingTier: 'Bronze' as const,
    attributes: { Gold: { Lifesteal: 100 } },
    tags: [],
    lines: [],
    quests: [
      {
        entries: [
          {
            condition: [detailLine(0, 'Sell Food')],
            reward: [detailLine(0, 'Gain Damage')]
          },
          {
            condition: [detailLine(1, 'Buy Tools')],
            reward: [detailLine(1, 'Gain Shield')]
          }
        ]
      }
    ],
    enchantments: {}
  };

  it('renders single and branch quests in preview and full detail', async () => {
    await render(
      <CardDetail
        card={card}
        definition={definition}
        labels={labels}
        tagLabels={{}}
        tierLabels={{}}
        enchantLabels={enchantLabels}
        preview
      />
    );
    expect(container.querySelectorAll('.bpp-detail-quests')).toHaveLength(1);
    expect(container.querySelectorAll('.bpp-detail-quest-or')).toHaveLength(1);
    expect(container.querySelector('.bpp-detail-effects')).toBeNull();
    expect(
      container.querySelector('.bpp-detail-quest-condition')?.textContent
    ).toBe('ConditionSell Food');
    expect(
      container.querySelector('.bpp-detail-quest-reward')?.textContent
    ).toBe('RewardGain Damage');
    expect(container.textContent).toContain('or');

    await render(
      <CardDetail
        card={card}
        definition={{
          ...definition,
          lines: [detailLine(0, 'First'), detailLine(1, 'Second')],
          quests: [
            {
              entries: [
                {
                  condition: [detailLine(2, 'Use Food')],
                  reward: [detailLine(2, 'Gain Gold')]
                }
              ]
            }
          ]
        }}
        labels={{ ...labels, questCondition: 'When', questReward: 'Then' }}
        tagLabels={{}}
        tierLabels={{}}
        enchantLabels={enchantLabels}
      />
    );
    expect(
      container.querySelectorAll('.bpp-detail-effects > div')
    ).toHaveLength(2);
    expect(
      container.querySelector('.bpp-detail-quest-condition')?.textContent
    ).toBe('WhenUse Food');
    expect(
      container.querySelector('.bpp-detail-quest-reward')?.textContent
    ).toBe('ThenGain Gold');
    expect(container.querySelectorAll('.bpp-detail-quest-or')).toHaveLength(0);
  });

  it('shows the intrinsic Lifesteal badge without printing its boolean value', async () => {
    await render(
      <CardDetail
        card={card}
        definition={definition}
        labels={labels}
        tagLabels={{}}
        tierLabels={{}}
        enchantLabels={enchantLabels}
      />
    );
    expect(container.querySelector('.bpp-detail-stats')?.textContent).toContain(
      'Lifesteal'
    );
    expect(
      container.querySelector('.bpp-detail-stats')?.textContent
    ).not.toContain('100');
  });
});

it('renders tier-scaled cooldown and ammo in canonical tier order even when tier is null', async () => {
  const baseDef = {
    title: '信使麻雀',
    size: 'Small',
    startingTier: 'Silver' as const,
    attributes: {
      Diamond: { CooldownMax: 4000, AmmoMax: 3, CritChance: 25, Multicast: 2 },
      Gold: { CooldownMax: 5000, AmmoMax: 2, CritChance: 10, Multicast: 2 },
      Silver: { CooldownMax: 6000, AmmoMax: 1, Multicast: 1 }
    },
    tags: [],
    lines: [],
    enchantments: {}
  };
  const labels = {
    sizes: { Small: '小型' },
    enchantments: '附魔',
    allEnchantments: '显示全部附魔',
    cooldown: '冷却',
    ammo: '弹药',
    crit: '暴击',
    multicast: '多重释放',
    seconds: '秒',
    unavailable: '暂无'
  };
  const enchantLabels = {
    Deadly: '',
    Ethereal: '',
    Fiery: '',
    Golden: '',
    Heavy: '',
    Icy: '',
    Mystical: '',
    Obsidian: '',
    Radiant: '',
    Restorative: '',
    Shielded: '',
    Shiny: '',
    Tiny: '',
    Toxic: '',
    Turbo: '',
    Mossy: ''
  };
  await render(
    <CardDetail
      card={{
        name: '信使麻雀',
        art: null,
        tier: 'Gold',
        tierLabel: '黄金',
        enchant: null,
        enchantLabel: ''
      }}
      definition={baseDef}
      tagLabels={{}}
      labels={labels}
      tierLabels={{ Silver: '白银', Gold: '黄金', Diamond: '钻石' }}
      enchantLabels={enchantLabels}
    />
  );
  const statsText = container.querySelector('.bpp-detail-stats')?.textContent;
  expect(statsText).toContain('冷却 6»5»4 秒');
  expect(statsText).toContain('弹药 1»2»3');
  expect(statsText).toContain('暴击 10»25%');
  expect(statsText).toContain('多重释放 ×1»×2»×2');
  expect(
    container.querySelector('.bpp-detail-stats strong.bpp-tier-gold')
      ?.textContent
  ).toBe('5');

  await render(
    <CardDetail
      card={{
        name: '信使麻雀',
        art: null,
        tier: null,
        tierLabel: '',
        enchant: null,
        enchantLabel: ''
      }}
      definition={baseDef}
      tagLabels={{}}
      labels={labels}
      tierLabels={{ Silver: '白银', Gold: '黄金', Diamond: '钻石' }}
      enchantLabels={enchantLabels}
    />
  );
  expect(container.querySelector('.bpp-detail-stats')?.textContent).toContain(
    '冷却 6»5»4 秒'
  );
  expect(container.querySelector('.bpp-detail-stats strong')).toBeNull();

  const checkCrit = async (value?: number) => {
    await render(
      <CardDetail
        card={{
          name: '信使麻雀',
          art: null,
          tier: 'Gold',
          tierLabel: '黄金',
          enchant: null,
          enchantLabel: ''
        }}
        definition={{ ...baseDef, attributes: { Gold: { CritChance: value } } }}
        tagLabels={{}}
        labels={labels}
        tierLabels={{ Gold: '黄金' }}
        enchantLabels={enchantLabels}
      />
    );
    expect(container.querySelector('.bpp-detail-stats')?.textContent).toBe(
      value ? '暴击 15%' : undefined
    );
  };
  await checkCrit(15);
  await checkCrit(0);
  await checkCrit();
});

const tags = (selector: string) =>
  [...container.querySelectorAll(`${selector} .bpp-detail-tags li`)].map(
    (tag) => tag.textContent
  );

const detailLine = (id: number, text: string): CardTextLine => ({
  id,
  available: true,
  resolved: 'full',
  tiers: ['Bronze', 'Silver', 'Gold'],
  segments: [{ text }]
});

it('keeps the card’s Weapon tag and omits it from the Obsidian effect', async () => {
  await render(
    <CardDetail
      card={{
        name: '雷达',
        art: null,
        tier: null,
        tierLabel: '',
        enchant: 'Obsidian',
        enchantLabel: '黑曜石'
      }}
      definition={{
        title: '雷达',
        size: 'Medium',
        startingTier: 'Silver',
        attributes: {},
        tags: ['Tech', 'Weapon', 'Relic'],
        lines: [],
        enchantments: {
          Obsidian: { tags: ['Weapon', 'Tech', 'Relic'], lines: [] }
        }
      }}
      tagLabels={{ Tech: '科技', Weapon: '武器' }}
      labels={{
        sizes: { Medium: '中型' },
        enchantments: '附魔',
        allEnchantments: '',
        cooldown: '',
        ammo: '',
        seconds: '',
        unavailable: ''
      }}
      tierLabels={{}}
      enchantLabels={{
        Deadly: '',
        Ethereal: '',
        Fiery: '',
        Golden: '',
        Heavy: '',
        Icy: '',
        Mystical: '',
        Obsidian: '黑曜石',
        Radiant: '',
        Restorative: '',
        Shielded: '',
        Shiny: '',
        Tiny: '',
        Toxic: '',
        Turbo: '',
        Mossy: ''
      }}
    />
  );
  expect(tags('header')).toEqual(['中型', '科技', '武器']);
  expect(tags('.bpp-detail-enchant')).toEqual(['科技']);
});

it('shows the reduced size on Tiny Medium and Large cards in CardDetail', async () => {
  const enchantLabels = {
    Deadly: '',
    Ethereal: '',
    Fiery: '',
    Golden: '',
    Heavy: '',
    Icy: '',
    Mystical: '',
    Obsidian: '',
    Radiant: '',
    Restorative: '',
    Shielded: '',
    Shiny: '',
    Tiny: '迷你',
    Toxic: '',
    Turbo: '',
    Mossy: ''
  };
  const labels = {
    sizes: { Small: '小型', Medium: '中型', Large: '大型' },
    enchantments: '附魔',
    allEnchantments: '',
    cooldown: '',
    ammo: '',
    seconds: '',
    unavailable: ''
  };
  await render(
    <CardDetail
      card={{
        name: '降落伞',
        art: 'parachute.webp',
        tier: 'Diamond',
        tierLabel: '钻石',
        enchant: 'Tiny',
        enchantLabel: '迷你'
      }}
      definition={{
        title: '降落伞',
        size: 'Medium',
        startingTier: 'Diamond',
        attributes: {},
        tags: [],
        lines: [],
        enchantments: {}
      }}
      tagLabels={{}}
      labels={labels}
      tierLabels={{}}
      enchantLabels={enchantLabels}
    />
  );
  expect(
    container.querySelector('.bpp-detail-art')?.getAttribute('data-size')
  ).toBe('1');
  expect(tags('header')).toEqual(['小型']);
  expect(
    container.querySelector('.bpp-detail-title-row > h2 + .bpp-enchant')
      ?.textContent
  ).toBe('迷你');
  expect(container.querySelector('header .bpp-tier-label')?.textContent).toBe(
    '钻石'
  );

  await render(
    <CardDetail
      card={{
        name: '霜绝祭坛',
        art: 'altar.webp',
        tier: 'Legendary',
        tierLabel: '传奇',
        enchant: 'Tiny',
        enchantLabel: '迷你',
        size: 2
      }}
      definition={{
        title: '霜绝祭坛',
        size: 'Large',
        startingTier: 'Legendary',
        attributes: {},
        tags: [],
        lines: [],
        enchantments: {}
      }}
      tagLabels={{}}
      labels={labels}
      tierLabels={{}}
      enchantLabels={enchantLabels}
    />
  );
  expect(
    container.querySelector('.bpp-detail-art')?.getAttribute('data-size')
  ).toBe('2');
  expect(tags('header')).toEqual(['中型']);
});

it('supports controlled showAllEnchantments without touching localStorage', async () => {
  const getItem = vi.spyOn(Storage.prototype, 'getItem');
  const setItem = vi.spyOn(Storage.prototype, 'setItem');
  const onChange = vi.fn();
  const baseProps = {
    card: {
      name: '雷达',
      art: null,
      tier: null,
      tierLabel: '',
      enchant: 'Obsidian' as const,
      enchantLabel: '黑曜石'
    },
    definition: {
      title: '雷达',
      size: 'Medium',
      startingTier: 'Silver' as const,
      attributes: {},
      tags: [],
      lines: [],
      enchantments: {
        Obsidian: { tags: [], lines: [] },
        Shiny: { tags: [], lines: [] }
      }
    },
    tagLabels: {},
    labels: {
      sizes: { Medium: '中型' },
      enchantments: '附魔',
      allEnchantments: '全部附魔',
      cooldown: '',
      ammo: '',
      seconds: '',
      unavailable: ''
    },
    tierLabels: {},
    enchantLabels: {
      Deadly: '',
      Ethereal: '',
      Fiery: '',
      Golden: '',
      Heavy: '',
      Icy: '',
      Mystical: '',
      Obsidian: '黑曜石',
      Radiant: '',
      Restorative: '',
      Shielded: '',
      Shiny: '闪亮',
      Tiny: '',
      Toxic: '',
      Turbo: '',
      Mossy: ''
    }
  };

  await render(
    <CardDetail
      {...baseProps}
      showAllEnchantments={false}
      onShowAllEnchantmentsChange={onChange}
    />
  );
  expect(container.querySelectorAll('.bpp-detail-enchant')).toHaveLength(1);
  const toggle = container.querySelector<HTMLInputElement>(
    '.bpp-detail-toggle input'
  )!;
  expect(toggle.checked).toBe(false);
  await act(async () => toggle.click());
  expect(onChange).toHaveBeenCalledWith(true);

  await render(
    <CardDetail
      {...baseProps}
      showAllEnchantments
      onShowAllEnchantmentsChange={onChange}
    />
  );
  expect(container.querySelectorAll('.bpp-detail-enchant')).toHaveLength(2);
  expect(getItem).not.toHaveBeenCalled();
  expect(setItem).not.toHaveBeenCalled();
  getItem.mockRestore();
  setItem.mockRestore();
});

describe('CardTile', () => {
  it('keeps the accessible enchantment and change marker without a material', () => {
    const html = renderToStaticMarkup(
      <CardTile
        card={{
          name: 'Tambourine',
          art: 'badge.webp',
          tier: 'Silver',
          tierLabel: 'Silver',
          enchant: 'Shiny',
          enchantLabel: 'Shiny',
          change: 'tier-up'
        }}
      />
    );
    expect(html).toContain('title="Tambourine · Silver · Shiny"');
    expect(html).toContain('data-change="tier-up"');
    expect(html).toContain('>Shiny</span>');
    expect(html).not.toContain('<canvas');
  });

  it('tags multi-digit gem values and non-compact ammo pip counts in native stats overlay', () => {
    const html = renderToStaticMarkup(
      <CardStatsOverlay
        mode="native"
        stats={{
          gems: [
            { kind: 'damage', value: 2000 },
            { kind: 'heal', value: 150 },
            { kind: 'burn', value: 8 }
          ],
          ammo: { current: 3, max: 5 }
        }}
      />
    );
    expect(html).toContain('data-count="3"');
    expect(html).toContain('data-digits="4">2000<');
    expect(html).toContain('data-digits="3">150<');
    expect(html).toContain('class="bpp-card-gem-value">8<');
    expect(html).toContain('data-pips="5"');
  });

  it('renders round skill art on CardChip and suppresses native title when preview is provided', () => {
    const html = renderToStaticMarkup(
      <CardChip
        card={{
          name: 'Keen Eye',
          art: 'skill.webp',
          tier: 'Gold',
          tierLabel: 'Gold',
          enchant: null,
          enchantLabel: '',
          isSkill: true,
          preview: () => <span>Preview</span>
        }}
        title="Keen Eye"
      />
    );
    expect(html).toContain('data-skill="true"');
    expect(html).toContain('aria-label="Keen Eye"');
    expect(html).not.toContain('title="Keen Eye"');
  });

  it('orders tiers and ranks skills stably without changing the input', async () => {
    expect(cardTiers).toEqual([
      'Bronze',
      'Silver',
      'Gold',
      'Diamond',
      'Legendary'
    ]);
    const cards = ([null, 'Bronze', 'Gold', 'Gold'] as const).map(
      (tier, index) => ({
        id: String(index),
        name: 'Skill ' + index,
        art: null,
        tier,
        tierLabel: tier ?? '',
        enchant: null,
        enchantLabel: ''
      })
    );
    await act(async () =>
      root.render(
        <SkillStrip
          cards={cards}
          label="Skills"
          emptyLabel=""
          missingLabel=""
        />
      )
    );
    expect(
      [...container.querySelectorAll('.bpp-skill-name')].map(
        (item) => item.textContent
      )
    ).toEqual(['Skill 2', 'Skill 3', 'Skill 1', 'Skill 0']);
    expect(cards.map((card) => card.id)).toEqual(['0', '1', '2', '3']);
  });

  it('leaves a plain skill on its illustration', () => {
    const html = renderToStaticMarkup(
      <SkillStrip
        cards={[
          {
            id: 'keen-eye',
            name: 'Keen Eye',
            art: 'skill.webp',
            tier: null,
            tierLabel: '',
            enchant: null,
            enchantLabel: ''
          }
        ]}
        label="Skills"
        emptyLabel=""
        missingLabel=""
      />
    );
    expect(html).toContain('skill.webp');
    expect(html).not.toContain('<canvas');
  });
});
