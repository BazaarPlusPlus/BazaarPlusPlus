// Keep the palette out of Card Catalog consumers that only need hero identity.
import { heroColors } from './hero-colors.g';
import { canonicalHeroId } from './hero-identity';

/** Resolved RGB for charts and Canvas, or a theme variable for components. */
export function heroColor(
  hero: string | null | undefined,
  format: 'hex' | 'css' = 'hex'
): string {
  return heroColors[canonicalHeroId(hero) ?? 'Unknown'][format];
}
