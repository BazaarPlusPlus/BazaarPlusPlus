import { describe, expect, it } from 'vite-plus/test';
import {
  HEROES,
  canonicalHeroId,
  heroName,
  resolveShopOfferPool,
  type CardDefinition,
  type EncounterDefinition
} from '../src/game/index';
import { canonicalHeroKey } from '../src/game/heroes';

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

  it('formats official Chinese and English hero names', () => {
    expect(heroName('TheDragons', 'zh')).toBe('双龙');
    expect(heroName('Hero8', 'zh')).toBe('双龙');
    expect(heroName('Vanessa', 'zh')).toBe('凡妮莎');
    expect(heroName('Stelle', 'zh')).toBe('斯黛拉');
    expect(heroName('Pygmalien', 'zh')).toBe('皮格马利翁');
    expect(heroName('Dooley', 'zh')).toBe('杜利');
    expect(heroName('Jules', 'zh')).toBe('朱尔斯');
    expect(heroName('Mak', 'zh')).toBe('马克');
    expect(heroName('Karnok', 'zh')).toBe('卡诺克');
    expect(heroName('Common', 'zh')).toBe('中立');

    expect(heroName('TheDragons', 'en')).toBe('The Dragons');
    expect(heroName('Hero8', 'en')).toBe('The Dragons');
    expect(heroName('Common', 'en')).toBe('Neutral');
    expect(heroName('Vanessa', 'en')).toBe('Vanessa');
    expect(heroName('CustomHero', 'en')).toBe('CustomHero');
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
