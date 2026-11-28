import { Badge } from '../Badge';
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
  compact = false
}: {
  rank?: string | null;
  label?: string | null;
  rating?: number | null;
  compact?: boolean;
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
      className="bpp-game-icon"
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
    <Badge dot={false} className="bpp-rank-badge">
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
