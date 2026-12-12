import {
  HEROES,
  canonicalHeroId,
  cardTiers,
  type CardDefinition,
  type EncounterDefinition,
  type HeroId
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

export type CodexHero = HeroId | 'Common';

export const CODEX_HEROES: readonly CodexHero[] = [...HEROES, 'Common'];

function normalizeCodexHero(raw: string | null | undefined): CodexHero | null {
  if (!raw) return null;
  if (raw.trim().toLowerCase() === 'common') return 'Common';
  return canonicalHeroId(raw);
}

function normalizedHeroes(rawHeroes: readonly string[] | undefined): string[] {
  if (!rawHeroes?.length) return ['Common'];
  return rawHeroes.map((hero) => normalizeCodexHero(hero) ?? hero);
}

export type CodexSize = 'Small' | 'Medium' | 'Large';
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

export function parseCodexQuery(search: string): CodexQuery {
  const params = new URLSearchParams(search);
  const rawTab = params.get('tab');
  const tab: CodexTab = CODEX_TABS.includes(rawTab as CodexTab)
    ? (rawTab as CodexTab)
    : 'items';
  const rawHero = params.get('hero');
  const hero = normalizeCodexHero(rawHero) ?? 'all';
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

export type CodexEncounterRow = {
  id: string;
  definition: EncounterDefinition;
  englishTitle: string;
};

function matchesSearchText(haystack: string[], needle: string): boolean {
  if (!needle) return true;
  return haystack.some((part) => part.toLowerCase().includes(needle));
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

export function filterCards(
  cards: Record<string, CardDefinition> | undefined,
  englishName: (id: string) => string | null,
  tagLabels: Record<string, string>,
  type: 'Item' | 'Skill',
  query: CodexQuery
): CodexCardRow[] {
  if (!cards) return [];
  const needle = query.q.trim().toLowerCase();
  const queryHero =
    query.hero === 'all'
      ? 'all'
      : (normalizeCodexHero(query.hero) ?? query.hero);
  const out: CodexCardRow[] = [];
  for (const [id, def] of Object.entries(cards)) {
    if (def.type !== type) continue;
    const en = englishName(id) ?? '';
    if (
      !query.showAll &&
      (def.codexVisible === false || isInternalCard(def.title, en))
    )
      continue;
    if (queryHero !== 'all') {
      const heroes = normalizedHeroes(def.heroes);
      if (!heroes.includes(queryHero)) continue;
    }
    if (query.tier !== 'all' && def.startingTier !== query.tier) continue;
    if (type === 'Item' && query.size !== 'all' && def.size !== query.size)
      continue;
    if (needle) {
      const lineText = def.lines.flatMap((line) =>
        line.segments.map((seg) =>
          'text' in seg ? seg.text : 'label' in seg ? seg.label : ''
        )
      );
      const parts = [
        def.title ?? '',
        en,
        ...def.tags,
        ...def.tags.map((t) => tagLabels[t] ?? ''),
        ...lineText
      ];
      if (!matchesSearchText(parts, needle)) continue;
    }
    out.push({ id, definition: def, englishTitle: en });
  }
  out.sort((a, b) => {
    const tierDiff =
      (TIER_RANK[a.definition.startingTier] ?? 0) -
      (TIER_RANK[b.definition.startingTier] ?? 0);
    if (tierDiff !== 0) return tierDiff;
    return (a.definition.title ?? a.id).localeCompare(
      b.definition.title ?? b.id
    );
  });
  return out;
}

export function filterEncounters(
  encounters: Record<string, EncounterDefinition> | undefined,
  nameOf: (id: string) => string | null,
  englishName: (id: string) => string | null,
  query: CodexQuery
): CodexEncounterRow[] {
  if (!encounters) return [];
  const needle = query.q.trim().toLowerCase();
  const queryHero =
    query.hero === 'all'
      ? 'all'
      : (normalizeCodexHero(query.hero) ?? query.hero);
  const out: CodexEncounterRow[] = [];

  for (const [id, def] of Object.entries(encounters)) {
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
      const heroes = normalizedHeroes(def.heroes);
      const matches =
        queryHero === 'Common'
          ? heroes.includes('Common')
          : heroes.includes('Common') || heroes.includes(queryHero);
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

    const en = englishName(id) ?? def.internalName ?? '';
    if (needle) {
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
      if (!matchesSearchText(parts, needle)) continue;
    }

    out.push({ id, definition: def, englishTitle: en });
  }

  out.sort((a, b) => {
    if (query.tab === 'monsters') {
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
    return a.definition.title.localeCompare(b.definition.title);
  });

  return out;
}
