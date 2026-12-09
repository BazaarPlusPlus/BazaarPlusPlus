/**
 * Canonical game UI/status/keyword icon keys emitted by
 * `bazaarplusplus-installer/src-tauri/card-catalog/src/extract.rs` (`UI_ICONS`).
 */
export const GAME_ICON_KEYS = [
  'ammo',
  'burn',
  'caution',
  'charge',
  'coins',
  'reroll',
  'cooldown',
  'crit',
  'gem',
  'damage',
  'destroy',
  'flying',
  'freeze',
  'fusion',
  'haste',
  'heal',
  'income',
  'joy',
  'lifesteal',
  'health',
  'multicast',
  'poison',
  'rage',
  'regen',
  'reload',
  'repeatable',
  'shield',
  'slow',
  'strength',
  'tempo',
  'toughness',
  'transform',
  'upgrade',
  'warning',
  'stat-health',
  'xp',
  'stat-coins',
  'prestige',
  'prestige-broken',
  'trophy-bronze',
  'trophy-silver',
  'trophy-gold',
  'trophy-diamond',
  'rank-bronze',
  'rank-silver',
  'rank-gold',
  'rank-diamond',
  'rank-legendary'
] as const;

export type GameIconKey = (typeof GAME_ICON_KEYS)[number];

/**
 * Canonical 2D card chrome sprite keys emitted by
 * `bazaarplusplus-installer/src-tauri/card-catalog/src/extract.rs` (`CARD_CHROME_SPRITES`).
 */
export const CARD_CHROME_KEYS = [
  'frame-bronze-1',
  'frame-bronze-2',
  'frame-bronze-3',
  'frame-silver-1',
  'frame-silver-2',
  'frame-silver-3',
  'frame-gold-1',
  'frame-gold-2',
  'frame-gold-3',
  'frame-diamond-1',
  'frame-diamond-2',
  'frame-diamond-3',
  'frame-legendary-1',
  'frame-legendary-2',
  'frame-legendary-3',
  'frame-bronze-skill',
  'frame-silver-skill',
  'frame-gold-skill',
  'frame-diamond-skill',
  'frame-legendary-skill',
  'gem-damage',
  'gem-burn',
  'gem-heal',
  'gem-shield',
  'gem-poison',
  'gem-regen',
  'gem-lifesteal',
  'ammo-bar',
  'ammo-pip-glow',
  'ammo-pip-empty',
  'multicast-plate'
] as const;

export type CardChromeKey = (typeof CARD_CHROME_KEYS)[number];
