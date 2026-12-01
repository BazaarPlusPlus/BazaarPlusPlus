import { canonicalHeroId, type HeroId } from '@bazaarplusplus/ui/game';

const HERO_COLORS: Record<HeroId, string> = {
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

export function getHeroColor(hero: string): string {
  const id = canonicalHeroId(hero);
  return id ? HERO_COLORS[id] : FALLBACK_HERO_COLOR;
}
