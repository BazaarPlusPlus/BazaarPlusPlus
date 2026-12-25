import {
  HEROES,
  heroDisplayKey,
  cardTiers,
  type CardDefinition,
  type EncounterDefinition
} from '@bazaarplusplus/ui/game';

export const CODEX_TABS = [
  'items',
  'skills',
  'monsters',
  'trainers',
  'merchants',
  'events'
] as const;

export type CodexTab = (typeof CODEX_TABS)[number];

export const CODEX_HEROES = [...HEROES, 'Common'] as const;

function normalizedHeroes(rawHeroes: readonly string[] | undefined): string[] {
  if (!rawHeroes?.length) return ['Common'];
  return rawHeroes.map((hero) => heroDisplayKey(hero) ?? hero);
}

export type CodexEventSubKind = 'all' | 'event' | 'pedestal';

export type CodexQuery = {
  tab: CodexTab;
  q: string;
  hero: string;
  tier: string;
  size: string;
  level: string;
  subKind: CodexEventSubKind;
  showAll: boolean;
};

export const DEFAULT_CODEX_QUERY: CodexQuery = {
  tab: 'items',
  q: '',
  hero: 'all',
  tier: 'all',
  size: 'all',
  level: 'all',
  subKind: 'all',
  showAll: false
};

const TIER_RANK: Record<string, number> = Object.fromEntries(
  cardTiers.map((tier, index) => [tier, index])
);

const titleCollator = new Intl.Collator();

export function parseCodexQuery(search: string): CodexQuery {
  const params = new URLSearchParams(search);
  const rawTab = params.get('tab');
  const tab: CodexTab = CODEX_TABS.includes(rawTab as CodexTab)
    ? (rawTab as CodexTab)
    : 'items';
  const rawHero = params.get('hero');
  const hero = heroDisplayKey(rawHero) ?? 'all';
  const rawTier = params.get('tier') ?? 'all';
  const tier = (cardTiers as readonly string[]).includes(rawTier)
    ? rawTier
    : 'all';
  const rawSize = params.get('size') ?? 'all';
  const size =
    rawSize === 'Small' || rawSize === 'Medium' || rawSize === 'Large'
      ? rawSize
      : 'all';
  const rawLevel = params.get('level') ?? 'all';
  const level =
    rawLevel === '10+' || (/^\d+$/.test(rawLevel) && Number(rawLevel) >= 1)
      ? rawLevel
      : 'all';
  const rawSub = params.get('sub');
  const subKind: CodexEventSubKind =
    rawSub === 'event' || rawSub === 'pedestal' ? rawSub : 'all';
  return {
    tab,
    q: params.get('q') ?? '',
    hero,
    tier,
    size,
    level,
    subKind,
    showAll: params.get('all') === '1'
  };
}

export function buildCodexSearch(
  currentSearch: string,
  query: CodexQuery
): string {
  const params = new URLSearchParams(currentSearch);
  for (const key of ['tab', 'q', 'hero', 'tier', 'size', 'level', 'sub', 'all'])
    params.delete(key);
  if (query.tab !== 'items') params.set('tab', query.tab);
  const trimmed = query.q.trim();
  if (trimmed) params.set('q', trimmed);
  if (query.hero !== 'all') params.set('hero', query.hero);
  if (query.tier !== 'all') params.set('tier', query.tier);
  if (query.size !== 'all') params.set('size', query.size);
  if (query.level !== 'all') params.set('level', query.level);
  if (query.subKind !== 'all') params.set('sub', query.subKind);
  if (query.showAll) params.set('all', '1');
  const qs = params.toString();
  return qs ? `?${qs}` : '';
}

export type CodexCardRow = {
  id: string;
  definition: CardDefinition;
  englishTitle: string;
};

export type IndexedCodexCard = CodexCardRow & {
  readonly heroes: readonly string[];
  readonly hiddenByDefault: boolean;
  readonly searchText: string;
};

export type CodexEncounterRow = {
  id: string;
  definition: EncounterDefinition;
  englishTitle: string;
};

export type IndexedCodexEncounter = CodexEncounterRow & {
  readonly heroes: readonly string[];
  readonly searchText: string;
};

function buildSearchText(parts: readonly string[]): string {
  return parts
    .filter((part) => part.length > 0)
    .join('\0')
    .toLowerCase();
}

function isInternalCard(title: string | null | undefined, en: string): boolean {
  const combined = `${title ?? ''} ${en}`.toLowerCase();
  return (
    !combined.trim() ||
    combined.includes('unused card') ||
    combined.includes('[debug]') ||
    combined.includes('[disabled]') ||
    combined.includes('item template') ||
    combined.includes('skill template') ||
    combined.includes('qa test') ||
    combined.includes('test card')
  );
}

export function indexCodexCards(
  cards: Record<string, CardDefinition> | undefined,
  englishName: (id: string) => string | null,
  tagLabels: Record<string, string>,
  type: 'Item' | 'Skill'
): IndexedCodexCard[] {
  if (!cards) return [];
  const indexed: IndexedCodexCard[] = [];
  for (const [id, def] of Object.entries(cards)) {
    if (def.type !== type) continue;
    const en = englishName(id) ?? '';
    const lineText = def.lines.flatMap((line) =>
      line.segments.map((seg) =>
        'text' in seg ? seg.text : 'label' in seg ? seg.label : ''
      )
    );
    const searchText = buildSearchText([
      def.title ?? '',
      en,
      ...def.tags,
      ...def.tags.map((t) => tagLabels[t] ?? ''),
      ...lineText
    ]);
    indexed.push({
      id,
      definition: def,
      englishTitle: en,
      heroes: normalizedHeroes(def.heroes),
      hiddenByDefault:
        def.codexVisible === false || isInternalCard(def.title, en),
      searchText
    });
  }
  indexed.sort((a, b) => {
    const tierDiff =
      (TIER_RANK[a.definition.startingTier] ?? 0) -
      (TIER_RANK[b.definition.startingTier] ?? 0);
    if (tierDiff !== 0) return tierDiff;
    return titleCollator.compare(
      a.definition.title ?? a.id,
      b.definition.title ?? b.id
    );
  });
  return indexed;
}

export function filterIndexedCards(
  indexed: readonly IndexedCodexCard[],
  query: CodexQuery
): CodexCardRow[] {
  if (indexed.length === 0) return [];
  const needle = query.q.trim().toLowerCase();
  const queryHero = heroDisplayKey(query.hero) ?? query.hero;
  const out: CodexCardRow[] = [];
  for (const row of indexed) {
    if (!query.showAll && row.hiddenByDefault) continue;
    if (queryHero !== 'all' && !row.heroes.includes(queryHero)) continue;
    if (query.tier !== 'all' && row.definition.startingTier !== query.tier)
      continue;
    if (
      row.definition.type === 'Item' &&
      query.size !== 'all' &&
      row.definition.size !== query.size
    )
      continue;
    if (needle && !row.searchText.includes(needle)) continue;
    out.push(row);
  }
  return out;
}

export function filterCards(
  cards: Record<string, CardDefinition> | undefined,
  englishName: (id: string) => string | null,
  tagLabels: Record<string, string>,
  type: 'Item' | 'Skill',
  query: CodexQuery
): CodexCardRow[] {
  return filterIndexedCards(
    indexCodexCards(cards, englishName, tagLabels, type),
    query
  );
}

export function indexCodexEncounters(
  encounters: Record<string, EncounterDefinition> | undefined,
  nameOf: (id: string) => string | null,
  englishName: (id: string) => string | null
): IndexedCodexEncounter[] {
  if (!encounters) return [];
  const indexed: IndexedCodexEncounter[] = [];
  for (const [id, def] of Object.entries(encounters)) {
    const en = englishName(id) ?? def.internalName ?? '';
    const parts = [
      def.title,
      def.internalName ?? '',
      en,
      def.description ?? ''
    ];
    if (def.monster) {
      for (const item of def.monster.board) {
        parts.push(
          nameOf(item.templateId) ?? '',
          englishName(item.templateId) ?? ''
        );
      }
      for (const skill of def.monster.skills ?? []) {
        parts.push(
          nameOf(skill.templateId) ?? '',
          englishName(skill.templateId) ?? ''
        );
      }
    }
    for (const opt of def.options ?? []) {
      parts.push(opt.title, opt.description ?? '');
    }
    indexed.push({
      id,
      definition: def,
      englishTitle: en,
      heroes: normalizedHeroes(def.heroes),
      searchText: buildSearchText(parts)
    });
  }
  indexed.sort((a, b) => {
    const aMonster = a.definition.kind === 'monster';
    const bMonster = b.definition.kind === 'monster';
    if (aMonster !== bMonster) return aMonster ? -1 : 1;
    if (aMonster && bMonster) {
      const lvlDiff =
        (a.definition.monster?.level ?? 99) -
        (b.definition.monster?.level ?? 99);
      if (lvlDiff !== 0) return lvlDiff;
      const hpDiff =
        (a.definition.monster?.health ?? 0) -
        (b.definition.monster?.health ?? 0);
      if (hpDiff !== 0) return hpDiff;
    }
    const tierDiff =
      (TIER_RANK[a.definition.tier ?? 'Bronze'] ?? 0) -
      (TIER_RANK[b.definition.tier ?? 'Bronze'] ?? 0);
    if (tierDiff !== 0) return tierDiff;
    return titleCollator.compare(a.definition.title, b.definition.title);
  });
  return indexed;
}

export function filterIndexedEncounters(
  indexed: readonly IndexedCodexEncounter[],
  query: CodexQuery
): CodexEncounterRow[] {
  if (indexed.length === 0) return [];
  const needle = query.q.trim().toLowerCase();
  const queryHero = heroDisplayKey(query.hero) ?? query.hero;
  const out: CodexEncounterRow[] = [];

  for (const row of indexed) {
    const def = row.definition;
    if (query.tab === 'monsters' && def.kind !== 'monster') continue;
    if (query.tab === 'trainers' && def.kind !== 'trainer') continue;
    if (query.tab === 'merchants' && def.kind !== 'merchant') continue;
    if (query.tab === 'events') {
      if (def.kind !== 'event' && def.kind !== 'pedestal') continue;
      if (query.subKind !== 'all' && def.kind !== query.subKind) continue;
    }
    if (!query.showAll && !def.codexVisible) continue;
    if (query.tier !== 'all' && def.tier !== query.tier) continue;

    if (query.tab !== 'monsters' && queryHero !== 'all') {
      const matches =
        queryHero === 'Common'
          ? row.heroes.includes('Common')
          : row.heroes.includes('Common') || row.heroes.includes(queryHero);
      if (!matches) continue;
    }

    if (query.tab === 'monsters' && query.level !== 'all') {
      const lvl = def.monster?.level ?? 0;
      if (query.level === '10+') {
        if (lvl < 10) continue;
      } else if (lvl !== Number(query.level)) {
        continue;
      }
    }

    if (needle && !row.searchText.includes(needle)) continue;
    out.push(row);
  }

  return out;
}

export function filterEncounters(
  encounters: Record<string, EncounterDefinition> | undefined,
  nameOf: (id: string) => string | null,
  englishName: (id: string) => string | null,
  query: CodexQuery
): CodexEncounterRow[] {
  return filterIndexedEncounters(
    indexCodexEncounters(encounters, nameOf, englishName),
    query
  );
}
