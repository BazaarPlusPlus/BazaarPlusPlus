import { useState, type CSSProperties, type ReactNode } from 'react';
import { cx } from '../cx';
import { useOptionalCardCatalog, type HeroIconVariant } from './catalog';
import { heroColor } from './heroes';
import { HeroPlaceholderIcon } from './game-icons';

/** Hero identity with catalog artwork and a fallback for each variant. */
export function HeroBadge({
  name,
  heroKey = name,
  color = heroColor(heroKey, 'css'),
  variant = 'emblem',
  selected = false,
  className,
  children
}: {
  name: string;
  heroKey?: string;
  color?: string;
  variant?: HeroIconVariant;
  selected?: boolean;
  className?: string;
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
      className={cx('bpp-hero-badge', className)}
      title={name}
      data-hero-badge={heroKey}
      data-variant={variant}
      data-selected={selected || undefined}
      style={{ '--bpp-hero-badge-color': color } as CSSProperties}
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
