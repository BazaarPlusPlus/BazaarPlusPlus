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

type HeroName = (typeof HEROES)[number];

const HERO_COLORS: Record<HeroName, string> = {
  Stelle: '#ffeb18',
  Mak: '#bee65b',
  Jules: '#b434ec',
  Dooley: '#e19a08',
  Karnok: '#3b889c',
  Pygmalien: '#2767c0',
  Vanessa: '#c02121',
  TheDragons: '#2dd2d0'
};

const FALLBACK_HERO_COLOR = '#95908a';

function isHeroName(value: string): value is HeroName {
  return (HEROES as readonly string[]).includes(value);
}

export function getHeroColor(hero: string): string {
  return isHeroName(hero) ? HERO_COLORS[hero] : FALLBACK_HERO_COLOR;
}
