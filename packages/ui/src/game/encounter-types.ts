import type { CardSize, CardStats, CardTier } from './types';

export type EncounterCatalogKind =
  | 'monster'
  | 'trainer'
  | 'merchant'
  | 'event'
  | 'pedestal';

export type MonsterBoardItem = {
  templateId: string;
  tier: CardTier;
  enchant?: string;
  socket?: number;
  size?: CardSize;
  stats?: CardStats;
};

export type MonsterSkill = {
  templateId: string;
  tier: CardTier;
};

export type MonsterDefinition = {
  monsterId: string;
  level: number;
  health: number;
  gold: number;
  xp: number;
  board: MonsterBoardItem[];
  skills?: MonsterSkill[];
};

export type ShopReroll = {
  max: number;
  cost: number;
  increase?: number;
  maxCost?: number;
};

export type ShopHeroScope =
  | 'selected'
  | 'all'
  | 'commonAndSelected'
  | 'excludeSelected'
  | 'fixed'
  | 'neutral';

export type ShopGroup = {
  cardTypes?: string[];
  tagsAny?: string[];
  tagsNone?: string[];
  hiddenTagsAny?: string[];
  sizesAny?: string[];
  tiersAny?: string[];
  heroesAny?: string[];
  heroScope?: ShopHeroScope;
  onlyHero?: boolean;
  enchantmentEligible?: boolean;
  explicitIds?: string[];
};

export type ShopDefinition = {
  cardType?: string;
  slots?: number;
  isFree?: boolean;
  canSelectMultiple?: boolean;
  reroll?: ShopReroll;
  forcedTiers?: CardTier[];
  ignoreTierTable?: boolean;
  downShiftTier?: boolean;
  groups?: ShopGroup[];
};

export type EncounterOption = {
  id: string;
  title: string;
  description?: string;
  cost?: number;
  nextEncounterId?: string;
};

export type PedestalDefinition = {
  behavior: string;
  enchantment?: string;
};

export type EncounterDefinition = {
  kind: EncounterCatalogKind;
  title: string;
  internalName?: string;
  description?: string;
  tier?: CardTier;
  heroes?: string[];
  eligibility?: string;
  codexVisible?: boolean;
  minDay?: number;
  maxDay?: number;
  monster?: MonsterDefinition;
  shop?: ShopDefinition;
  options?: EncounterOption[];
  spawns?: string[];
  pedestal?: PedestalDefinition;
};

export type CardFilterMeta = {
  hiddenTags?: string[];
  eligible?: string;
  enchantable?: boolean;
};

export type EncounterCatalogData = {
  encounters: Record<string, EncounterDefinition>;
  cardMeta: Record<string, CardFilterMeta>;
};
