import type { GameLocale } from './terms';

export const HEROES = [
  'Stelle',
  'Mak',
  'Jules',
  'Dooley',
  'Karnok',
  'Pygmalien',
  'Vanessa',
  'TheDragons'
] as const;

export type HeroId = (typeof HEROES)[number];

const HERO_ALIASES: Readonly<Record<string, HeroId>> = {
  ste: 'Stelle',
  stelle: 'Stelle',
  mak: 'Mak',
  jul: 'Jules',
  jules: 'Jules',
  doo: 'Dooley',
  dooley: 'Dooley',
  kar: 'Karnok',
  karnok: 'Karnok',
  pyg: 'Pygmalien',
  pygmalien: 'Pygmalien',
  van: 'Vanessa',
  vanessa: 'Vanessa',
  dra: 'TheDragons',
  hero8: 'TheDragons',
  thedragons: 'TheDragons'
};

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
  return HERO_ALIASES[normalizeToken(raw)] ?? null;
}

/** Lowercase lookup key matching catalog `index.json` hero asset maps. */
export function canonicalHeroKey(hero: string): string {
  const id = canonicalHeroId(hero);
  return id ? id.toLowerCase() : normalizeToken(hero);
}

/** Localized display name for a hero (or `Common` / neutral). */
export function heroName(hero: string, locale: GameLocale): string {
  const normalized = normalizeToken(hero);
  if (normalized === 'common' || normalized === 'neutral') {
    return HERO_NAMES[locale].Common;
  }
  const id = HERO_ALIASES[normalized];
  if (id) return HERO_NAMES[locale][id];
  return hero;
}
