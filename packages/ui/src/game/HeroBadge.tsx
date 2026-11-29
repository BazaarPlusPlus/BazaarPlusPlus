import { useState, type CSSProperties, type ReactNode } from 'react';
import { useOptionalCardCatalog, type HeroIconVariant } from './catalog';
import { HeroPlaceholderIcon } from './game-icons';

/** Hero identity with catalog artwork and a fallback for each variant. */
export function HeroBadge({
  name,
  heroKey = name,
  color,
  variant = 'emblem',
  selected = false,
  children
}: {
  name: string;
  heroKey?: string;
  color?: string;
  variant?: HeroIconVariant;
  selected?: boolean;
  children?: ReactNode;
}) {
  const catalog = useOptionalCardCatalog();
  const art = catalog?.heroIcon(heroKey, variant) ?? null;
  const [failedArt, setFailedArt] = useState<string | null>(null);
  const fallback =
    variant === 'portrait' ? (
      <HeroPlaceholderIcon size={16} />
    ) : (
      <span className="bpp-hero-badge-dot" />
    );
  return (
    <span
      className="bpp-hero-badge"
      title={name}
      data-hero-badge={heroKey}
      data-variant={variant}
      data-selected={selected || undefined}
      style={{ '--hero-badge-color': color } as CSSProperties}
    >
      <span className="bpp-hero-badge-mark" aria-hidden="true">
        {art && art !== failedArt ? (
          <img
            className="bpp-hero-badge-icon"
            src={art}
            alt=""
            decoding="async"
            onError={() => setFailedArt(art)}
          />
        ) : (
          fallback
        )}
      </span>
      <span className="bpp-hero-badge-name">{name}</span>
      {children != null && (
        <span className="bpp-hero-badge-value">{children}</span>
      )}
    </span>
  );
}
