import type { ReactNode } from 'react';
import { useOptionalCardCatalog } from '@bazaarplusplus/ui/game';

import { getHeroColor, getHeroShortLabel } from '../lib/heroes';

type HeroBadgeProps = {
  hero: string;
  heroKey?: string;
  selected?: boolean;
  label?: 'short' | 'full';
  children?: ReactNode;
};

export default function HeroBadge({
  hero,
  heroKey,
  selected = false,
  label = 'short',
  children
}: HeroBadgeProps) {
  const catalog = useOptionalCardCatalog();
  const emblem = catalog?.heroIcon(heroKey ?? hero, 'emblem') ?? null;
  return (
    <span
      data-hero-badge={hero}
      title={hero}
      className={selected ? 'bpp-hero-badge is-selected' : 'bpp-hero-badge'}
    >
      {emblem ? (
        <img
          src={emblem}
          alt=""
          aria-hidden="true"
          className="bpp-hero-badge-icon"
        />
      ) : (
        <span
          className="bpp-hero-badge-dot"
          style={{ backgroundColor: getHeroColor(hero) }}
          aria-hidden="true"
        />
      )}
      {label === 'short' ? (
        <>
          <span aria-hidden="true">{getHeroShortLabel(hero)}</span>
          <span className="sr-only">{hero}</span>
        </>
      ) : (
        <span className="min-w-0 truncate">{hero}</span>
      )}
      {children != null ? (
        <span className="bpp-hero-badge-value">{children}</span>
      ) : null}
    </span>
  );
}
