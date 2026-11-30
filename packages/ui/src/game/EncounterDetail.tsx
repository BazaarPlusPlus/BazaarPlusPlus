import { useMemo, useState } from 'react';
import { Button } from '../Button';
import { CardTile, SkillTile, TierLabel, type GameCard } from './Card';
import {
  useCardDefinitions,
  useEncounterCatalog,
  useOptionalCardCatalog
} from './catalog';
import { EncounterArt, EncounterTile } from './EncounterTile';
import {
  cardStatsFromAttributes,
  resolveShopOfferPool
} from './encounter-logic';
import type { EncounterDefinition } from './encounter-types';
import { MonsterDetail } from './MonsterDetail';
import { fillTerm, gameTerms, type GameLocale } from './terms';
import { enchantments, type CardSize } from './types';

const INITIAL_POOL_LIMIT = 24;
const SIZE_TO_SLOTS: Record<string, CardSize> = {
  Small: 1,
  Medium: 2,
  Large: 3
};

const KNOWN_HEROES = [
  'Vanessa',
  'Pygmalien',
  'Dooley',
  'Jules',
  'Mak',
  'Stelle',
  'Karnok',
  'Hero8'
] as const;

const HERO_LABELS: Record<GameLocale, Record<string, string>> = {
  en: {
    Vanessa: 'Vanessa',
    Pygmalien: 'Pygmalien',
    Dooley: 'Dooley',
    Jules: 'Jules',
    Mak: 'Mak',
    Stelle: 'Stelle',
    Karnok: 'Karnok',
    Hero8: 'The Dragons',
    Common: 'Neutral'
  },
  zh: {
    Vanessa: '瓦内莎',
    Pygmalien: '皮格马利翁',
    Dooley: '杜利',
    Jules: '朱尔斯',
    Mak: '马克',
    Stelle: '斯黛尔',
    Karnok: '卡诺克',
    Hero8: '龙裔',
    Common: '中立'
  }
};

const HIDDEN_TAG_LABELS: Record<GameLocale, Record<string, string>> = {
  en: {
    Burn: 'Burn',
    Poison: 'Poison',
    Shield: 'Shield',
    Heal: 'Heal',
    Regen: 'Regeneration',
    Damage: 'Damage',
    Freeze: 'Freeze',
    Slow: 'Slow',
    Haste: 'Haste',
    Crit: 'Crit',
    Ammo: 'Ammo',
    Economy: 'Economy',
    Gold: 'Gold',
    Health: 'Health',
    HealthMax: 'Max Health',
    Lifesteal: 'Lifesteal',
    Cooldown: 'Cooldown',
    Charge: 'Charge',
    Multicast: 'Multicast',
    Value: 'Value',
    Income: 'Income',
    ShieldReference: 'Shield',
    DamageReference: 'Damage',
    BurnReference: 'Burn',
    PoisonReference: 'Poison',
    HealReference: 'Heal',
    RegenReference: 'Regeneration',
    FreezeReference: 'Freeze',
    SlowReference: 'Slow',
    HasteReference: 'Haste',
    AmmoReference: 'Ammo',
    PotionReference: 'Potion',
    CritReference: 'Crit',
    HealthReference: 'Health',
    ValueReference: 'Value'
  },
  zh: {
    Burn: '灼烧',
    Poison: '中毒',
    Shield: '护盾',
    Heal: '治疗',
    Regen: '再生',
    Damage: '伤害',
    Freeze: '冻结',
    Slow: '减速',
    Haste: '加速',
    Crit: '暴击',
    Ammo: '弹药',
    Economy: '经济',
    Gold: '金币',
    Health: '生命',
    HealthMax: '最大生命',
    Lifesteal: '吸血',
    Cooldown: '冷却',
    Charge: '充能',
    Multicast: '多重施放',
    Value: '价值',
    Income: '收入',
    ShieldReference: '护盾',
    DamageReference: '伤害',
    BurnReference: '灼烧',
    PoisonReference: '中毒',
    HealReference: '治疗',
    RegenReference: '再生',
    FreezeReference: '冻结',
    SlowReference: '减速',
    HasteReference: '加速',
    AmmoReference: '弹药',
    PotionReference: '药水',
    CritReference: '暴击',
    HealthReference: '生命',
    ValueReference: '价值'
  }
};

function formatShopTag(
  raw: string,
  tagLabels: Record<string, string>,
  locale: GameLocale
): string {
  const normalized = raw.endsWith('Reference')
    ? raw.slice(0, -'Reference'.length)
    : raw;
  return (
    tagLabels[raw] ||
    tagLabels[normalized] ||
    HIDDEN_TAG_LABELS[locale][raw] ||
    HIDDEN_TAG_LABELS[locale][normalized] ||
    normalized
  );
}

function heroLabel(hero: string, locale: GameLocale, fallbackCommon: string) {
  if (hero === 'Common') return fallbackCommon;
  return HERO_LABELS[locale][hero] ?? hero;
}

export function EncounterDetail({
  encounter,
  definition,
  titleId,
  preview = false,
  locale = 'zh'
}: {
  encounter: GameCard;
  definition?: EncounterDefinition;
  titleId?: string;
  /** Compact summary for hover preview boxes. */
  preview?: boolean;
  locale?: GameLocale;
}) {
  const catalog = useOptionalCardCatalog();
  const activeLocale = catalog?.locale ?? locale;

  if (definition?.kind === 'monster' && definition.monster) {
    return (
      <MonsterDetail
        encounter={encounter}
        definition={definition}
        titleId={titleId}
        preview={preview}
        locale={activeLocale}
      />
    );
  }

  return (
    <NonMonsterEncounterDetail
      encounter={encounter}
      definition={definition}
      titleId={titleId}
      preview={preview}
      locale={activeLocale}
    />
  );
}

function NonMonsterEncounterDetail({
  encounter,
  definition,
  titleId,
  preview,
  locale
}: {
  encounter: GameCard;
  definition?: EncounterDefinition;
  titleId?: string;
  preview: boolean;
  locale: GameLocale;
}) {
  const catalog = useOptionalCardCatalog();
  const terms = catalog?.terms ?? gameTerms[locale];
  const encTerms = terms.encounter;
  const needsCards = !preview && Boolean(definition?.shop);
  const needsEncounters =
    !preview &&
    Boolean(
      definition?.shop ||
      definition?.spawns?.length ||
      definition?.options?.some((o) => o.nextEncounterId)
    );
  const { cards, tagLabels } = useCardDefinitions(needsCards);
  const { encounters: allEncounters, cardMeta } =
    useEncounterCatalog(needsEncounters);
  const [selectedHero, setSelectedHero] = useState<string | null>(null);
  const [expandedPool, setExpandedPool] = useState(false);

  const title = definition?.title || encounter.name;
  const kind = definition?.kind ?? 'event';
  const tier = definition?.tier ?? encounter.tier;
  const tierLabel = tier ? terms.tiers[tier] : encounter.tierLabel;
  const shop = definition?.shop;

  const availableHeroes = useMemo(() => {
    const raw = definition?.heroes ?? [];
    if (!raw.length || raw.includes('Common')) return [...KNOWN_HEROES];
    return raw.filter((h) => h !== 'Common');
  }, [definition?.heroes]);

  const effectiveHero =
    selectedHero && availableHeroes.includes(selectedHero)
      ? selectedHero
      : availableHeroes.length === 1
        ? availableHeroes[0]
        : null;

  const pool = useMemo(() => {
    if (!definition?.shop || preview) return [];
    return resolveShopOfferPool(definition, cards, cardMeta, effectiveHero);
  }, [definition, cards, cardMeta, effectiveHero, preview]);

  const visiblePool = expandedPool ? pool : pool.slice(0, INITIAL_POOL_LIMIT);

  const shopTagBadges = useMemo(() => {
    if (!shop?.groups?.length) return [];
    const badges = new Set<string>();
    for (const g of shop.groups) {
      for (const t of g.tagsAny ?? [])
        badges.add(formatShopTag(t, tagLabels, locale));
      for (const t of g.hiddenTagsAny ?? [])
        badges.add(formatShopTag(t, tagLabels, locale));
      for (const s of g.sizesAny ?? []) badges.add(terms.card.sizes[s] || s);
    }
    return [...badges];
  }, [shop, tagLabels, locale, terms.card.sizes]);

  const dayText =
    definition?.minDay !== undefined && definition?.maxDay !== undefined
      ? fillTerm(encTerms.dayRange, {
          min: definition.minDay,
          max: definition.maxDay
        })
      : definition?.minDay !== undefined
        ? fillTerm(encTerms.dayMin, { min: definition.minDay })
        : null;

  const pedestalText = useMemo(() => {
    const ped = definition?.pedestal;
    if (!ped) return null;
    if (ped.behavior === 'enchant' && ped.enchantment) {
      const known = enchantments.find((e) => e === ped.enchantment);
      const label = known ? terms.enchantments[known] : ped.enchantment;
      return fillTerm(encTerms.enchantBehavior, { enchant: label });
    }
    if (ped.behavior === 'enchant-random') {
      return encTerms.enchantRandomBehavior;
    }
    if (ped.behavior === 'upgrade') {
      return encTerms.upgradeBehavior;
    }
    return null;
  }, [definition?.pedestal, encTerms, terms.enchantments]);

  return (
    <article
      className="bpp-encounter-detail"
      data-kind={kind}
      data-preview={preview || undefined}
    >
      <header className="bpp-encounter-detail-head">
        <EncounterArt encounter={encounter} />
        <div className="bpp-encounter-detail-title">
          <div className="bpp-encounter-detail-badges">
            <span className="bpp-encounter-kind-pill" data-kind={kind}>
              {encTerms.kinds[kind]}
            </span>
            <TierLabel label={tierLabel} />
            {dayText && (
              <span className="bpp-encounter-meta-pill">{dayText}</span>
            )}
          </div>
          <h2 id={titleId}>{title}</h2>
          {definition?.description && (
            <p className="bpp-encounter-detail-desc">
              {definition.description}
            </p>
          )}
          {definition?.heroes &&
            definition.heroes.length > 0 &&
            !definition.heroes.includes('Common') && (
              <ul className="bpp-detail-tags">
                {definition.heroes.map((h) => (
                  <li key={h}>{heroLabel(h, locale, encTerms.commonHero)}</li>
                ))}
              </ul>
            )}
        </div>
      </header>

      {!definition ? (
        <p className="bpp-detail-empty">{encTerms.unavailable}</p>
      ) : preview ? (
        <div className="bpp-encounter-preview-summary">
          {shop && (
            <>
              {shop.slots && (
                <span>{fillTerm(encTerms.slots, { n: shop.slots })}</span>
              )}
              {shop.reroll && (
                <span>
                  {fillTerm(encTerms.reroll, {
                    cost: shop.reroll.cost,
                    max: shop.reroll.max
                  })}
                </span>
              )}
              {shop.isFree && <span>{encTerms.free}</span>}
            </>
          )}
          {definition.options && definition.options.length > 0 && (
            <ul className="bpp-encounter-preview-options">
              {definition.options.slice(0, 3).map((opt) => (
                <li key={opt.id}>{opt.title}</li>
              ))}
            </ul>
          )}
          {pedestalText && <span>{pedestalText}</span>}
        </div>
      ) : (
        <div className="bpp-encounter-sections">
          {pedestalText && (
            <p className="bpp-encounter-pedestal-note">{pedestalText}</p>
          )}

          {definition.options && definition.options.length > 0 && (
            <section className="bpp-encounter-section">
              <h3>{encTerms.options}</h3>
              <ul className="bpp-encounter-options">
                {definition.options.map((opt) => {
                  const stepArt = catalog?.card({
                    templateId: opt.id,
                    tier: null,
                    enchant: null,
                    name: opt.title
                  }).art;
                  const nextEnc = opt.nextEncounterId
                    ? allEncounters?.[opt.nextEncounterId.toLowerCase()]
                    : undefined;
                  return (
                    <li key={opt.id} className="bpp-encounter-option">
                      {stepArt && (
                        <img
                          className="bpp-encounter-option-art"
                          src={stepArt}
                          alt=""
                          width={40}
                          height={40}
                          loading="lazy"
                        />
                      )}
                      <div className="bpp-encounter-option-body">
                        <div className="bpp-encounter-option-head">
                          <strong>{opt.title}</strong>
                          {opt.cost !== undefined && opt.cost > 0 && (
                            <span className="bpp-encounter-option-cost">
                              {fillTerm(encTerms.cost, { n: opt.cost })}
                            </span>
                          )}
                        </div>
                        {opt.description && (
                          <p className="bpp-encounter-option-desc">
                            {opt.description}
                          </p>
                        )}
                        {opt.nextEncounterId && catalog && (
                          <div className="bpp-encounter-option-next">
                            <EncounterTile
                              compact
                              encounter={catalog.card({
                                templateId: opt.nextEncounterId,
                                type:
                                  nextEnc?.kind === 'monster'
                                    ? 'CombatEncounter'
                                    : 'EventEncounter',
                                tier: nextEnc?.tier ?? null,
                                enchant: null,
                                name: nextEnc?.title ?? null
                              })}
                              meta={
                                nextEnc
                                  ? encTerms.kinds[nextEnc.kind]
                                  : undefined
                              }
                            />
                          </div>
                        )}
                      </div>
                    </li>
                  );
                })}
              </ul>
            </section>
          )}

          {definition.spawns && definition.spawns.length > 0 && catalog && (
            <section className="bpp-encounter-section">
              <h3>{encTerms.spawns}</h3>
              <div className="bpp-encounter-spawns">
                {definition.spawns.map((spawnId) => {
                  const spawned = allEncounters?.[spawnId.toLowerCase()];
                  return (
                    <EncounterTile
                      key={spawnId}
                      compact
                      encounter={catalog.card({
                        templateId: spawnId,
                        type:
                          spawned?.kind === 'monster'
                            ? 'CombatEncounter'
                            : 'EventEncounter',
                        tier: spawned?.tier ?? null,
                        enchant: null,
                        name: spawned?.title ?? null
                      })}
                      meta={spawned ? encTerms.kinds[spawned.kind] : undefined}
                    />
                  );
                })}
              </div>
            </section>
          )}

          {shop && (
            <section className="bpp-encounter-section">
              <div className="bpp-shop-rules">
                {shop.slots && (
                  <span className="bpp-encounter-meta-pill">
                    {fillTerm(encTerms.slots, { n: shop.slots })}
                  </span>
                )}
                {shop.reroll && (
                  <span className="bpp-encounter-meta-pill">
                    {fillTerm(encTerms.reroll, {
                      cost: shop.reroll.cost,
                      max: shop.reroll.max
                    })}
                  </span>
                )}
                {shop.isFree && (
                  <span className="bpp-encounter-meta-pill">
                    {encTerms.free}
                  </span>
                )}
                {shop.canSelectMultiple && (
                  <span className="bpp-encounter-meta-pill">
                    {encTerms.multiBuy}
                  </span>
                )}
                {shop.forcedTiers && shop.forcedTiers.length > 0 && (
                  <span className="bpp-encounter-meta-pill">
                    {encTerms.forcedTiers}:{' '}
                    {shop.forcedTiers
                      .map((t) => terms.tiers[t] ?? t)
                      .join(' / ')}
                  </span>
                )}
                {shopTagBadges.map((tag) => (
                  <span key={tag} className="bpp-encounter-meta-pill">
                    {tag}
                  </span>
                ))}
              </div>

              <div className="bpp-shop-pool-head">
                <h3>{encTerms.offerPool}</h3>
                <span className="bpp-shop-pool-count">
                  {fillTerm(encTerms.offerPoolCount, { n: pool.length })}
                </span>
              </div>

              {availableHeroes.length > 1 && (
                <div
                  className="bpp-shop-hero-filter"
                  role="group"
                  aria-label={encTerms.heroFilter}
                >
                  <button
                    type="button"
                    className="bpp-shop-hero-pill"
                    aria-pressed={effectiveHero === null}
                    onClick={() => {
                      setSelectedHero(null);
                      setExpandedPool(false);
                    }}
                  >
                    {encTerms.allHeroes}
                  </button>
                  {availableHeroes.map((hero) => (
                    <button
                      key={hero}
                      type="button"
                      className="bpp-shop-hero-pill"
                      aria-pressed={effectiveHero === hero}
                      onClick={() => {
                        setSelectedHero(hero);
                        setExpandedPool(false);
                      }}
                    >
                      {heroLabel(hero, locale, encTerms.commonHero)}
                    </button>
                  ))}
                </div>
              )}

              {pool.length === 0 ? (
                <p className="bpp-detail-empty">{encTerms.offerPoolEmpty}</p>
              ) : shop.cardType === 'Skill' ? (
                <div className="bpp-shop-skill-grid">
                  {visiblePool.map((entry) => {
                    if (!catalog) return null;
                    const card = catalog.card({
                      templateId: entry.id,
                      type: 'Skill',
                      tier: entry.tier,
                      enchant: null,
                      name: entry.definition.title
                    });
                    return <SkillTile key={entry.id} card={card} showName />;
                  })}
                </div>
              ) : (
                <div className="bpp-shop-item-grid">
                  {visiblePool.map((entry) => {
                    if (!catalog) return null;
                    const size = SIZE_TO_SLOTS[entry.definition.size] ?? 2;
                    const base = catalog.card({
                      templateId: entry.id,
                      type: 'Item',
                      tier: entry.tier,
                      enchant: null,
                      size,
                      name: entry.definition.title
                    });
                    const stats = cardStatsFromAttributes(
                      entry.definition.attributes[entry.tier]
                    );
                    return (
                      <CardTile
                        key={entry.id}
                        card={stats ? { ...base, stats } : base}
                        nameLayout="below"
                      />
                    );
                  })}
                </div>
              )}

              {!expandedPool && pool.length > INITIAL_POOL_LIMIT && (
                <div className="bpp-shop-pool-more">
                  <Button
                    variant="secondary"
                    size="sm"
                    onClick={() => setExpandedPool(true)}
                  >
                    {fillTerm(encTerms.showAllPool, { n: pool.length })}
                  </Button>
                </div>
              )}
            </section>
          )}
        </div>
      )}
    </article>
  );
}
