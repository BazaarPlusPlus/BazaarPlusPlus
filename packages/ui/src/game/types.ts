export type CardSize = 1 | 2 | 3;
export type CardFrameMode = 'auto' | 'css';
export type CardGemKind =
  | 'damage'
  | 'burn'
  | 'heal'
  | 'shield'
  | 'poison'
  | 'regen'
  | 'lifesteal';
export type CardGem = {
  kind: CardGemKind;
  value: number;
};
export type CardAmmo = {
  current: number;
  max: number;
};
export type CardStats = {
  gems?: readonly CardGem[];
  multicast?: number;
  ammo?: CardAmmo;
};
export type { EncounterArtLayers } from '../catalog';
export {
  cardTiers,
  enchantments,
  type CardTier,
  type Enchantment
} from './catalog-keys';
