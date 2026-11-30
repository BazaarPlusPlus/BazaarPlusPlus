import { useMemo, useState } from 'react';
import { Button, SegmentedControl, StatusPanel } from '@bazaarplusplus/ui';
import {
  CardCatalog,
  CardChip,
  CardTile,
  EncounterArt,
  SkillTile,
  cardStatsFromAttributes,
  cardTiers,
  fillTerm,
  publishedCardSource,
  useCardCatalog,
  useCardDefinitions,
  useEncounterCatalog,
  type CardSize,
  type CardSource
} from '@bazaarplusplus/ui/game';

import type { ResolvedSpaLocation } from '../../app/router';
import { getSiteCopy } from '../../content/site-copy';
import PageLayout, { PageHeading } from '../../shared/components/PageLayout';
import {
  CODEX_HEROES,
  CODEX_TABS,
  DEFAULT_CODEX_QUERY,
  buildCodexSearch,
  filterCards,
  filterEncounters,
  parseCodexQuery,
  type CodexEventSubKind,
  type CodexQuery,
  type CodexTab
} from './codex-model';

const PAGE_SIZE = 60;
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

function resolveCodexSource(): CardSource {
  const customBase = (import.meta.env as Record<string, string | undefined>)
    .VITE_CARD_CATALOG_BASE;
  if (customBase) return { base: customBase };
  return publishedCardSource;
}

const codexSource = resolveCodexSource();

export type CodexPageProps = {
  location: ResolvedSpaLocation;
  onReplaceSearch: (nextSearch: string) => void;
};

export default function CodexPage({
  location,
  onReplaceSearch
}: CodexPageProps) {
  return (
    <CardCatalog source={codexSource} locale={location.locale}>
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
    tagLabels,
    loading: cardsLoading,
    error: cardsError
  } = useCardDefinitions(true);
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

  const updateQuery = (patch: Partial<CodexQuery>) => {
    const next: CodexQuery = { ...query, ...patch };
    setLimit(PAGE_SIZE);
    onReplaceSearch(buildCodexSearch(location.search, next));
  };

  const resetFilters = () => {
    setLimit(PAGE_SIZE);
    onReplaceSearch(
      buildCodexSearch(location.search, {
        ...DEFAULT_CODEX_QUERY,
        tab: query.tab
      })
    );
  };

  const cardRows = useMemo(() => {
    if (query.tab === 'items')
      return filterCards(cards, englishName, tagLabels, 'Item', query);
    if (query.tab === 'skills')
      return filterCards(cards, englishName, tagLabels, 'Skill', query);
    return [];
  }, [cards, englishName, tagLabels, query]);

  const encounterRows = useMemo(() => {
    if (!needsEncounters) return [];
    return filterEncounters(encounters, name, englishName, query);
  }, [needsEncounters, encounters, name, englishName, query]);

  const totalMatches = needsEncounters ? encounterRows.length : cardRows.length;
  const hasActiveFilter =
    query.q.trim() !== '' ||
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

  const healthIcon = icon('health') ?? icon('heart');
  const goldIcon = icon('gold');
  const xpIcon = icon('xp');

  return (
    <PageLayout location={location} width="wide">
      <div className="grid gap-6">
        <div className="grid gap-1">
          <PageHeading title={copy.title} />
          <p className="text-body text-text-2">{copy.subtitle}</p>
        </div>

        <section
          aria-label={copy.filtersLabel}
          className="grid gap-4 rounded-panel border border-line bg-panel p-4"
        >
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="max-w-full overflow-x-auto">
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
              <input
                type="search"
                value={query.q}
                onChange={(event) => updateQuery({ q: event.target.value })}
                placeholder={
                  query.tab === 'monsters'
                    ? copy.monsterSearchPlaceholder
                    : copy.searchPlaceholder
                }
                aria-label={copy.searchLabel}
                className="h-9 w-full min-w-0 rounded-control border border-line bg-canvas px-3 text-body text-text-1 placeholder:text-text-2 focus:border-accent focus:outline-none"
              />
              {hasActiveFilter && (
                <Button variant="ghost" size="sm" onClick={resetFilters}>
                  {copy.resetFilters}
                </Button>
              )}
            </div>
          </div>

          <div className="grid gap-2.5 border-t border-line pt-3">
            {query.tab !== 'monsters' && (
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="mr-1 text-micro font-semibold text-text-2">
                  {copy.heroFilter}
                </span>
                <button
                  type="button"
                  onClick={() => updateQuery({ hero: 'all' })}
                  aria-pressed={query.hero === 'all'}
                  className={`inline-flex h-7 items-center gap-1 rounded-pill border px-2.5 text-micro font-medium transition-colors duration-(--t-fast) ${
                    query.hero === 'all'
                      ? 'border-accent bg-selected font-semibold text-text-1'
                      : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                  }`}
                >
                  {copy.allOption}
                </button>
                {CODEX_HEROES.map((hero) => {
                  const portrait =
                    hero === 'Common' ? null : heroIcon(hero, 'portrait');
                  const active = query.hero === hero;
                  return (
                    <button
                      key={hero}
                      type="button"
                      onClick={() => updateQuery({ hero })}
                      aria-pressed={active}
                      className={`inline-flex h-7 items-center gap-1.5 rounded-pill border px-2.5 text-micro font-medium transition-colors duration-(--t-fast) ${
                        active
                          ? 'border-accent bg-selected font-semibold text-text-1'
                          : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                      }`}
                    >
                      {portrait && (
                        <img
                          src={portrait}
                          alt=""
                          width={16}
                          height={16}
                          className="size-4 rounded-pill object-cover"
                        />
                      )}
                      <span>{copy.heroes[hero]}</span>
                    </button>
                  );
                })}
              </div>
            )}

            <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="mr-1 text-micro font-semibold text-text-2">
                  {copy.tierFilter}
                </span>
                <button
                  type="button"
                  onClick={() => updateQuery({ tier: 'all' })}
                  aria-pressed={query.tier === 'all'}
                  className={`inline-flex h-7 items-center rounded-pill border px-2.5 text-micro font-medium transition-colors duration-(--t-fast) ${
                    query.tier === 'all'
                      ? 'border-accent bg-selected font-semibold text-text-1'
                      : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                  }`}
                >
                  {copy.allOption}
                </button>
                {cardTiers.map((tier) => {
                  const active = query.tier === tier;
                  return (
                    <button
                      key={tier}
                      type="button"
                      onClick={() => updateQuery({ tier })}
                      aria-pressed={active}
                      className={`inline-flex h-7 items-center rounded-pill border px-2.5 text-micro font-medium transition-colors duration-(--t-fast) ${
                        active
                          ? 'border-accent bg-selected font-semibold text-text-1'
                          : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                      }`}
                    >
                      {terms.tiers[tier]}
                    </button>
                  );
                })}
              </div>

              {query.tab === 'items' && (
                <div className="flex flex-wrap items-center gap-1.5">
                  <span className="mr-1 text-micro font-semibold text-text-2">
                    {copy.sizeFilter}
                  </span>
                  <button
                    type="button"
                    onClick={() => updateQuery({ size: 'all' })}
                    aria-pressed={query.size === 'all'}
                    className={`inline-flex h-7 items-center rounded-pill border px-2.5 text-micro font-medium transition-colors duration-(--t-fast) ${
                      query.size === 'all'
                        ? 'border-accent bg-selected font-semibold text-text-1'
                        : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                    }`}
                  >
                    {copy.allOption}
                  </button>
                  {SIZES.map((sz) => {
                    const active = query.size === sz;
                    return (
                      <button
                        key={sz}
                        type="button"
                        onClick={() => updateQuery({ size: sz })}
                        aria-pressed={active}
                        className={`inline-flex h-7 items-center rounded-pill border px-2.5 text-micro font-medium transition-colors duration-(--t-fast) ${
                          active
                            ? 'border-accent bg-selected font-semibold text-text-1'
                            : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                        }`}
                      >
                        {terms.card.sizes[sz] ?? sz}
                      </button>
                    );
                  })}
                </div>
              )}

              {query.tab === 'monsters' && (
                <div className="flex flex-wrap items-center gap-1.5">
                  <span className="mr-1 text-micro font-semibold text-text-2">
                    {copy.levelFilter}
                  </span>
                  <button
                    type="button"
                    onClick={() => updateQuery({ level: 'all' })}
                    aria-pressed={query.level === 'all'}
                    className={`inline-flex h-7 items-center rounded-pill border px-2.5 text-micro font-medium transition-colors duration-(--t-fast) ${
                      query.level === 'all'
                        ? 'border-accent bg-selected font-semibold text-text-1'
                        : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                    }`}
                  >
                    {copy.allOption}
                  </button>
                  {MONSTER_LEVELS.map((lvl) => {
                    const active = query.level === lvl;
                    return (
                      <button
                        key={lvl}
                        type="button"
                        onClick={() => updateQuery({ level: lvl })}
                        aria-pressed={active}
                        className={`inline-flex h-7 items-center rounded-pill border px-2 text-micro font-medium tabular-nums transition-colors duration-(--t-fast) ${
                          active
                            ? 'border-accent bg-selected font-semibold text-text-1'
                            : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                        }`}
                      >
                        {lvl}
                      </button>
                    );
                  })}
                </div>
              )}

              {query.tab === 'events' && (
                <div className="flex flex-wrap items-center gap-1.5">
                  <span className="mr-1 text-micro font-semibold text-text-2">
                    {copy.subKindFilter}
                  </span>
                  {(['all', 'event', 'pedestal'] as CodexEventSubKind[]).map(
                    (sub) => {
                      const active = query.subKind === sub;
                      return (
                        <button
                          key={sub}
                          type="button"
                          onClick={() => updateQuery({ subKind: sub })}
                          aria-pressed={active}
                          className={`inline-flex h-7 items-center rounded-pill border px-2.5 text-micro font-medium transition-colors duration-(--t-fast) ${
                            active
                              ? 'border-accent bg-selected font-semibold text-text-1'
                              : 'border-line bg-canvas text-text-2 hover:bg-hover hover:text-text-1'
                          }`}
                        >
                          {sub === 'all'
                            ? copy.allOption
                            : terms.encounter.kinds[sub]}
                        </button>
                      );
                    }
                  )}
                </div>
              )}

              <label className="ml-auto inline-flex cursor-pointer items-center gap-1.5 text-micro text-text-2">
                <input
                  type="checkbox"
                  checked={query.showAll}
                  onChange={(event) =>
                    updateQuery({ showAll: event.target.checked })
                  }
                  className="accent-accent"
                />
                <span>{copy.showAllVariants}</span>
              </label>
            </div>
          </div>

          <div className="flex items-center justify-between text-small text-text-2">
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
                    className="grid content-start gap-3 rounded-panel border border-line bg-panel p-4 transition-colors duration-(--t-fast) hover:border-accent"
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
                          <strong className="truncate text-body font-semibold text-text-1">
                            {definition.title}
                          </strong>
                          {definition.description && (
                            <p className="line-clamp-2 text-small text-text-2">
                              {definition.description}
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
                      <div className="grid gap-2 border-t border-line pt-2.5">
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
                        {monster.board.length > 0 && (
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
                          </div>
                        )}
                      </div>
                    )}

                    {shop && (
                      <div className="bpp-shop-rules border-t border-line pt-2.5">
                        {shop.slots && (
                          <span className="bpp-encounter-meta-pill">
                            {fillTerm(terms.encounter.slots, { n: shop.slots })}
                          </span>
                        )}
                        {shop.reroll && (
                          <span className="bpp-encounter-meta-pill">
                            {fillTerm(terms.encounter.reroll, {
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
                      <div className="flex flex-wrap gap-1.5 border-t border-line pt-2.5">
                        {definition.options.slice(0, 4).map((opt) => (
                          <span
                            key={opt.id}
                            className="bpp-encounter-meta-pill"
                          >
                            {opt.title}
                          </span>
                        ))}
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
