import contract from '../catalog/contract.json';

function keys<T extends object>(table: T): readonly (keyof T)[] {
  return Object.keys(table) as (keyof T)[];
}

export const GAME_ICON_KEYS = keys(contract.icons);
export const CARD_CHROME_KEYS = keys(contract.cardChrome);
export const HEROES = keys(contract.heroCodes);

const tierKeys = keys(contract.tierOrder);
// oxlint-disable-next-line unicorn/no-array-sort -- Older WebView2 needs sort on a copy.
export const cardTiers: typeof tierKeys = [...tierKeys].sort(
  (a, b) => contract.tierOrder[a] - contract.tierOrder[b]
);
export const enchantments = keys(contract.enchantmentKeywords);

export type CardTier = (typeof cardTiers)[number];
export type Enchantment = (typeof enchantments)[number];
export type GameIconKey = (typeof GAME_ICON_KEYS)[number];
export type CardChromeKey = (typeof CARD_CHROME_KEYS)[number];
