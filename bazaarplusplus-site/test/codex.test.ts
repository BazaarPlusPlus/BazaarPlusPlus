import { describe, expect, test } from 'vite-plus/test';
import aliases from '../../bazaarplusplus-analyzer/contracts/v6/hero-aliases.json';
import type {
  CardDefinition,
  EncounterDefinition
} from '@bazaarplusplus/ui/game';

import {
  CODEX_HEROES,
  DEFAULT_CODEX_QUERY,
  buildCodexSearch,
  filterCards,
  filterEncounters,
  parseCodexQuery
} from '../src/features/codex/codex-model';

describe('codex query serialization', () => {
  test('parses defaults and omits default fields while keeping lang', () => {
    expect(parseCodexQuery('')).toEqual(DEFAULT_CODEX_QUERY);
    expect(
      parseCodexQuery('?tab=monsters&q=pyro&level=7&tier=Bronze&all=1')
    ).toEqual({
      tab: 'monsters',
      q: 'pyro',
      hero: 'all',
      tier: 'Bronze',
      size: 'all',
      level: '7',
      subKind: 'all',
      showAll: true
    });
    expect(
      buildCodexSearch('?lang=en', {
        ...DEFAULT_CODEX_QUERY,
        tab: 'trainers',
        hero: 'Vanessa',
        q: '  Adira '
      })
    ).toBe('?lang=en&tab=trainers&q=Adira&hero=Vanessa');
  });

  test('resolves the analyzer v6 hero aliases in shared Codex links', () => {
    expect(aliases.schema_version).toBe(1);
    expect(Object.keys(aliases.aliases).length).toBeGreaterThan(0);
    for (const [alias, id] of Object.entries(aliases.aliases)) {
      expect(CODEX_HEROES).toContain(id);
      expect(CODEX_HEROES).not.toContain(alias);
      for (const raw of [alias, alias.toLowerCase(), id]) {
        expect(
          parseCodexQuery(new URLSearchParams({ hero: raw }).toString()).hero
        ).toBe(id);
      }
    }
    expect(parseCodexQuery('?hero=Common').hero).toBe('Common');
    expect(parseCodexQuery('?hero=UnknownHero').hero).toBe('all');
  });
});

describe('codex filtering', () => {
  const cards: Record<string, CardDefinition> = {
    'item-lighter': {
      title: '打火机',
      type: 'Item',
      size: 'Small',
      heroes: ['Vanessa'],
      tags: ['Tool'],
      startingTier: 'Bronze',
      attributes: { Bronze: { BurnApplyAmount: 4 } },
      lines: [],
      enchantments: {}
    },
    'skill-flame': {
      title: '烈焰之心',
      type: 'Skill',
      size: 'Medium',
      heroes: ['Common'],
      tags: [],
      startingTier: 'Diamond',
      attributes: {},
      lines: [],
      enchantments: {}
    }
  };
  const enNames: Record<string, string> = {
    'item-lighter': 'Lighter',
    'skill-flame': 'Flame Heart',
    'mon-pyro': 'Pyro',
    'mon-pyro-hidden': 'Pyro (Tutorial)',
    'trainer-adira': 'Adira',
    'pedestal-tomb': 'Yetarian Tomb'
  };
  const zhNames: Record<string, string> = {
    'item-lighter': '打火机',
    'skill-flame': '烈焰之心'
  };
  const encounters: Record<string, EncounterDefinition> = {
    'mon-pyro': {
      kind: 'monster',
      title: '火灵',
      tier: 'Bronze',
      codexVisible: true,
      monster: {
        monsterId: 'm1',
        level: 1,
        health: 100,
        gold: 2,
        xp: 3,
        board: [{ templateId: 'item-lighter', tier: 'Bronze', size: 1 }],
        skills: [{ templateId: 'skill-flame', tier: 'Bronze' }]
      }
    },
    'mon-pyro-hidden': {
      kind: 'monster',
      title: '火灵',
      internalName: 'Pyro Tutorial',
      tier: 'Bronze',
      codexVisible: false,
      monster: {
        monsterId: 'm1',
        level: 1,
        health: 100,
        gold: 2,
        xp: 3,
        board: []
      }
    },
    'trainer-adira': {
      kind: 'trainer',
      title: '阿迪拉',
      tier: 'Diamond',
      heroes: ['Common'],
      codexVisible: true,
      description: '传授钻石级技能'
    },
    'pedestal-tomb': {
      kind: 'pedestal',
      title: '耶塔里亚古墓',
      tier: 'Legendary',
      heroes: ['Common'],
      codexVisible: true,
      pedestal: { behavior: 'enchant', enchantment: 'Icy' }
    }
  };

  test('searches items by Chinese, English, and tag labels', () => {
    const byEn = filterCards(
      cards,
      (id) => enNames[id] ?? null,
      { Tool: '工具' },
      'Item',
      { ...DEFAULT_CODEX_QUERY, tab: 'items', q: 'lighter' }
    );
    expect(byEn.map((r) => r.id)).toEqual(['item-lighter']);

    const byTag = filterCards(
      cards,
      (id) => enNames[id] ?? null,
      { Tool: '工具' },
      'Item',
      { ...DEFAULT_CODEX_QUERY, tab: 'items', q: '工具', size: 'Small' }
    );
    expect(byTag.map((r) => r.id)).toEqual(['item-lighter']);

    const withDebug = {
      ...cards,
      'item-debug': {
        ...cards['item-lighter'],
        title: '[DEBUG] Test Item'
      }
    };
    expect(
      filterCards(withDebug, (id) => enNames[id] ?? null, {}, 'Item', {
        ...DEFAULT_CODEX_QUERY,
        tab: 'items'
      }).map((r) => r.id)
    ).toEqual(['item-lighter']);
    expect(
      filterCards(withDebug, (id) => enNames[id] ?? null, {}, 'Item', {
        ...DEFAULT_CODEX_QUERY,
        tab: 'items',
        showAll: true
      }).map((r) => r.id)
    ).toEqual(['item-debug', 'item-lighter']);
  });

  test('unspawnable cards without art stay searchable under show all', () => {
    const definitions = {
      ...cards,
      barrel: {
        ...cards['item-lighter'],
        title: 'Old Barrel',
        codexVisible: false
      }
    };
    const ids = (showAll: boolean) =>
      filterCards(definitions, () => null, {}, 'Item', {
        ...DEFAULT_CODEX_QUERY,
        q: 'Barrel',
        showAll
      }).map((row) => row.id);
    expect(ids(false)).toEqual([]);
    expect(ids(true)).toEqual(['barrel']);
  });

  test('hides non-canonical variants by default and searches monsters by drop names', () => {
    const monsters = filterEncounters(
      encounters,
      (id) => zhNames[id] ?? null,
      (id) => enNames[id] ?? null,
      { ...DEFAULT_CODEX_QUERY, tab: 'monsters' }
    );
    expect(monsters.map((r) => r.id)).toEqual(['mon-pyro']);

    const byDrop = filterEncounters(
      encounters,
      (id) => zhNames[id] ?? null,
      (id) => enNames[id] ?? null,
      { ...DEFAULT_CODEX_QUERY, tab: 'monsters', q: '打火机' }
    );
    expect(byDrop.map((r) => r.id)).toEqual(['mon-pyro']);

    const withVariants = filterEncounters(
      encounters,
      (id) => zhNames[id] ?? null,
      (id) => enNames[id] ?? null,
      { ...DEFAULT_CODEX_QUERY, tab: 'monsters', showAll: true }
    );
    expect(withVariants.map((r) => r.id)).toEqual([
      'mon-pyro',
      'mon-pyro-hidden'
    ]);
  });

  test('filters events and pedestals by subKind', () => {
    const pedestals = filterEncounters(
      encounters,
      (id) => zhNames[id] ?? null,
      (id) => enNames[id] ?? null,
      { ...DEFAULT_CODEX_QUERY, tab: 'events', subKind: 'pedestal' }
    );
    expect(pedestals.map((r) => r.id)).toEqual(['pedestal-tomb']);
  });

  test('matches GameData Hero8 entries against canonical TheDragons filter', () => {
    const dragonCards: Record<string, CardDefinition> = {
      ...cards,
      'item-dragon': {
        title: '龙息',
        type: 'Item',
        size: 'Medium',
        heroes: ['Hero8'],
        tags: [],
        startingTier: 'Silver',
        attributes: {},
        lines: [],
        enchantments: {}
      }
    };
    const dragonEncounters: Record<string, EncounterDefinition> = {
      ...encounters,
      'merchant-dragon': {
        kind: 'merchant',
        title: '双龙商人',
        tier: 'Gold',
        heroes: ['Hero8'],
        codexVisible: true
      }
    };

    expect(
      filterCards(dragonCards, (id) => enNames[id] ?? null, {}, 'Item', {
        ...DEFAULT_CODEX_QUERY,
        tab: 'items',
        hero: 'TheDragons'
      }).map((r) => r.id)
    ).toEqual(['item-dragon']);

    expect(
      filterEncounters(
        dragonEncounters,
        (id) => zhNames[id] ?? null,
        (id) => enNames[id] ?? null,
        {
          ...DEFAULT_CODEX_QUERY,
          tab: 'merchants',
          hero: 'TheDragons'
        }
      ).map((r) => r.id)
    ).toEqual(['merchant-dragon']);
  });
});
