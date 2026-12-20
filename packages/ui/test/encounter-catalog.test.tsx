// @vitest-environment jsdom

import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, expect, test } from 'vite-plus/test';
import {
  CardCatalog,
  EncounterDetail,
  EncounterTile,
  MonsterDetail,
  cardStatsFromAttributes,
  createCardCatalogClient,
  formatEncounterText,
  resolveShopOfferPool,
  useCardCatalog,
  type CardDefinition,
  type CardFilterMeta,
  type EncounterDefinition
} from '../src/game/index';

let container: HTMLDivElement;
let root: Root;

function showModalStub(this: HTMLDialogElement) {
  this.setAttribute('open', '');
}

function closeStub(this: HTMLDialogElement) {
  this.removeAttribute('open');
}

beforeEach(() => {
  (
    globalThis as unknown as { IS_REACT_ACT_ENVIRONMENT?: boolean }
  ).IS_REACT_ACT_ENVIRONMENT = true;
  if (!HTMLDialogElement.prototype.showModal) {
    HTMLDialogElement.prototype.showModal = showModalStub;
  }
  if (!HTMLDialogElement.prototype.close) {
    HTMLDialogElement.prototype.close = closeStub;
  }
  container = document.createElement('div');
  document.body.appendChild(container);
  root = createRoot(container);
});

afterEach(() => {
  act(() => root.unmount());
  container.remove();
});

async function flush() {
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
  });
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
  });
}

function SampleEncounterTile() {
  const { card } = useCardCatalog();
  return (
    <EncounterTile
      encounter={card({
        templateId: 'mon-1',
        type: 'CombatEncounter',
        tier: 'Bronze',
        enchant: null
      })}
    />
  );
}

test('cardStatsFromAttributes extracts gems in game order, lifesteal, multicast, and ammo', () => {
  expect(cardStatsFromAttributes(undefined)).toBeUndefined();
  expect(cardStatsFromAttributes({ CooldownMax: 4000 })).toBeUndefined();
  expect(
    cardStatsFromAttributes({
      DamageAmount: 120,
      Lifesteal: 1,
      BurnApplyAmount: 8,
      ShieldApplyAmount: 30,
      HealAmount: 20,
      PoisonApplyAmount: 6,
      RegenApplyAmount: 4,
      Multicast: 2,
      AmmoMax: 3
    })
  ).toEqual({
    gems: [
      { kind: 'lifesteal', value: 120 },
      { kind: 'heal', value: 20 },
      { kind: 'shield', value: 30 },
      { kind: 'burn', value: 8 },
      { kind: 'poison', value: 6 },
      { kind: 'regen', value: 4 }
    ],
    multicast: 2,
    ammo: { current: 3, max: 3 }
  });
});

test('resolveShopOfferPool evaluates hero scope, hiddenTags, tags, and forced tiers', () => {
  const cards: Record<string, CardDefinition> = {
    'skill-freeze-van': {
      title: 'Cold Snap',
      type: 'Skill',
      size: 'Medium',
      heroes: ['Vanessa'],
      tags: [],
      startingTier: 'Silver',
      attributes: {},
      lines: [],
      enchantments: {}
    },
    'skill-freeze-doo': {
      title: 'Ice Core',
      type: 'Skill',
      size: 'Medium',
      heroes: ['Dooley'],
      tags: [],
      startingTier: 'Diamond',
      attributes: {},
      lines: [],
      enchantments: {}
    },
    'skill-retired': {
      title: 'Retired Skill',
      type: 'Skill',
      size: 'Medium',
      heroes: ['Vanessa'],
      tags: [],
      startingTier: 'Bronze',
      attributes: {},
      lines: [],
      enchantments: {}
    }
  };
  const meta: Record<string, CardFilterMeta> = {
    'skill-freeze-van': { hiddenTags: ['Freeze'] },
    'skill-freeze-doo': { hiddenTags: ['Freeze'] },
    'skill-retired': { hiddenTags: ['Freeze'], eligible: 'Never' }
  };
  const trainer: EncounterDefinition = {
    kind: 'trainer',
    title: 'Bjorn',
    tier: 'Gold',
    shop: {
      cardType: 'Skill',
      forcedTiers: ['Gold'],
      groups: [{ cardTypes: ['Skill'], hiddenTagsAny: ['Freeze'] }]
    }
  };
  const all = resolveShopOfferPool(trainer, cards, meta, null);
  expect(all.map((e) => [e.id, e.tier])).toEqual([
    ['skill-freeze-van', 'Gold']
  ]);
  expect(resolveShopOfferPool(trainer, cards, meta, 'Dooley')).toEqual([]);
});

test('CardCatalog lazily loads encounters on open and supports nested dialog back stack', async () => {
  const requests: string[] = [];
  const textFile = `text-zh-${'1'.repeat(20)}.json`;
  const encFile = `encounters-zh-${'2'.repeat(20)}.json`;
  const client = createCardCatalogClient({
    fetch: async (url) => {
      requests.push(url);
      if (url.endsWith('index.json')) {
        return new Response(
          JSON.stringify({
            version: 4,
            cards: { 'item-1': `${'a'.repeat(20)}.webp` },
            names: { 'mon-1': 'Pyro', 'item-1': 'Lighter' },
            text: { zh: textFile },
            encounters: { zh: encFile }
          })
        );
      }
      if (url.endsWith(textFile)) {
        return new Response(
          JSON.stringify({
            version: 2,
            locale: 'zh',
            cards: {
              'item-1': {
                title: '打火机',
                type: 'Item',
                size: 'Small',
                heroes: ['Vanessa'],
                tags: ['Tool'],
                startingTier: 'Bronze',
                attributes: { Bronze: { BurnApplyAmount: 4 } },
                lines: [],
                enchantments: {}
              }
            },
            enchantments: [],
            keywords: {},
            tagLabels: { Tool: '工具' },
            names: { 'mon-1': '火灵' }
          })
        );
      }
      if (url.endsWith(encFile)) {
        return new Response(
          JSON.stringify({
            version: 1,
            locale: 'zh',
            cardMeta: {},
            encounters: {
              'mon-1': {
                kind: 'monster',
                title: '火灵',
                tier: 'Bronze',
                monster: {
                  monsterId: 'm1',
                  level: 1,
                  health: 100,
                  gold: 2,
                  xp: 3,
                  board: [
                    {
                      templateId: 'item-1',
                      tier: 'Bronze',
                      size: 1,
                      stats: { gems: [{ kind: 'burn', value: 4 }] }
                    }
                  ]
                }
              }
            }
          })
        );
      }
      return new Response(null, { status: 404 });
    }
  });

  act(() => {
    root.render(
      <CardCatalog source={{ base: '/cat/' }} locale="zh" client={client}>
        <SampleEncounterTile />
      </CardCatalog>
    );
  });
  await flush();

  const btn = container.querySelector('button');
  expect(btn?.textContent).toContain('火灵');
  expect(requests.some((u) => u.includes('encounters-zh-'))).toBe(false);

  act(() => {
    btn?.click();
  });
  await flush();
  expect(document.body.textContent).toContain('100 生命');
  expect(requests.some((u) => u.includes('encounters-zh-'))).toBe(true);

  const itemBtn = Array.from(document.querySelectorAll('button')).find((b) =>
    b.getAttribute('aria-label')?.includes('打火机')
  );
  expect(itemBtn).toBeTruthy();
  act(() => {
    itemBtn?.click();
  });
  await flush();

  const backBtn = Array.from(document.querySelectorAll('button')).find(
    (b) => b.textContent === '返回'
  );
  expect(backBtn).toBeTruthy();
  act(() => {
    backBtn?.click();
  });
  await flush();
  expect(document.body.textContent).toContain('100 生命');
});

test('EncounterDetail renders event choices with cost', () => {
  const def: EncounterDefinition = {
    kind: 'event',
    title: '药剂师',
    description: '挑选一种药剂',
    tier: 'Gold',
    options: [
      {
        id: 'step-1',
        title: '强化药膏',
        description: '己方物品永久获得 5 护盾',
        cost: 5
      }
    ]
  };
  act(() => {
    root.render(
      <EncounterDetail
        encounter={{
          name: '药剂师',
          art: null,
          tier: 'Gold',
          tierLabel: '黄金',
          enchant: null,
          enchantLabel: ''
        }}
        definition={def}
        locale="zh"
      />
    );
  });
  expect(container.textContent).toContain('强化药膏');
  expect(container.textContent).toContain('5 金');
  expect(container.textContent).toContain('己方物品永久获得 5 护盾');
});

test('MonsterDetail renders board and skills without a possible drops section', () => {
  const definition: EncounterDefinition = {
    kind: 'monster',
    title: 'Pyro',
    tier: 'Bronze',
    monster: {
      monsterId: 'pyro',
      level: 2,
      health: 100,
      gold: 3,
      xp: 4,
      board: [{ templateId: 'item-lighter', tier: 'Bronze', size: 1 }],
      skills: [{ templateId: 'skill-burn', tier: 'Bronze' }]
    }
  };

  const renderDetail = (locale: 'en' | 'zh') => (
    <CardCatalog source={null} locale={locale}>
      <MonsterDetail
        encounter={{
          name: 'Pyro',
          art: null,
          tier: 'Bronze',
          tierLabel: 'Bronze',
          enchant: null,
          enchantLabel: ''
        }}
        definition={definition}
      />
    </CardCatalog>
  );

  act(() => root.render(renderDetail('en')));

  expect(container.textContent).toContain('Board');
  expect(container.textContent).toContain('Skills');
  expect(container.textContent).not.toContain('Possible drops');
  expect(container.querySelector('.bpp-monster-drops')).toBeNull();

  act(() => root.render(renderDetail('zh')));

  expect(container.textContent).toContain('野怪阵容');
  expect(container.textContent).toContain('野怪技能');
  expect(container.textContent).not.toContain('可能掉落');
  expect(container.querySelector('.bpp-monster-drops')).toBeNull();
});

test('formatEncounterText normalizes newlines, strips unresolved brackets, and deduplicates seconds', () => {
  expect(
    formatEncounterText(
      'Permanently gain Regen equal to triple your level [{ability.0}]\\nTrigger in 1s seconds'
    )
  ).toBe('Permanently gain Regen equal to triple your level\nTrigger in 1s');
  expect(formatEncounterText('持续 2 秒秒')).toBe('持续 2 秒');
});
