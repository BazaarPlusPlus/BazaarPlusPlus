import type { CardDefinition } from './CardDetail';
import type {
  CardFilterMeta,
  EncounterDefinition,
  ShopGroup
} from './encounter-types';
import { heroDisplayKey } from './hero-identity';
import {
  cardTiers,
  type CardGem,
  type CardStats,
  type CardTier
} from './types';

const TIER_RANK: Record<string, number> = Object.fromEntries(
  cardTiers.map((tier, index) => [tier, index])
);

export function liveCardStats(
  attributes: Record<string, number> = {}
): CardStats | undefined {
  const stats = cardStatsFromAttributes(attributes);
  const max = attributes.AmmoMax;
  return max > 0
    ? { ...stats, ammo: { current: attributes.Ammo ?? max, max } }
    : stats;
}

/** Derive native 2D board stats (gems, multicast, ammo) from one tier's GameData attributes. */
export function cardStatsFromAttributes(
  attributes: Record<string, number | undefined> | null | undefined
): CardStats | undefined {
  if (!attributes) return undefined;
  const hasLifesteal = (attributes.Lifesteal ?? 0) > 0;
  // Matches the game's CardGemGroupBase.gemAttributeTypes display order.
  const specs: Array<[string, CardGem['kind']]> = [
    ['DamageAmount', hasLifesteal ? 'lifesteal' : 'damage'],
    ['HealAmount', 'heal'],
    ['ShieldApplyAmount', 'shield'],
    ['BurnApplyAmount', 'burn'],
    ['PoisonApplyAmount', 'poison'],
    ['RegenApplyAmount', 'regen']
  ];
  const gems: CardGem[] = [];
  for (const [key, kind] of specs) {
    const val = attributes[key];
    if (typeof val === 'number' && val > 0) {
      gems.push({ kind, value: Math.round(val) });
    }
  }
  const rawMulticast = attributes.Multicast;
  const multicast =
    typeof rawMulticast === 'number' && Math.round(rawMulticast) > 1
      ? Math.round(rawMulticast)
      : undefined;
  const rawAmmo = attributes.AmmoMax;
  const ammo =
    typeof rawAmmo === 'number' && Math.round(rawAmmo) > 0
      ? { current: Math.round(rawAmmo), max: Math.round(rawAmmo) }
      : undefined;
  if (!gems.length && multicast === undefined && !ammo) return undefined;
  return {
    ...(gems.length ? { gems } : {}),
    ...(multicast !== undefined ? { multicast } : {}),
    ...(ammo ? { ammo } : {})
  };
}

export type ResolvedPoolEntry = {
  id: string;
  definition: CardDefinition;
  tier: CardTier;
};

function overlaps(
  values: readonly string[] | undefined,
  required: readonly string[]
): boolean {
  if (!values?.length) return false;
  return required.some((item) => values.includes(item));
}

function normalizeHeroTag(hero: string): string {
  return heroDisplayKey(hero) ?? hero;
}

function matchesHero(
  group: ShopGroup,
  cardHeroes: readonly string[],
  selectedHero: string | null
): boolean {
  const scope = group.heroScope ?? 'selected';
  const heroes = (cardHeroes.length ? cardHeroes : ['Common']).map(
    normalizeHeroTag
  );
  const targetSelected = selectedHero ? normalizeHeroTag(selectedHero) : null;
  const matchesTarget = (hero: string) => {
    const target = normalizeHeroTag(hero);
    return group.onlyHero
      ? heroes.length === 1 && heroes[0] === target
      : heroes.includes(target);
  };

  if (scope === 'neutral') {
    return heroes.includes('Common');
  }
  if (scope === 'fixed') {
    if (!group.heroesAny?.length) return false;
    return group.heroesAny.some(matchesTarget);
  }
  if (scope === 'all') {
    return targetSelected ? matchesTarget(targetSelected) : true;
  }
  if (scope === 'excludeSelected') {
    // Stickybeans sells other Heroes' items only, never Common ones.
    if (heroes.includes('Common')) return false;
    return !targetSelected || !heroes.includes(targetSelected);
  }
  if (scope === 'commonAndSelected') {
    if (!targetSelected) return true;
    return heroes.includes('Common') || matchesTarget(targetSelected);
  }
  if (!targetSelected) return true;
  return matchesTarget(targetSelected);
}

function matchesGroup(
  id: string,
  def: CardDefinition,
  meta: CardFilterMeta | undefined,
  group: ShopGroup,
  selectedHero: string | null,
  forcedTiers: readonly CardTier[] | undefined
): boolean {
  if (group.explicitIds?.length) {
    return group.explicitIds.some((explicit) => explicit.toLowerCase() === id);
  }
  if (meta?.eligible && meta.eligible !== 'Always') {
    return false;
  }
  if (group.cardTypes?.length) {
    if (!def.type || !group.cardTypes.includes(def.type)) return false;
  }
  if (group.tagsNone?.length && overlaps(def.tags, group.tagsNone)) {
    return false;
  }
  if (group.tagsAny?.length && !overlaps(def.tags, group.tagsAny)) {
    return false;
  }
  if (
    group.hiddenTagsAny?.length &&
    !overlaps(meta?.hiddenTags, group.hiddenTagsAny)
  ) {
    return false;
  }
  if (group.sizesAny?.length && !group.sizesAny.includes(def.size)) {
    return false;
  }
  if (group.tiersAny?.length && !group.tiersAny.includes(def.startingTier)) {
    return false;
  }
  if (forcedTiers?.length) {
    const maxForced = Math.max(...forcedTiers.map((t) => TIER_RANK[t] ?? 0));
    const startRank = TIER_RANK[def.startingTier] ?? 0;
    if (startRank > maxForced) return false;
  }
  if (group.enchantmentEligible && !meta?.enchantable) {
    return false;
  }
  return matchesHero(group, def.heroes ?? [], selectedHero);
}

/**
 * Evaluate a merchant or trainer encounter's structured `shop.groups` against the loaded
 * Card Text definitions and `cardMeta` filter table for a hero filter (`null` = all heroes).
 */
export function resolveShopOfferPool(
  encounter: EncounterDefinition,
  cards: Record<string, CardDefinition> | undefined,
  cardMeta: Record<string, CardFilterMeta> | undefined,
  selectedHero: string | null = null
): ResolvedPoolEntry[] {
  const shop = encounter.shop;
  if (!shop?.groups?.length || !cards) return [];
  const forced = shop.forcedTiers;
  const minForcedTier = forced?.length ? forced[0] : undefined;
  const out: ResolvedPoolEntry[] = [];
  for (const [id, def] of Object.entries(cards)) {
    const meta = cardMeta?.[id];
    const matched = shop.groups.some((group) =>
      matchesGroup(id, def, meta, group, selectedHero, forced)
    );
    if (!matched) continue;
    const tier: CardTier =
      minForcedTier &&
      (TIER_RANK[minForcedTier] ?? 0) >= (TIER_RANK[def.startingTier] ?? 0)
        ? minForcedTier
        : def.startingTier;
    out.push({ id, definition: def, tier });
  }
  out.sort((a, b) => {
    const tierDiff = (TIER_RANK[a.tier] ?? 0) - (TIER_RANK[b.tier] ?? 0);
    if (tierDiff !== 0) return tierDiff;
    return (a.definition.title ?? a.id).localeCompare(
      b.definition.title ?? b.id
    );
  });
  return out;
}
