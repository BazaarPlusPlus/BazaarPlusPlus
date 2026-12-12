import { describe, expect, it } from 'vite-plus/test';
import {
  HEROES,
  canonicalHeroId,
  canonicalHeroKey,
  heroName,
  resolveShopOfferPool,
  type CardDefinition,
  type EncounterDefinition
} from '../src/game/index';

describe('heroes SSOT', () => {
  it('exposes the 8 canonical heroes', () => {
    expect(HEROES).toEqual([
      'Stelle',
      'Mak',
      'Jules',
      'Dooley',
      'Karnok',
      'Pygmalien',
      'Vanessa',
      'TheDragons'
    ]);
  });

  it('normalizes GameData aliases, 3-letter codes, spacing, and case', () => {
    expect(canonicalHeroId('Hero8')).toBe('TheDragons');
    expect(canonicalHeroId('The Dragons')).toBe('TheDragons');
    expect(canonicalHeroId('thedragons')).toBe('TheDragons');
    expect(canonicalHeroId('DRA')).toBe('TheDragons');
    expect(canonicalHeroId('van')).toBe('Vanessa');
    expect(canonicalHeroId('pyg')).toBe('Pygmalien');
    expect(canonicalHeroId('doo')).toBe('Dooley');
    expect(canonicalHeroId('jul')).toBe('Jules');
    expect(canonicalHeroId('mak')).toBe('Mak');
    expect(canonicalHeroId('ste')).toBe('Stelle');
    expect(canonicalHeroId('kar')).toBe('Karnok');
    expect(canonicalHeroId('  Pygmalien  ')).toBe('Pygmalien');
    expect(canonicalHeroId('Common')).toBeNull();
    expect(canonicalHeroId('')).toBeNull();
    expect(canonicalHeroId(null)).toBeNull();
    expect(canonicalHeroId(undefined)).toBeNull();
  });

  it('derives lowercase asset lookup keys', () => {
    expect(canonicalHeroKey('Hero8')).toBe('thedragons');
    expect(canonicalHeroKey('The Dragons')).toBe('thedragons');
    expect(canonicalHeroKey('VAN')).toBe('vanessa');
    expect(canonicalHeroKey('Unknown Hero')).toBe('unknownhero');
  });

  it.each([
    ['The Dragons', '双龙', 'The Dragons'],
    ['TheDragons', '双龙', 'The Dragons'],
    ['Hero8', '双龙', 'The Dragons'],
    ['Vanessa', '凡妮莎', 'Vanessa'],
    ['Pygmalien', '皮格马利翁', 'Pygmalien'],
    ['Dooley', '杜利', 'Dooley'],
    ['Mak', '马克', 'Mak'],
    ['Jules', '朱尔斯', 'Jules'],
    ['Stelle', '斯黛拉', 'Stelle'],
    ['Karnok', '卡诺克', 'Karnok'],
    ['SomeNewHero', 'SomeNewHero', 'SomeNewHero']
  ])('presents hero %s in each locale', (hero, zh, en) => {
    for (const scope of ['all', 'playable'] as const) {
      expect(heroName(hero, 'zh', scope)).toBe(zh);
      expect(heroName(hero, 'en', scope)).toBe(en);
    }
  });

  it('localizes neutral cards and preserves non-playable Run values', () => {
    expect(heroName('Common', 'zh')).toBe('中立');
    expect(heroName('Common', 'en')).toBe('Neutral');
    expect(heroName('Common', 'zh', 'playable')).toBe('Common');
    expect(heroName('Neutral', 'zh', 'playable')).toBe('Neutral');
  });

  it('normalizes Hero8 and TheDragons inside resolveShopOfferPool', () => {
    const cards: Record<string, CardDefinition> = {
      'dragon-item': {
        title: 'Dragon Scale',
        type: 'Item',
        size: 'Medium',
        heroes: ['Hero8'],
        tags: ['Dragon'],
        startingTier: 'Silver',
        attributes: {},
        lines: [],
        enchantments: {}
      },
      'vanessa-item': {
        title: 'Cutlass',
        type: 'Item',
        size: 'Medium',
        heroes: ['Vanessa'],
        tags: ['Weapon'],
        startingTier: 'Bronze',
        attributes: {},
        lines: [],
        enchantments: {}
      }
    };
    const shop: EncounterDefinition = {
      kind: 'merchant',
      title: 'Merchant',
      tier: 'Silver',
      shop: {
        cardType: 'Item',
        groups: [{ cardTypes: ['Item'] }]
      }
    };

    const byDragons = resolveShopOfferPool(shop, cards, {}, 'TheDragons');
    expect(byDragons.map((e) => e.id)).toEqual(['dragon-item']);

    const byHero8 = resolveShopOfferPool(shop, cards, {}, 'Hero8');
    expect(byHero8.map((e) => e.id)).toEqual(['dragon-item']);
  });
});
