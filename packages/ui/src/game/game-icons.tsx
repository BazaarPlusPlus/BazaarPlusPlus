import type { ReactNode } from 'react';
import { useOptionalCardCatalog } from './catalog';
import type { ReplayVerb, ReplayVisitKind } from './replay-types';

export interface GameIconProps {
  className?: string;
  size?: number;
}

function ReplayIcon({
  name,
  className,
  size = 14
}: GameIconProps & {
  name:
    | (typeof verbIcons)[keyof typeof verbIcons]
    | 'tier-upgrade'
    | 'gold'
    | 'battle-win'
    | 'battle-loss';
}) {
  return (
    <span
      aria-hidden="true"
      className={className ? `bpp-replay-icon ${className}` : 'bpp-replay-icon'}
      data-icon={name}
      style={{ inlineSize: size, blockSize: size }}
    />
  );
}

function CatalogIcon({
  iconKey,
  size = 14,
  className,
  fallback
}: GameIconProps & { iconKey: string; fallback: ReactNode }) {
  const catalog = useOptionalCardCatalog();
  const src = catalog?.icon(iconKey) ?? null;
  if (src) {
    return (
      <img
        src={src}
        alt=""
        aria-hidden="true"
        width={size}
        height={size}
        decoding="async"
        className={className ? `bpp-game-icon ${className}` : 'bpp-game-icon'}
      />
    );
  }
  return fallback;
}

function Svg({
  className,
  size = 14,
  children
}: GameIconProps & { children: ReactNode }) {
  return (
    <svg
      aria-hidden="true"
      className={className}
      width={size}
      height={size}
      fill="none"
      stroke="currentColor"
      strokeLinecap="round"
      strokeLinejoin="round"
      strokeWidth="2"
      viewBox="0 0 24 24"
    >
      {children}
    </svg>
  );
}

// --- Card diff badges ---

export function DiffNewIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="M12 5v14" />
      <path d="M5 12h14" />
    </Svg>
  );
}

export function DiffUpgradeIcon(props: GameIconProps) {
  return (
    <CatalogIcon
      {...props}
      iconKey="upgrade"
      fallback={
        <Svg {...props}>
          <path d="m18 15-6-6-6 6" />
          <path d="m18 9-6-6-6 6" />
        </Svg>
      }
    />
  );
}

// --- Battle outcomes ---

export function BattleOutcomeIcon({
  outcome,
  ...props
}: GameIconProps & { outcome: 'win' | 'loss' }) {
  return (
    <ReplayIcon
      {...props}
      name={outcome === 'win' ? 'battle-win' : 'battle-loss'}
    />
  );
}

export function DefeatIcon(props: GameIconProps) {
  return (
    <CatalogIcon
      {...props}
      iconKey="prestige-broken"
      fallback={
        <Svg {...props}>
          <circle cx="9" cy="12" r="1" />
          <circle cx="15" cy="12" r="1" />
          <path d="M8 20v2h8v-2" />
          <path d="m12.5 17-.5-1-.5 1h1z" />
          <path d="M16 20a2 2 0 0 0 1.56-3.25 8 8 0 1 0-11.12 0A2 2 0 0 0 8 20" />
        </Svg>
      }
    />
  );
}

export function TrophyIcon({
  tier,
  ...props
}: GameIconProps & { tier: 'bronze' | 'silver' | 'gold' | 'diamond' }) {
  return (
    <CatalogIcon
      {...props}
      iconKey={`trophy-${tier}`}
      fallback={
        <Svg {...props}>
          <path d="M8 21h8m-4-5v5M7 4h10v6a5 5 0 0 1-10 0V4Zm0 2H4v2a3 3 0 0 0 3 3m10-5h3v2a3 3 0 0 1-3 3" />
        </Svg>
      }
    />
  );
}

export function HeroPlaceholderIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <circle cx="12" cy="8" r="3" />
      <path d="M6 19v-1a6 6 0 0 1 12 0v1" />
    </Svg>
  );
}

// --- Replay action & visit icons ---

export function ShopIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="M6 2 3 6v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V6l-3-4Z" />
      <path d="M3 6h18" />
      <path d="M16 10a4 4 0 0 1-8 0" />
    </Svg>
  );
}

export function CoinsIcon(props: GameIconProps) {
  return <ReplayIcon {...props} name="gold" />;
}

export function TierUpgradeIcon(props: GameIconProps) {
  return <ReplayIcon {...props} name="tier-upgrade" />;
}

export function MoveIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="m15 18 6-6-6-6" />
      <path d="m9 6-6 6 6 6" />
      <path d="M3 12h18" />
    </Svg>
  );
}

export function CheckCircleIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <circle cx="12" cy="12" r="9" />
      <path d="m9 12 2 2 4-4" />
    </Svg>
  );
}

export function SwordsIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <polyline points="14.5 17.5 3 6 3 3 6 3 17.5 14.5" />
      <line x1="13" x2="19" y1="19" y2="13" />
      <line x1="16" x2="20" y1="16" y2="20" />
      <line x1="19" x2="21" y1="21" y2="19" />
      <polyline points="14.5 6.5 18 3 21 3 21 6 17.5 9.5" />
      <line x1="5" x2="9" y1="14" y2="18" />
      <line x1="7" x2="4" y1="17" y2="20" />
      <line x1="3" x2="5" y1="19" y2="21" />
    </Svg>
  );
}

export function HeartIcon(props: GameIconProps) {
  return (
    <CatalogIcon
      {...props}
      iconKey="health"
      fallback={
        <Svg {...props}>
          <path d="M19 14c1.49-1.46 3-3.21 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.76 0-3 .5-4.5 2-1.5-1.5-2.74-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4.05 3 5.5l7 7Z" />
        </Svg>
      }
    />
  );
}

export function LevelIcon(props: GameIconProps) {
  return <ReplayIcon {...props} name="level" />;
}

export function PedestalIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="M6 20h12" />
      <path d="M8 20v-7l4-3 4 3v7" />
      <path d="M12 4v3" />
      <path d="m7 6 1.5 1.5" />
      <path d="m17 6-1.5 1.5" />
    </Svg>
  );
}

export function LootIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <rect x="3" y="8" width="18" height="12" rx="2" />
      <path d="M3 12h18" />
      <path d="M12 8v12" />
      <path d="M7 8V6a2 2 0 0 1 2-2h6a2 2 0 0 1 2 2v2" />
    </Svg>
  );
}

export function EventIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <circle cx="12" cy="12" r="10" />
      <path d="m16.24 7.76-1.8 5.41a2 2 0 0 1-1.27 1.27l-5.41 1.8 1.8-5.41a2 2 0 0 1 1.27-1.27z" />
    </Svg>
  );
}

export function ChevronLeftIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="m15 18-6-6 6-6" />
    </Svg>
  );
}

export function ChevronRightIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="m9 18 6-6-6-6" />
    </Svg>
  );
}

export function ChevronDownIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="m6 9 6 6 6-6" />
    </Svg>
  );
}

const verbIcons = {
  start: 'start',
  reconnect: 'refresh',
  chose: 'choose',
  bought: 'purchase',
  picked: 'gain',
  sold: 'sale',
  rerolled: 'refresh',
  moved: 'move',
  skill: 'skill',
  upgraded: 'upgrade',
  enchanted: 'enchant',
  committed: 'choose',
  left: 'leave',
  other: 'activity',
  shop: 'purchase',
  event: 'activity',
  monster: 'fight',
  pvp: 'fight',
  pedestal: 'upgrade',
  encounter: 'choose',
  activity: 'activity',
  levelUp: 'level',
  loot: 'gain'
} as const satisfies Record<ReplayVerb | ReplayVisitKind, string>;

export function VerbIcon({
  verb,
  size = 14
}: {
  verb: ReplayVerb | ReplayVisitKind;
  size?: number;
}) {
  return <ReplayIcon name={verbIcons[verb]} size={size} />;
}

export function VisitKindIcon({
  kind,
  size = 18
}: {
  kind: ReplayVisitKind;
  size?: number;
}) {
  switch (kind) {
    case 'shop':
      return <ShopIcon size={size} />;
    case 'pvp':
      return <SwordsIcon size={size} />;
    case 'monster':
      return <DefeatIcon size={size} />;
    case 'pedestal':
      return <PedestalIcon size={size} />;
    case 'levelUp':
      return <LevelIcon size={size} />;
    case 'loot':
      return <LootIcon size={size} />;
    case 'activity':
      return <MoveIcon size={size} />;
    default:
      return <EventIcon size={size} />;
  }
}
