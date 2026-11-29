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
  label
}: {
  tier: RunOutcomeTier;
  label: string;
}) {
  return (
    <span className="bpp-outcome" data-tier={tier}>
      {tier === 'misfortune' ? <DefeatIcon /> : <TrophyIcon tier={tier} />}
      {label}
    </span>
  );
}
