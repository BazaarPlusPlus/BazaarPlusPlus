import { cx } from '../cx';
import { DefeatIcon, TrophyIcon } from './game-icons';

export type RunOutcomeTier =
  | 'misfortune'
  | 'bronze'
  | 'silver'
  | 'gold'
  | 'diamond';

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
