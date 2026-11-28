import { CoinsIcon, HeartIcon, LevelIcon, SwordsIcon } from './game-icons';

const icons = {
  gold: CoinsIcon,
  health: HeartIcon,
  level: LevelIcon,
  record: SwordsIcon
};

export function RunStat({
  kind,
  value,
  label,
  missingLabel = '—',
  tone,
  variant = 'inline'
}: {
  kind: keyof typeof icons;
  value: string | number | null;
  missingLabel?: string;
  tone?: 'gain' | 'loss';
} & (
  | { variant: 'detail'; label: string }
  | { variant?: 'inline'; label?: string }
)) {
  const Icon = icons[kind];
  const caption = (
    <>
      <Icon size={14} />
      {label && <span>{label}</span>}
    </>
  );
  const attributes = {
    'data-tone': tone,
    'data-missing': value === null || undefined,
    'data-variant': variant,
    className: 'bpp-run-stat'
  };
  if (variant === 'detail')
    return (
      <div {...attributes}>
        <dt className="bpp-run-stat-label">{caption}</dt>
        <dd className="bpp-run-stat-value">{value ?? missingLabel}</dd>
      </div>
    );
  return (
    <span {...attributes}>
      <span className="bpp-run-stat-label">{caption}</span>{' '}
      <strong className="bpp-run-stat-value">{value ?? missingLabel}</strong>
    </span>
  );
}
