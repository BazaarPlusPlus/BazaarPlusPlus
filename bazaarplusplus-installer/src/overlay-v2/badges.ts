import type { StreamOverlayDisplayMode } from '../types/backend';

const HERO_ASSET_KEYS: Record<string, string> = {
  Vanessa: 'van',
  Pygmalien: 'pyg',
  Dooley: 'doo',
  Mak: 'mak',
  Jules: 'jul',
  Karnok: 'kar',
  Stelle: 'ste',
  TheDragons: 'dra',
  Hero8: 'dra'
};

export function heroBadgeAssetKey(heroName: string | null | undefined): string {
  const normalized = typeof heroName === 'string' ? heroName.trim() : '';
  return HERO_ASSET_KEYS[normalized] ?? 'unk';
}

export function winsBadgeAsset(
  wins: number | null | undefined,
  prestige: number | null | undefined
): string {
  if (typeof wins !== 'number' || !Number.isFinite(wins) || wins < 0) {
    return '/assets/badges/wins/wins-0-mis.svg';
  }
  const safeWins = Math.max(0, Math.min(10, Math.trunc(wins)));
  if (safeWins === 10) {
    if (
      wins === 10 &&
      typeof prestige === 'number' &&
      Number.isFinite(prestige) &&
      prestige >= 20
    ) {
      return '/assets/badges/wins/wins-10-dia.svg';
    }
    return '/assets/badges/wins/wins-10-gld.svg';
  }
  if (safeWins >= 7) return `/assets/badges/wins/wins-${safeWins}-slv.svg`;
  if (safeWins >= 4) return `/assets/badges/wins/wins-${safeWins}-brz.svg`;
  return `/assets/badges/wins/wins-${safeWins}-mis.svg`;
}

export function secondaryBadgeAsset(
  heroName: string | null | undefined,
  battleCount: number | null | undefined,
  displayMode: StreamOverlayDisplayMode
): string {
  const heroKey = heroBadgeAssetKey(heroName);
  if (displayMode === 'hero') {
    return `/assets/badges/heroes/hero-${heroKey}.svg`;
  }
  if (displayMode === 'herohalf') {
    return `/assets/badges/herohalf/herohalf-${heroKey}.svg`;
  }
  const safeBattles =
    typeof battleCount === 'number' && Number.isFinite(battleCount)
      ? Math.max(0, Math.min(20, Math.trunc(battleCount)))
      : 0;
  return `/assets/badges/info/info-${heroKey}-${safeBattles}.svg`;
}

export function metaStackAspectRatio(
  displayMode: StreamOverlayDisplayMode
): number {
  return displayMode === 'herohalf' ? 2 / 3 : 0.5;
}
