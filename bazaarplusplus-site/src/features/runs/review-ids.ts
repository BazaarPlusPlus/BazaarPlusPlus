/**
 * The ids a review awards and their helpers, kept apart so the History page
 * and the share card read them without the review module.
 */

export const REVIEW_TITLES = [
  'grand_calculator',
  'god_hand_master',
  'maverick_master',
  'iron_merchant',
  'bold_merchant',
  'bazaar_traveler'
] as const;
export type ReviewTitleId = (typeof REVIEW_TITLES)[number];

export const REVIEW_BADGES = [
  'buzzer_beater',
  'flawless_sovereign',
  'comeback_king',
  'contrarian_ace',
  'hp_magician',
  'marathon_veteran',
  'giant_slayer',
  'lucky_emperor',
  'iron_head',
  'expeditioner',
  'big_spender_patron',
  'curio_hunter',
  'xp_maniac',
  'gold_hoarder',
  'daylight_spender'
] as const;
export type ReviewBadgeId = (typeof REVIEW_BADGES)[number];

export type ReviewBadgeRarity = 'legendary' | 'epic' | 'rare' | 'style';
export const REVIEW_BADGE_RARITY: Record<ReviewBadgeId, ReviewBadgeRarity> = {
  buzzer_beater: 'legendary',
  flawless_sovereign: 'epic',
  comeback_king: 'epic',
  contrarian_ace: 'epic',
  hp_magician: 'rare',
  marathon_veteran: 'rare',
  giant_slayer: 'rare',
  lucky_emperor: 'rare',
  iron_head: 'style',
  expeditioner: 'style',
  big_spender_patron: 'style',
  curio_hunter: 'style',
  xp_maniac: 'style',
  gold_hoarder: 'style',
  daylight_spender: 'style'
};

/** The badges one Run shows; the account keeps every badge it earned. */
export const MAX_BADGES = 4;

/** A buzzer beater also earns these; one Run shows only the buzzer beater. */
const BUZZER_BEATER_SUBSETS: readonly ReviewBadgeId[] = [
  'comeback_king',
  'marathon_veteran'
];

/** The known badges of one Run, rarest first, at most `MAX_BADGES`. */
export function displayRunBadges(badges: readonly string[]): ReviewBadgeId[] {
  const earned = new Set(badges);
  const hidden = earned.has('buzzer_beater') ? BUZZER_BEATER_SUBSETS : [];
  return REVIEW_BADGES.filter(
    (id) => earned.has(id) && !hidden.includes(id)
  ).slice(0, MAX_BADGES);
}

export const REVIEW_TAGS = [
  'brilliant',
  'lucky_hit',
  'giant_slay',
  'masterstroke',
  'bold_bet',
  'missed_chance'
] as const;
export type ReviewTagId = (typeof REVIEW_TAGS)[number];

export type EarnedAchievement = {
  kind: 'titles' | 'badges';
  id: ReviewTitleId | ReviewBadgeId;
  count: number;
};

/** The titles and badges this build knows that were earned at least once, titles first. */
export function earnedAchievements(counts: {
  titles: Readonly<Record<string, number>>;
  badges: Readonly<Record<string, number>>;
}): EarnedAchievement[] {
  const earned = (
    kind: EarnedAchievement['kind'],
    ids: readonly (ReviewTitleId | ReviewBadgeId)[],
    table: Readonly<Record<string, number>>
  ) =>
    ids.flatMap((id) => {
      const times = Object.hasOwn(table, id) ? table[id] : 0;
      return times > 0 ? [{ kind, id, count: times }] : [];
    });
  return [
    ...earned('titles', REVIEW_TITLES, counts.titles),
    ...earned('badges', REVIEW_BADGES, counts.badges)
  ];
}

/** The titles and badges a player can earn: the catalog's progress total. */
export const ACHIEVEMENT_TOTAL = REVIEW_TITLES.length + REVIEW_BADGES.length;

/** The copy of an id the server sent, or undefined for one this build does not know. */
export function known<T>(
  table: Readonly<Record<string, T>>,
  id: string | null
): T | undefined {
  return id !== null && Object.hasOwn(table, id) ? table[id] : undefined;
}

export type ReviewIconKind = 'titles' | 'tags' | 'badges';

/** An icon in `public/review-icons/`; the share card draws the same files. */
export function reviewIconSrc(kind: ReviewIconKind, id: string): string {
  return `/review-icons/${kind}/${id}.png`;
}
