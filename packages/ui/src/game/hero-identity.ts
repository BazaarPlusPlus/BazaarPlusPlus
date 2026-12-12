import type { GameLocale } from './terms';

import { HEROES } from './catalog-keys';
import contract from '../catalog/contract.json';

export type HeroId = (typeof HEROES)[number];

const HERO_ALIASES = new Map<string, HeroId>([
  ...HEROES.flatMap(
    (id) =>
      [
        [id.toLowerCase(), id],
        [contract.heroCodes[id].toLowerCase(), id]
      ] as const
  ),
  ['hero8', 'TheDragons'] as const
]);

const HERO_NAMES: Readonly<
  Record<GameLocale, Readonly<Record<HeroId | 'Common', string>>>
> = {
  en: {
    Stelle: 'Stelle',
    Mak: 'Mak',
    Jules: 'Jules',
    Dooley: 'Dooley',
    Karnok: 'Karnok',
    Pygmalien: 'Pygmalien',
    Vanessa: 'Vanessa',
    TheDragons: 'The Dragons',
    Common: 'Neutral'
  },
  zh: {
    Stelle: '斯黛拉',
    Mak: '马克',
    Jules: '朱尔斯',
    Dooley: '杜利',
    Karnok: '卡诺克',
    Pygmalien: '皮格马利翁',
    Vanessa: '凡妮莎',
    TheDragons: '双龙',
    Common: '中立'
  }
};

function normalizeToken(raw: string): string {
  return raw
    .trim()
    .toLowerCase()
    .replace(/[^a-z0-9]/g, '');
}

/** Resolves any GameData, 3-letter code, or spaced hero name to its canonical HeroId. */
export function canonicalHeroId(raw: string | null | undefined): HeroId | null {
  if (!raw) return null;
  return HERO_ALIASES.get(normalizeToken(raw)) ?? null;
}

// GameData uses Common for neutral cards and encounters. It is not a playable hero.
export function heroDisplayKey(
  raw: string | null | undefined
): HeroId | 'Common' | null {
  return raw?.trim().toLowerCase() === 'common'
    ? 'Common'
    : canonicalHeroId(raw);
}

/** Lowercase lookup key matching catalog `index.json` hero asset maps. */
export function canonicalHeroKey(hero: string): string {
  const id = canonicalHeroId(hero);
  return id ? id.toLowerCase() : normalizeToken(hero);
}

/**
 * Localized name, preserving unknown input. History can restrict names to
 * playable heroes so that raw Run values never turn into neutral card labels.
 */
export function heroName(
  hero: string,
  locale: GameLocale,
  scope: 'all' | 'playable' = 'all'
): string {
  const normalized = normalizeToken(hero);
  if (
    scope === 'all' &&
    (normalized === 'common' || normalized === 'neutral')
  ) {
    return HERO_NAMES[locale].Common;
  }
  const id = HERO_ALIASES.get(normalized);
  return id ? HERO_NAMES[locale][id] : hero;
}
