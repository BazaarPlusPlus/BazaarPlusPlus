import { useMemo, useState } from 'react';
import { Button } from '../Button';
import { cx } from '../cx';
import { FilterPill } from '../FilterPill';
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
import { HEROES } from './catalog-keys';
import { canonicalHeroId, heroName } from './hero-identity';
import { MonsterDetail } from './MonsterDetail';
import {
  fillTerm,
  gameTerms,
  hiddenTagLabels,
  tagLabelOverrides,
  type GameLocale
} from './terms';
import { enchantments, type CardSize } from './types';

const INITIAL_POOL_LIMIT = 24;
const SIZE_TO_SLOTS: Record<string, CardSize> = {
  Small: 1,
  Medium: 2,
  Large: 3
};

export function formatEncounterText(raw: string): string {
  return raw
    .replaceAll('\\n', '\n')
    .replaceAll(/\r\n?/g, '\n')
    .replaceAll(/[ \t]*\[[^[\]]*\{(?:ability|aura)\.[^}]+\}[^[\]]*\]/g, '')
    .replaceAll(/\{(?:ability|aura)\.[^}]+\}/g, '?')
    .replaceAll(/(\d+(?:\.\d+)?)\s*\u79d2\s*\u79d2/g, '$1 \u79d2')
    .replaceAll(/(\d+(?:\.\d+)?)s\s+seconds?(?:\(s\))?/gi, '$1s')
    .trim();
}

function formatShopTag(
  raw: string,
  tagLabels: Record<string, string>,
  locale: GameLocale
): string {
  const normalized = raw.endsWith('Reference')
    ? raw.slice(0, -'Reference'.length)
    : raw;
  return (
    tagLabelOverrides[locale][raw] ||
    tagLabelOverrides[locale][normalized] ||
    tagLabels[raw] ||
    tagLabels[normalized] ||
    hiddenTagLabels[locale][raw] ||
    hiddenTagLabels[locale][normalized] ||
    normalized
  );
}

export function EncounterDetail({
  encounter,
  definition,
  titleId,
  preview = false,
  locale = 'en',
  className
}: {
  encounter: GameCard;
  definition?: EncounterDefinition;
  titleId?: string;
  /** Compact summary for hover preview boxes. */
  preview?: boolean;
  locale?: GameLocale;
  className?: string;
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
        className={className}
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
      className={className}
    />
  );
}

function NonMonsterEncounterDetail({
  encounter,
  definition,
  titleId,
  preview,
  locale,
  className
}: {
  encounter: GameCard;
  definition?: EncounterDefinition;
  titleId?: string;
  preview: boolean;
  locale: GameLocale;
  className?: string;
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
    if (!raw.length || raw.some((h) => h.toLowerCase() === 'common')) {
      return [...HEROES];
    }
    const out: string[] = [];
    for (const h of raw) {
      const canonical = canonicalHeroId(h) ?? h;
      if (!out.includes(canonical)) out.push(canonical);
    }
    return out;
  }, [definition?.heroes]);

  const effectiveHero =
    selectedHero && availableHeroes.includes(selectedHero)
      ? selectedHero
      : availableHeroes.length === 1
        ? availableHeroes[0]
        : null;

  const isEncounterOnlyShop = useMemo(() => {
    if (!shop?.groups?.length) return false;
    return shop.groups.every(
      (g) =>
        g.cardTypes?.length &&
        g.cardTypes.every((ct) => ct !== 'Item' && ct !== 'Skill')
    );
  }, [shop]);

  const pool = useMemo(() => {
    if (!definition?.shop || preview || isEncounterOnlyShop) return [];
    return resolveShopOfferPool(definition, cards, cardMeta, effectiveHero);
  }, [
    definition,
    cards,
    cardMeta,
    effectiveHero,
    preview,
    isEncounterOnlyShop
  ]);

  const visiblePool = expandedPool ? pool : pool.slice(0, INITIAL_POOL_LIMIT);

  const shopTagBadges = useMemo(() => {
    if (!shop?.groups?.length) return [];
    const badges = new Set<string>();
    for (const g of shop.groups) {
      if (g.heroScope === 'excludeSelected')
        badges.add(encTerms.otherHeroesOnly);
      if (g.heroScope === 'neutral') badges.add(encTerms.neutralOnly);
      if (g.enchantmentEligible) badges.add(encTerms.enchantable);
      for (const t of g.tagsAny ?? [])
        badges.add(formatShopTag(t, tagLabels, locale));
      for (const t of g.hiddenTagsAny ?? [])
        badges.add(formatShopTag(t, tagLabels, locale));
      for (const t of g.tagsNone ?? []) {
        badges.add(
          fillTerm(encTerms.excludeTag, {
            tag: formatShopTag(t, tagLabels, locale)
          })
        );
      }
      for (const s of g.sizesAny ?? []) badges.add(terms.card.sizes[s] || s);
    }
    return [...badges];
  }, [shop, tagLabels, locale, terms.card.sizes, encTerms]);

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
      className={cx('bpp-encounter-detail', className)}
      data-kind={kind}
      data-preview={preview || undefined}
    >
      <header className="bpp-encounter-detail-head">
        <EncounterArt encounter={{ ...encounter, tier }} />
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
              {formatEncounterText(definition.description)}
            </p>
          )}
          {definition?.heroes &&
            definition.heroes.length > 0 &&
            !definition.heroes.some((h) => h.toLowerCase() === 'common') && (
              <ul className="bpp-detail-tags">
                {definition.heroes.map((h) => (
                  <li key={h}>{heroName(h, locale)}</li>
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
                  {shop.reroll.increase && shop.reroll.increase > 0
                    ? fillTerm(encTerms.rerollIncreasing, {
                        cost: shop.reroll.cost,
                        increase: shop.reroll.increase,
                        max: shop.reroll.max
                      })
                    : fillTerm(encTerms.reroll, {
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
                  const stepArt = catalog?.art(opt.id) ?? null;
                  const nextEnc = opt.nextEncounterId
                    ? allEncounters?.[opt.nextEncounterId.toLowerCase()]
                    : undefined;
                  return (
                    <li key={opt.id} className="bpp-encounter-option">
                      {stepArt && (
                        <EncounterArt
                          compact
                          className="bpp-encounter-option-art"
                          encounter={{
                            art: stepArt,
                            encounterKind: 'step',
                            tier: null
                          }}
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
                            {formatEncounterText(opt.description)}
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
                    {shop.reroll.increase && shop.reroll.increase > 0
                      ? fillTerm(encTerms.rerollIncreasing, {
                          cost: shop.reroll.cost,
                          increase: shop.reroll.increase,
                          max: shop.reroll.max
                        })
                      : fillTerm(encTerms.reroll, {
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

              {!isEncounterOnlyShop && (
                <>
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
                      <span className="bpp-shop-hero-filter-label">
                        {encTerms.heroFilterLabel}
                      </span>
                      <FilterPill
                        pressed={effectiveHero === null}
                        onClick={() => {
                          setSelectedHero(null);
                          setExpandedPool(false);
                        }}
                      >
                        {encTerms.allHeroes}
                      </FilterPill>
                      {availableHeroes.map((hero) => (
                        <FilterPill
                          key={hero}
                          pressed={effectiveHero === hero}
                          onClick={() => {
                            setSelectedHero(hero);
                            setExpandedPool(false);
                          }}
                        >
                          {heroName(hero, locale)}
                        </FilterPill>
                      ))}
                    </div>
                  )}

                  {pool.length === 0 ? (
                    <p className="bpp-detail-empty">
                      {encTerms.offerPoolEmpty}
                    </p>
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
                        return (
                          <SkillTile key={entry.id} card={card} showName />
                        );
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
                </>
              )}
            </section>
          )}
        </div>
      )}
    </article>
  );
}
