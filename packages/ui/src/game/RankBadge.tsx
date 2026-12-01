import { Badge } from '../Badge';
import { cx } from '../cx';
import { useOptionalCardCatalog } from './catalog';
import { rankLabel } from './terms';

const rankIcons = {
  bronze: 'rank-bronze',
  silver: 'rank-silver',
  gold: 'rank-gold',
  diamond: 'rank-diamond',
  legend: 'rank-legendary'
} as const;

/** Raw ranks select the native emblem and use the catalog locale for display. */
export function RankBadge({
  rank,
  label,
  rating,
  compact = false,
  className
}: {
  rank?: string | null;
  label?: string | null;
  rating?: number | null;
  compact?: boolean;
  className?: string;
}) {
  const catalog = useOptionalCardCatalog();
  const rankText = rank?.trim();
  const name = rankLabel(rank, label, catalog?.locale);
  if (!name && rating == null) return null;
  const normalizedRank = rankText?.toLowerCase();
  const iconKey = Object.entries(rankIcons).find(([key]) =>
    normalizedRank?.startsWith(key)
  )?.[1];
  const icon = iconKey ? catalog?.icon(iconKey) : null;
  const emblem = icon && (
    <img
      className={cx(
        'bpp-game-icon',
        compact && rating == null ? className : undefined
      )}
      src={icon}
      alt={compact ? (name ?? '') : ''}
      title={name}
      width={16}
      height={16}
      decoding="async"
      loading="lazy"
    />
  );
  if (compact && emblem && rating == null) return emblem;
  return (
    <Badge dot={false} className={cx('bpp-rank-badge', className)}>
      {emblem}
      {name && (
        <span className="bpp-rank-name" title={name}>
          {name}
        </span>
      )}
      {rating != null && <span>{rating}</span>}
    </Badge>
  );
}
