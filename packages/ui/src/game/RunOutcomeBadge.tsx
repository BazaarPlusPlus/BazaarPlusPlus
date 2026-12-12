import { cx } from '../cx';
import { DefeatIcon, TrophyIcon } from './game-icons';

export type RunOutcomeTier =
  | 'misfortune'
  | 'bronze'
  | 'silver'
  | 'gold'
  | 'diamond';

/** Completed Run tiers match the mod's HistoryPanelFormatter, including missing counts. */
export function runOutcomeTier(
  victories: number | null,
  prestige: number | null
): RunOutcomeTier {
  const wins = victories ?? 0;
  if (wins === 10 && prestige != null && prestige >= 20) return 'diamond';
  if (wins >= 10) return 'gold';
  if (wins >= 7) return 'silver';
  if (wins >= 4) return 'bronze';
  return 'misfortune';
}

/** The final result of a whole run. */
export function RunOutcomeBadge({
  tier,
  label,
  className
}: {
  tier: RunOutcomeTier;
  label: string;
  className?: string;
}) {
  return (
    <span className={cx('bpp-outcome', className)} data-tier={tier}>
      {tier === 'misfortune' ? <DefeatIcon /> : <TrophyIcon tier={tier} />}
      {label}
    </span>
  );
}
