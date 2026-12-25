import { useDeferredValue, useEffect, useMemo, useRef, useState } from 'react';
import {
  Button,
  FilterPill,
  Input,
  SegmentedControl,
  StatusPanel
} from '@bazaarplusplus/ui';
import {
  CardCatalog,
  CardChip,
  CardTile,
  EncounterArt,
  SkillTile,
  cardStatsFromAttributes,
  cardTiers,
  fillTerm,
  formatEncounterText,
  heroName,
  useCardCatalog,
  useCardDefinitions,
  useEncounterCatalog,
  type CardSize
} from '@bazaarplusplus/ui/game';

import type { ResolvedSpaLocation } from '../../app/router';
import { getSiteCopy } from '../../content/site-copy';
import PageLayout, { PageHeading } from '../../shared/components/PageLayout';
import { siteCardSource } from '../../shared/lib/card-source';
import {
  CODEX_HEROES,
  CODEX_TABS,
  DEFAULT_CODEX_QUERY,
  buildCodexSearch,
  filterIndexedCards,
  filterIndexedEncounters,
  indexCodexCards,
  indexCodexEncounters,
  parseCodexQuery,
  type CodexEventSubKind,
  type CodexQuery,
  type CodexTab
} from './codex-model';

const PAGE_SIZE = 60;
export const CODEX_SEARCH_SYNC_MS = 180;

function shallowEqualRecord(
  a: Record<string, string>,
  b: Record<string, string>
): boolean {
  if (a === b) return true;
  const aKeys = Object.keys(a);
  if (aKeys.length !== Object.keys(b).length) return false;
  for (const key of aKeys) {
    if (a[key] !== b[key]) return false;
  }
  return true;
}

function useStableRecord(
  value: Record<string, string>
): Record<string, string> {
  const [stable, setStable] = useState(value);
  if (!shallowEqualRecord(stable, value)) {
    setStable(value);
    return value;
  }
  return stable;
}
const MONSTER_LEVELS = [
  '1',
  '2',
  '3',
  '4',
  '5',
  '6',
  '7',
  '8',
  '9',
  '10+'
] as const;
const SIZES = ['Small', 'Medium', 'Large'] as const;
const SIZE_TO_SLOTS: Record<string, CardSize> = {
  Small: 1,
  Medium: 2,
  Large: 3
};

export type CodexPageProps = {
  location: ResolvedSpaLocation;
  onReplaceSearch: (nextSearch: string) => void;
};

export default function CodexPage({
  location,
  onReplaceSearch
}: CodexPageProps) {
  return (
    <CardCatalog source={siteCardSource} locale={location.locale}>
      <CodexContent location={location} onReplaceSearch={onReplaceSearch} />
    </CardCatalog>
  );
}

function CodexContent({ location, onReplaceSearch }: CodexPageProps) {
  const { locale } = location;
  const copy = getSiteCopy(locale).codex;
  const { card, name, englishName, heroIcon, icon, terms } = useCardCatalog();
  const {
    cards,
    tagLabels: rawTagLabels,
    loading: cardsLoading,
    error: cardsError
  } = useCardDefinitions(true);
  // `useCardDefinitions` allocates a fresh `tagLabels` object per render; keep
  // a stable reference when entries are unchanged so search indexes build once.
  const tagLabels = useStableRecord(rawTagLabels);
  const query = useMemo(
    () => parseCodexQuery(location.search),
    [location.search]
  );
  const needsEncounters = query.tab !== 'items' && query.tab !== 'skills';
  const {
    encounters,
    available: encountersAvailable,
    loading: encountersLoading,
    error: encountersError
  } = useEncounterCatalog(needsEncounters);

  const [limit, setLimit] = useState(PAGE_SIZE);
  const [searchInput, setSearchInput] = useState(query.q);
  const deferredSearch = useDeferredValue(searchInput);
  const prevSearchRef = useRef(location.search);
  const lastWrittenSearchRef = useRef<string | null>(null);
  const externalResetRef = useRef(false);

  useEffect(() => {
    if (prevSearchRef.current === location.search) return;
    prevSearchRef.current = location.search;
    if (lastWrittenSearchRef.current === location.search) {
      lastWrittenSearchRef.current = null;
      return;
    }
    lastWrittenSearchRef.current = null;
    externalResetRef.current = true;
    setSearchInput(query.q);
    setLimit(PAGE_SIZE);
  }, [location.search, query.q]);

  useEffect(() => {
    if (externalResetRef.current) {
      externalResetRef.current = false;
      return;
    }
    const trimmed = searchInput.trim();
    if (trimmed === query.q) return;
    const nextSearch = buildCodexSearch(location.search, {
      ...query,
      q: trimmed
    });
    if (nextSearch === location.search) return;
    const timer = window.setTimeout(() => {
      lastWrittenSearchRef.current = nextSearch;
      onReplaceSearch(nextSearch);
    }, CODEX_SEARCH_SYNC_MS);
    return () => window.clearTimeout(timer);
  }, [searchInput, query, location.search, onReplaceSearch]);

  const handleSearchChange = (value: string) => {
    setSearchInput(value);
    setLimit(PAGE_SIZE);
  };

  const replaceSearch = (nextSearch: string) => {
    if (nextSearch === location.search) return;
    lastWrittenSearchRef.current = nextSearch;
    onReplaceSearch(nextSearch);
  };

  const updateQuery = (patch: Partial<CodexQuery>) => {
    const next: CodexQuery = {
      ...query,
      q: searchInput.trim(),
      ...patch
    };
    setLimit(PAGE_SIZE);
    replaceSearch(buildCodexSearch(location.search, next));
  };

  const resetFilters = () => {
    setSearchInput('');
    setLimit(PAGE_SIZE);
    replaceSearch(
      buildCodexSearch(location.search, {
        ...DEFAULT_CODEX_QUERY,
        tab: query.tab
      })
    );
  };

  const effectiveQuery = useMemo<CodexQuery>(
    () => ({ ...query, q: deferredSearch }),
    [query, deferredSearch]
  );

  const indexedItems = useMemo(
    () => indexCodexCards(cards, englishName, tagLabels, 'Item'),
    [cards, englishName, tagLabels]
  );

  const indexedSkills = useMemo(
    () => indexCodexCards(cards, englishName, tagLabels, 'Skill'),
    [cards, englishName, tagLabels]
  );

  const indexedEncounters = useMemo(
    () =>
      needsEncounters
        ? indexCodexEncounters(encounters, name, englishName)
        : [],
    [needsEncounters, encounters, name, englishName]
  );

  const cardRows = useMemo(() => {
    if (effectiveQuery.tab === 'items')
      return filterIndexedCards(indexedItems, effectiveQuery);
    if (effectiveQuery.tab === 'skills')
      return filterIndexedCards(indexedSkills, effectiveQuery);
    return [];
  }, [indexedItems, indexedSkills, effectiveQuery]);

  const encounterRows = useMemo(() => {
    if (!needsEncounters) return [];
    return filterIndexedEncounters(indexedEncounters, effectiveQuery);
  }, [needsEncounters, indexedEncounters, effectiveQuery]);

  const totalMatches = needsEncounters ? encounterRows.length : cardRows.length;
  const hasActiveFilter =
    searchInput.trim() !== '' ||
    query.hero !== 'all' ||
    query.tier !== 'all' ||
    query.size !== 'all' ||
    query.level !== 'all' ||
    query.subKind !== 'all' ||
    query.showAll;

  const isLoading = needsEncounters
    ? encountersLoading || cardsLoading
    : cardsLoading;
  const hasError = needsEncounters
    ? Boolean(encountersError)
    : Boolean(cardsError);
  const encountersMissing =
    needsEncounters && !encountersLoading && !encountersAvailable;

  const healthIcon = icon('stat-health') ?? icon('health');
  const goldIcon = icon('stat-coins') ?? icon('coins');
  const xpIcon = icon('xp');

  return (
    <PageLayout location={location} width="wide">
      <div className="grid min-w-0 grid-cols-1 gap-6">
        <PageHeading title={copy.title} intro={copy.subtitle} compact />

        <section
          aria-label={copy.filtersLabel}
          className="bpp-panel grid min-w-0 grid-cols-1 gap-4 p-4"
        >
          <div className="flex min-w-0 flex-wrap items-center justify-between gap-3">
            <div className="min-w-0 max-w-full overflow-x-auto">
              <SegmentedControl<CodexTab>
                name="codex-tab"
                label={copy.tabLabel}
                value={query.tab}
                onChange={(tab) =>
                  updateQuery({
                    tab,
                    size: 'all',
                    level: 'all',
                    subKind: 'all'
                  })
                }
                options={CODEX_TABS.map((tab) => ({
                  value: tab,
                  label: copy.tabs[tab]
                }))}
              />
            </div>

            <div className="flex min-w-0 flex-1 items-center gap-2 sm:max-w-xs">
              <Input
                type="search"
                value={searchInput}
                onChange={(event) => handleSearchChange(event.target.value)}
                placeholder={
                  query.tab === 'monsters'
                    ? copy.monsterSearchPlaceholder
                    : copy.searchPlaceholder
                }
                aria-label={copy.searchLabel}
                className="w-full"
              />
              {hasActiveFilter && (
                <Button variant="ghost" size="sm" onClick={resetFilters}>
                  {copy.resetFilters}
                </Button>
              )}
            </div>
          </div>

          <div className="grid gap-2.5 border-t border-bpp-line pt-3">
            {query.tab !== 'monsters' && (
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="mr-1 text-bpp-micro font-semibold text-bpp-text-2">
                  {copy.heroFilter}
                </span>
                <FilterPill
                  pressed={query.hero === 'all'}
                  onClick={() => updateQuery({ hero: 'all' })}
                >
                  {copy.allOption}
                </FilterPill>
                {CODEX_HEROES.map((hero) => {
                  const portrait =
                    hero === 'Common' ? null : heroIcon(hero, 'portrait');
                  return (
                    <FilterPill
                      key={hero}
                      pressed={query.hero === hero}
                      onClick={() => updateQuery({ hero })}
                    >
                      {portrait && (
                        <img
                          src={portrait}
                          alt=""
                          width={16}
                          height={16}
                          className="size-4 rounded-bpp-pill object-cover"
                        />
                      )}
                      <span>{heroName(hero, locale)}</span>
                    </FilterPill>
                  );
                })}
              </div>
            )}

            <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="mr-1 text-bpp-micro font-semibold text-bpp-text-2">
                  {copy.tierFilter}
                </span>
                <FilterPill
                  pressed={query.tier === 'all'}
                  onClick={() => updateQuery({ tier: 'all' })}
                >
                  {copy.allOption}
                </FilterPill>
                {cardTiers.map((tier) => (
                  <FilterPill
                    key={tier}
                    pressed={query.tier === tier}
                    onClick={() => updateQuery({ tier })}
                  >
                    {terms.tiers[tier]}
                  </FilterPill>
                ))}
              </div>

              {query.tab === 'items' && (
                <div className="flex flex-wrap items-center gap-1.5">
                  <span className="mr-1 text-bpp-micro font-semibold text-bpp-text-2">
                    {copy.sizeFilter}
                  </span>
                  <FilterPill
                    pressed={query.size === 'all'}
                    onClick={() => updateQuery({ size: 'all' })}
                  >
                    {copy.allOption}
                  </FilterPill>
                  {SIZES.map((sz) => (
                    <FilterPill
                      key={sz}
                      pressed={query.size === sz}
                      onClick={() => updateQuery({ size: sz })}
                    >
                      {terms.card.sizes[sz] ?? sz}
                    </FilterPill>
                  ))}
                </div>
              )}

              {query.tab === 'monsters' && (
                <div className="flex flex-wrap items-center gap-1.5">
                  <span className="mr-1 text-bpp-micro font-semibold text-bpp-text-2">
                    {copy.levelFilter}
                  </span>
                  <FilterPill
                    pressed={query.level === 'all'}
                    onClick={() => updateQuery({ level: 'all' })}
                  >
                    {copy.allOption}
                  </FilterPill>
                  {MONSTER_LEVELS.map((lvl) => (
                    <FilterPill
                      key={lvl}
                      pressed={query.level === lvl}
                      onClick={() => updateQuery({ level: lvl })}
                      className="tabular-nums"
                    >
                      {lvl}
                    </FilterPill>
                  ))}
                </div>
              )}

              {query.tab === 'events' && (
                <div className="flex flex-wrap items-center gap-1.5">
                  <span className="mr-1 text-bpp-micro font-semibold text-bpp-text-2">
                    {copy.subKindFilter}
                  </span>
                  {(['all', 'event', 'pedestal'] as CodexEventSubKind[]).map(
                    (sub) => (
                      <FilterPill
                        key={sub}
                        pressed={query.subKind === sub}
                        onClick={() => updateQuery({ subKind: sub })}
                      >
                        {sub === 'all'
                          ? copy.allOption
                          : terms.encounter.kinds[sub]}
                      </FilterPill>
                    )
                  )}
                </div>
              )}

              <label className="ml-auto inline-flex cursor-pointer items-center gap-1.5 text-bpp-micro text-bpp-text-2">
                <input
                  type="checkbox"
                  checked={query.showAll}
                  onChange={(event) =>
                    updateQuery({ showAll: event.target.checked })
                  }
                  className="accent-bpp-accent"
                />
                <span>{copy.showAllVariants}</span>
              </label>
            </div>
          </div>

          <div className="flex items-center justify-between text-bpp-small text-bpp-text-2">
            <span>{fillTerm(copy.resultCount, { n: totalMatches })}</span>
          </div>
        </section>

        {isLoading ? (
          <StatusPanel
            kind="loading"
            title={copy.loadingTitle}
            body={copy.loadingBody}
          />
        ) : encountersMissing ? (
          <StatusPanel
            kind="empty"
            title={copy.encountersPendingTitle}
            body={copy.encountersPendingBody}
          />
        ) : hasError ? (
          <StatusPanel
            kind="error"
            title={copy.errorTitle}
            body={copy.errorBody}
          />
        ) : totalMatches === 0 ? (
          <StatusPanel
            kind="empty"
            title={copy.emptyTitle}
            body={copy.emptyBody}
            actions={
              hasActiveFilter ? (
                <Button variant="secondary" size="sm" onClick={resetFilters}>
                  {copy.resetFilters}
                </Button>
              ) : undefined
            }
          />
        ) : query.tab === 'items' ? (
          <section className="grid gap-4">
            <div className="bpp-shop-item-grid">
              {cardRows.slice(0, limit).map(({ id, definition }) => {
                const size = SIZE_TO_SLOTS[definition.size] ?? 2;
                const base = card({
                  templateId: id,
                  type: 'Item',
                  tier: definition.startingTier,
                  enchant: null,
                  size,
                  name: definition.title
                });
                const stats = cardStatsFromAttributes(
                  definition.attributes[definition.startingTier]
                );
                return (
                  <CardTile
                    key={id}
                    card={stats ? { ...base, stats } : base}
                    nameLayout="below"
                  />
                );
              })}
            </div>
            {cardRows.length > limit && (
              <div className="flex justify-center pt-2">
                <Button
                  variant="secondary"
                  onClick={() => setLimit((prev) => prev + PAGE_SIZE)}
                >
                  {fillTerm(copy.showMore, {
                    remaining: cardRows.length - limit
                  })}
                </Button>
              </div>
            )}
          </section>
        ) : query.tab === 'skills' ? (
          <section className="grid gap-4">
            <div className="bpp-shop-skill-grid">
              {cardRows.slice(0, limit).map(({ id, definition }) => {
                const skillCard = card({
                  templateId: id,
                  type: 'Skill',
                  tier: definition.startingTier,
                  enchant: null,
                  name: definition.title
                });
                return <SkillTile key={id} card={skillCard} showName />;
              })}
            </div>
            {cardRows.length > limit && (
              <div className="flex justify-center pt-2">
                <Button
                  variant="secondary"
                  onClick={() => setLimit((prev) => prev + PAGE_SIZE)}
                >
                  {fillTerm(copy.showMore, {
                    remaining: cardRows.length - limit
                  })}
                </Button>
              </div>
            )}
          </section>
        ) : (
          <section className="grid gap-4">
            <div className="grid gap-3 md:grid-cols-2">
              {encounterRows.slice(0, limit).map(({ id, definition }) => {
                const encCard = card({
                  templateId: id,
                  type:
                    definition.kind === 'monster'
                      ? 'CombatEncounter'
                      : definition.kind === 'pedestal'
                        ? 'PedestalEncounter'
                        : 'EventEncounter',
                  tier: definition.tier ?? null,
                  enchant: null,
                  name: definition.title
                });
                const monster = definition.monster;
                const shop = definition.shop;
                return (
                  <div
                    key={id}
                    className="bpp-panel grid min-w-0 content-start gap-3 p-4 transition-colors duration-(--bpp-t-fast) hover:border-bpp-accent"
                  >
                    <div className="flex items-start gap-3">
                      <button
                        type="button"
                        onClick={encCard.onOpen}
                        className="flex min-w-0 flex-1 items-start gap-3 text-left"
                      >
                        <EncounterArt encounter={encCard} compact />
                        <div className="grid min-w-0 flex-1 gap-1">
                          <div className="flex flex-wrap items-center gap-1.5">
                            <span
                              className="bpp-encounter-kind-pill"
                              data-kind={definition.kind}
                            >
                              {terms.encounter.kinds[definition.kind]}
                            </span>
                            {monster && monster.level > 0 && (
                              <span className="bpp-encounter-meta-pill">
                                {fillTerm(terms.encounter.level, {
                                  n: monster.level
                                })}
                              </span>
                            )}
                            {definition.tier && (
                              <span className="bpp-encounter-meta-pill">
                                {terms.tiers[definition.tier]}
                              </span>
                            )}
                          </div>
                          <strong className="truncate text-bpp-body font-semibold text-bpp-text-1">
                            {definition.title}
                          </strong>
                          {definition.description && (
                            <p className="line-clamp-2 whitespace-pre-line text-bpp-small text-bpp-text-2">
                              {formatEncounterText(definition.description)}
                            </p>
                          )}
                        </div>
                      </button>
                      <Button
                        variant="ghost"
                        size="sm"
                        onClick={encCard.onOpen}
                      >
                        {copy.inspect}
                      </Button>
                    </div>

                    {monster && (
                      <div className="grid gap-2 border-t border-bpp-line pt-2.5">
                        <ul className="bpp-monster-stats">
                          {monster.health > 0 && (
                            <li className="bpp-monster-stat">
                              {healthIcon && (
                                <img
                                  className="bpp-monster-stat-icon"
                                  src={healthIcon}
                                  alt=""
                                  width={16}
                                  height={16}
                                />
                              )}
                              <span>
                                {fillTerm(terms.encounter.health, {
                                  n: monster.health
                                })}
                              </span>
                            </li>
                          )}
                          {monster.gold > 0 && (
                            <li className="bpp-monster-stat">
                              {goldIcon && (
                                <img
                                  className="bpp-monster-stat-icon"
                                  src={goldIcon}
                                  alt=""
                                  width={16}
                                  height={16}
                                />
                              )}
                              <span>
                                {fillTerm(terms.encounter.goldReward, {
                                  n: monster.gold
                                })}
                              </span>
                            </li>
                          )}
                          {monster.xp > 0 && (
                            <li className="bpp-monster-stat">
                              {xpIcon && (
                                <img
                                  className="bpp-monster-stat-icon"
                                  src={xpIcon}
                                  alt=""
                                  width={16}
                                  height={16}
                                />
                              )}
                              <span>
                                {fillTerm(terms.encounter.xpReward, {
                                  n: monster.xp
                                })}
                              </span>
                            </li>
                          )}
                        </ul>
                        {(monster.board.length > 0 ||
                          (monster.skills?.length ?? 0) > 0) && (
                          <div className="bpp-monster-drops">
                            {monster.board.slice(0, 6).map((item, idx) => {
                              const chip = card({
                                templateId: item.templateId,
                                type: 'Item',
                                tier: item.tier,
                                enchant: item.enchant ?? null,
                                size: item.size ?? null
                              });
                              return (
                                <CardChip
                                  key={`${item.templateId}-${item.socket ?? idx}`}
                                  card={chip}
                                  title={chip.name}
                                />
                              );
                            })}
                            {monster.board.length > 6 && (
                              <span className="bpp-encounter-meta-pill">
                                +{monster.board.length - 6}
                              </span>
                            )}
                            {(monster.skills?.length ?? 0) > 0 && (
                              <span className="bpp-encounter-meta-pill">
                                {fillTerm(terms.encounter.skillsCount, {
                                  n: monster.skills?.length ?? 0
                                })}
                              </span>
                            )}
                          </div>
                        )}
                      </div>
                    )}

                    {shop && (
                      <div className="bpp-shop-rules border-t border-bpp-line pt-2.5">
                        {shop.slots && (
                          <span className="bpp-encounter-meta-pill">
                            {fillTerm(terms.encounter.slots, { n: shop.slots })}
                          </span>
                        )}
                        {shop.reroll && (
                          <span className="bpp-encounter-meta-pill">
                            {shop.reroll.increase && shop.reroll.increase > 0
                              ? fillTerm(terms.encounter.rerollIncreasing, {
                                  cost: shop.reroll.cost,
                                  increase: shop.reroll.increase,
                                  max: shop.reroll.max
                                })
                              : fillTerm(terms.encounter.reroll, {
                                  cost: shop.reroll.cost,
                                  max: shop.reroll.max
                                })}
                          </span>
                        )}
                        {shop.isFree && (
                          <span className="bpp-encounter-meta-pill">
                            {terms.encounter.free}
                          </span>
                        )}
                        {shop.forcedTiers && shop.forcedTiers.length > 0 && (
                          <span className="bpp-encounter-meta-pill">
                            {terms.encounter.forcedTiers}:{' '}
                            {shop.forcedTiers
                              .map((t) => terms.tiers[t] ?? t)
                              .join(' / ')}
                          </span>
                        )}
                      </div>
                    )}

                    {definition.options && definition.options.length > 0 && (
                      <div className="flex flex-wrap gap-1.5 border-t border-bpp-line pt-2.5">
                        {definition.options.slice(0, 4).map((opt) => (
                          <span
                            key={opt.id}
                            className="bpp-encounter-meta-pill"
                          >
                            {opt.title}
                          </span>
                        ))}
                        {definition.options.length > 4 && (
                          <span className="bpp-encounter-meta-pill">
                            +{definition.options.length - 4}
                          </span>
                        )}
                      </div>
                    )}
                  </div>
                );
              })}
            </div>

            {encounterRows.length > limit && (
              <div className="flex justify-center pt-2">
                <Button
                  variant="secondary"
                  onClick={() => setLimit((prev) => prev + PAGE_SIZE)}
                >
                  {fillTerm(copy.showMore, {
                    remaining: encounterRows.length - limit
                  })}
                </Button>
              </div>
            )}
          </section>
        )}
      </div>
    </PageLayout>
  );
}
