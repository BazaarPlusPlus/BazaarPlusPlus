import { cx } from '../cx';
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
  displayValue,
  label,
  missingLabel = '—',
  tone,
  variant = 'inline',
  className
}: {
  kind: keyof typeof icons;
  value: string | number | null;
  missingLabel?: string;
  tone?: 'gain' | 'loss';
  className?: string;
} & (
  | { variant: 'detail'; label: string; displayValue?: never }
  | { variant?: 'inline'; label?: string; displayValue?: string | number }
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
    className: cx('bpp-run-stat', className)
  };
  if (variant === 'detail')
    return (
      <div {...attributes}>
        <dt className="bpp-run-stat-label">{caption}</dt>
        <dd className="bpp-run-stat-value">{value ?? missingLabel}</dd>
      </div>
    );
  return (
    <span
      {...attributes}
      title={
        displayValue === undefined ? undefined : String(value ?? missingLabel)
      }
    >
      <span className="bpp-run-stat-label">{caption}</span>{' '}
      <strong
        className="bpp-run-stat-value"
        aria-hidden={displayValue === undefined ? undefined : true}
      >
        {displayValue ?? value ?? missingLabel}
      </strong>
      {displayValue !== undefined && (
        <span className="bpp-run-stat-spoken">{value ?? missingLabel}</span>
      )}
    </span>
  );
}
