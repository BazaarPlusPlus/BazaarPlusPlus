import type { ReactNode } from 'react';
import { useOptionalCardCatalog } from './catalog';
import type { ReplayVerb, ReplayVisitKind } from './replay-types';

export interface GameIconProps {
  className?: string;
  size?: number;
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

export function DiffRemovedIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="M5 12h14" />
    </Svg>
  );
}

// --- Battle outcomes ---

export function VictoryIcon(props: GameIconProps) {
  return (
    <CatalogIcon
      {...props}
      iconKey="trophy-gold"
      fallback={
        <Svg {...props}>
          <path d="M6 9H4.5a2.5 2.5 0 0 1 0-5H6" />
          <path d="M18 9h1.5a2.5 2.5 0 0 0 0-5H18" />
          <path d="M4 22h16" />
          <path d="M10 14.66V17c0 .55-.47.98-.97 1.21C7.85 18.75 7 20.24 7 22" />
          <path d="M14 14.66V17c0 .55.47.98.97 1.21C16.15 18.75 17 20.24 17 22" />
          <path d="M18 2H6v7a6 6 0 0 0 12 0V2Z" />
        </Svg>
      }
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
  return (
    <CatalogIcon
      {...props}
      iconKey="coins"
      fallback={
        <Svg {...props}>
          <circle cx="8" cy="8" r="6" />
          <path d="M18.09 10.37A6 6 0 1 1 10.34 18" />
          <path d="M7 6h1v4" />
          <path d="m16.71 13.88.7.71-2.82 2.82" />
        </Svg>
      }
    />
  );
}

export function TakeIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4" />
      <polyline points="7 10 12 15 17 10" />
      <line x1="12" x2="12" y1="15" y2="3" />
    </Svg>
  );
}

export function RerollIcon(props: GameIconProps) {
  return (
    <CatalogIcon
      {...props}
      iconKey="reroll"
      fallback={
        <Svg {...props}>
          <path d="M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8" />
          <path d="M21 3v5h-5" />
          <path d="M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16" />
          <path d="M8 16H3v5" />
        </Svg>
      }
    />
  );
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

export function SparklesIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="M9.937 15.5A2 2 0 0 0 8.5 14.063l-6.135-1.582a.5.5 0 0 1 0-.962L8.5 9.936A2 2 0 0 0 9.937 8.5l1.582-6.135a.5.5 0 0 1 .963 0L14.063 8.5A2 2 0 0 0 15.5 9.937l6.135 1.581a.5.5 0 0 1 0 .964L15.5 14.063a2 2 0 0 0-1.437 1.437l-1.582 6.135a.5.5 0 0 1-.963 0z" />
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

export function ChooseIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="M4 4l7.07 17 2.51-7.39L21 11.07z" />
    </Svg>
  );
}

export function SkillIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2" />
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
  return (
    <CatalogIcon
      {...props}
      iconKey="xp"
      fallback={
        <Svg {...props}>
          <path d="M12 2l3 7h7l-5.5 4.5 2 7L12 16l-6.5 4.5 2-7L2 9h7z" />
        </Svg>
      }
    />
  );
}

export function FlagIcon(props: GameIconProps) {
  return (
    <Svg {...props}>
      <path d="M4 15s1-1 4-1 5 2 8 2 4-1 4-1V3s-1 1-4 1-5-2-8-2-4 1-4 1z" />
      <line x1="4" x2="4" y1="22" y2="15" />
    </Svg>
  );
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

export function VerbIcon({
  verb,
  size = 14
}: {
  verb: ReplayVerb | ReplayVisitKind;
  size?: number;
}) {
  switch (verb) {
    case 'bought':
    case 'shop':
      return <ShopIcon size={size} />;
    case 'sold':
      return <CoinsIcon size={size} />;
    case 'picked':
    case 'loot':
      return <TakeIcon size={size} />;
    case 'chose':
    case 'committed':
      return <ChooseIcon size={size} />;
    case 'rerolled':
    case 'reconnect':
      return <RerollIcon size={size} />;
    case 'moved':
      return <MoveIcon size={size} />;
    case 'upgraded':
      return <DiffUpgradeIcon size={size} />;
    case 'enchanted':
      return <SparklesIcon size={size} />;
    case 'skill':
      return <SkillIcon size={size} />;
    case 'pvp':
    case 'monster':
      return <SwordsIcon size={size} />;
    case 'levelUp':
      return <LevelIcon size={size} />;
    case 'pedestal':
      return <PedestalIcon size={size} />;
    case 'event':
    case 'encounter':
      return <EventIcon size={size} />;
    case 'start':
      return <FlagIcon size={size} />;
    default:
      return <CheckCircleIcon size={size} />;
  }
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
