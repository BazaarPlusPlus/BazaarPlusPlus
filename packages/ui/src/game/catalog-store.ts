import type { CardDefinition } from './CardDetail';
import type { CardFx, FxMaterial } from './enchantment-fx/program';
import type {
  CardFilterMeta,
  EncounterCatalogData,
  EncounterDefinition
} from './encounter-types';
import { canonicalHeroKey } from './heroes';
import type { GameLocale } from './terms';
import type { EncounterArtLayers } from './types';

/**
 * Where the card catalog is read from: a directory holding `index.json` and the files it
 * names. Every named file is immutable; `revision` changes when `index.json` does.
 */
export type CardSource = { base: string; revision?: string };

/** The published Card Art set (root ADR 0020). */
export const publishedCardSource: CardSource = {
  base: 'https://cdn.bazaarplusplus.com/card-art/'
};

export type CardCatalogFetch = (input: string) => Promise<Response>;

export interface CardCatalogClientOptions {
  /** Custom fetch implementation for reading index, Card Text, and FX assets. */
  fetch?: CardCatalogFetch;
  /** Maximum cached JSON resource entries kept in LRU order (default 256). */
  maxEntries?: number;
}

export interface CardCatalogClient {
  /** Drops cached index, Card Text, and Enchantment FX material entries. */
  clear: () => void;
}

export type HeroIconVariant = 'portrait' | 'emblem';

export type Snapshot<T> = { data?: T; error?: unknown; pending: boolean };

export type CatalogEntry = {
  snapshot: Snapshot<unknown>;
  listeners: Set<() => void>;
  load: () => Promise<unknown>;
  promise?: Promise<unknown>;
};

export type ClientInternals = {
  entries: Map<string, CatalogEntry>;
  materials: Map<string, CardFx>;
  fetch: CardCatalogFetch;
  maxEntries: number;
};

type HeroFiles = Partial<Record<HeroIconVariant, string>>;

export type CatalogIndex = {
  art: Map<string, string>;
  /** English titles from GameData, for every card type. */
  names: Map<string, string>;
  fx: Map<string, string>;
  heroes: Map<string, HeroFiles>;
  encounterArt: Map<string, EncounterArtLayers>;
  icons: Map<string, string>;
  cardChrome: Map<string, string>;
  text: Partial<Record<GameLocale, string>>;
  encounters: Partial<Record<GameLocale, string>>;
};

export type CardKeywordInfo = {
  label: string | null;
  description: string | null;
};

export type CardTextData = {
  cards: Record<string, CardDefinition>;
  names: Record<string, string>;
  tagLabels: Record<string, string>;
  keywords: Record<string, CardKeywordInfo>;
};

const DEFAULT_MAX_ENTRIES = 256;

const clientInternals = new WeakMap<CardCatalogClient, ClientInternals>();

export const IDLE_SNAPSHOT: Snapshot<never> = { pending: false };
export const PENDING_SNAPSHOT: Snapshot<never> = { pending: true };

/**
 * Creates an isolated card catalog cache and fetcher for `<CardCatalog client={...}>`.
 * External apps and tests can pass a dedicated client instead of sharing the module default.
 */
export function createCardCatalogClient(
  options: CardCatalogClientOptions = {}
): CardCatalogClient {
  const entries = new Map<string, CatalogEntry>();
  const materials = new Map<string, CardFx>();
  const fetcher: CardCatalogFetch =
    options.fetch ?? ((url) => globalThis.fetch(url));
  const maxEntries = Math.max(1, options.maxEntries ?? DEFAULT_MAX_ENTRIES);
  const client: CardCatalogClient = {
    clear() {
      entries.clear();
      materials.clear();
    }
  };
  clientInternals.set(client, {
    entries,
    materials,
    fetch: fetcher,
    maxEntries
  });
  return client;
}

export const defaultClient = createCardCatalogClient();

export function internalsOf(client: CardCatalogClient): ClientInternals {
  const found = clientInternals.get(client);
  if (!found) {
    throw new Error(
      'CardCatalog client must come from createCardCatalogClient'
    );
  }
  return found;
}

function touchEntry(
  entries: Map<string, CatalogEntry>,
  key: string,
  found: CatalogEntry
) {
  entries.delete(key);
  entries.set(key, found);
}

function evictOverflow(internals: ClientInternals) {
  const { entries, maxEntries } = internals;
  if (entries.size <= maxEntries) return;
  for (const [key, item] of entries) {
    if (entries.size <= maxEntries) break;
    if (item.listeners.size === 0) {
      entries.delete(key);
    }
  }
}

function ensureEntry(
  internals: ClientInternals,
  key: string,
  load: () => Promise<unknown>
): CatalogEntry {
  let found = internals.entries.get(key);
  if (found) {
    touchEntry(internals.entries, key, found);
    return found;
  }
  found = { snapshot: PENDING_SNAPSHOT, listeners: new Set(), load };
  internals.entries.set(key, found);
  evictOverflow(internals);
  return found;
}

function startEntry(found: CatalogEntry): Promise<unknown> {
  const settle = (snapshot: Snapshot<unknown>) => {
    found.snapshot = snapshot;
    for (const notify of found.listeners) notify();
  };
  found.promise ??= found.load().then(
    (data) => {
      settle({ data, pending: false });
      return data;
    },
    (error: unknown) => {
      settle({ error, pending: false });
      throw error;
    }
  );
  return found.promise;
}

/** Pure snapshot read safe to call during React render (never mutates the cache Map). */
export function getResourceSnapshot<T>(
  internals: ClientInternals,
  key: string | null
): Snapshot<T> {
  if (!key) return IDLE_SNAPSHOT;
  const found = internals.entries.get(key);
  return (found?.snapshot ?? PENDING_SNAPSHOT) as Snapshot<T>;
}

/** Subscribes to a resource entry, starting the load on first mount and evicting failed entries on unmount. */
export function subscribeResource<T>(
  internals: ClientInternals,
  key: string | null,
  load: () => Promise<T>,
  notify: () => void
): () => void {
  if (!key) return () => {};
  const found = ensureEntry(internals, key, load);
  found.listeners.add(notify);
  startEntry(found).catch(() => {
    // The snapshot carries the error.
  });
  return () => {
    found.listeners.delete(notify);
    // Evict a failed fetch once unmounted so the next open retries (ADR 0025),
    // without triggering a re-fetch loop while still mounted.
    if (
      found.listeners.size === 0 &&
      found.snapshot.error !== undefined &&
      internals.entries.get(key) === found
    ) {
      internals.entries.delete(key);
    }
  };
}

export function requestResource<T>(
  internals: ClientInternals,
  key: string,
  load: () => Promise<T>
): Promise<T> {
  const found = ensureEntry(internals, key, load);
  return (startEntry(found) as Promise<T>).catch((error: unknown) => {
    if (internals.entries.get(key) === found) internals.entries.delete(key);
    throw error;
  });
}

export async function fetchJson(
  fetcher: CardCatalogFetch,
  url: string
): Promise<unknown> {
  const response = await fetcher(url);
  if (!response.ok) throw new Error(`${url} ${response.status}`);
  return (await response.json()) as unknown;
}

export const ART_FILE_PATTERN = /^[0-9a-f]{8,64}\.webp$/;
export const TEXTURE_FILE_PATTERN = /^tex-[0-9a-f]{20}\.webp$/;
export const MATERIAL_FILE_PATTERN = /^fx-[0-9a-f]{20}\.json$/;

// Legacy compatibility fallback for published CDN index.json files predating Rust fullBleed detection.
const LEGACY_FULL_BLEED_PORTRAITS = new Set(['e2ecd4d3e29b434ac3d5.webp']);

function heroFiles(value: unknown): Map<string, HeroFiles> {
  const out = new Map<string, HeroFiles>();
  if (!value || typeof value !== 'object') return out;
  for (const [hero, raw] of Object.entries(value)) {
    if (!raw || typeof raw !== 'object') continue;
    const record = raw as Record<string, unknown>;
    const parsed: HeroFiles = {};
    if (
      typeof record.portrait === 'string' &&
      ART_FILE_PATTERN.test(record.portrait)
    ) {
      parsed.portrait = record.portrait;
    }
    if (
      typeof record.emblem === 'string' &&
      ART_FILE_PATTERN.test(record.emblem)
    ) {
      parsed.emblem = record.emblem;
    }
    if (parsed.portrait || parsed.emblem) {
      out.set(canonicalHeroKey(hero), parsed);
    }
  }
  return out;
}

function files(value: unknown, pattern: RegExp) {
  const out = new Map<string, string>();
  if (value && typeof value === 'object') {
    for (const [id, file] of Object.entries(value)) {
      if (typeof file === 'string' && pattern.test(file)) {
        out.set(id.toLowerCase(), file);
      }
    }
  }
  return out;
}

function encounterFiles(value: unknown) {
  const out = new Map<string, EncounterArtLayers>();
  if (value && typeof value === 'object') {
    for (const [id, raw] of Object.entries(value)) {
      if (!raw || typeof raw !== 'object') continue;
      const { background, portrait, fullBleed } = raw as Record<
        string,
        unknown
      >;
      if (
        typeof background === 'string' &&
        ART_FILE_PATTERN.test(background) &&
        typeof portrait === 'string' &&
        ART_FILE_PATTERN.test(portrait)
      ) {
        const resolvedFullBleed =
          typeof fullBleed === 'boolean'
            ? fullBleed || undefined
            : LEGACY_FULL_BLEED_PORTRAITS.has(portrait) || undefined;
        out.set(id.toLowerCase(), {
          background,
          portrait,
          ...(resolvedFullBleed ? { fullBleed: true } : {})
        });
      }
    }
  }
  return out;
}

export function indexKey(source: CardSource): string {
  return `index ${source.base} ${source.revision ?? ''}`;
}

export async function loadIndex(
  fetcher: CardCatalogFetch,
  source: CardSource
): Promise<CatalogIndex> {
  const body = (await fetchJson(fetcher, source.base + 'index.json')) as Record<
    string,
    unknown
  >;
  if (!body.cards || typeof body.cards !== 'object') {
    throw new Error('Invalid card catalog index');
  }
  const text: CatalogIndex['text'] = {};
  const named = (body.text ?? {}) as Record<string, unknown>;
  for (const locale of ['en', 'zh'] as const) {
    const file = named[locale];
    if (
      typeof file === 'string' &&
      new RegExp(`^text-${locale}-[0-9a-f]{20}\\.json$`).test(file)
    ) {
      text[locale] = file;
    }
  }
  const encounters: CatalogIndex['encounters'] = {};
  const namedEncounters = (body.encounters ?? {}) as Record<string, unknown>;
  for (const locale of ['en', 'zh'] as const) {
    const file = namedEncounters[locale];
    if (
      typeof file === 'string' &&
      new RegExp(`^encounters-${locale}-[0-9a-f]{20}\\.json$`).test(file)
    ) {
      encounters[locale] = file;
    }
  }
  return {
    art: files(body.cards, ART_FILE_PATTERN),
    names: files(body.names, /./),
    fx: files(body.fx, MATERIAL_FILE_PATTERN),
    heroes: heroFiles(body.heroes),
    encounterArt: encounterFiles(body.encounterArt),
    icons: files(body.icons, ART_FILE_PATTERN),
    cardChrome: files(body.cardChrome, ART_FILE_PATTERN),
    text,
    encounters
  };
}

function stripMarkupTags(raw: string): string {
  let out = '';
  let inTag = false;
  for (let i = 0; i < raw.length; i++) {
    const ch = raw[i];
    if (ch === '<') {
      inTag = true;
    } else if (ch === '>') {
      inTag = false;
    } else if (!inTag) {
      out += ch;
    }
  }
  return out.trim();
}

export async function loadText(
  fetcher: CardCatalogFetch,
  url: string
): Promise<CardTextData> {
  const body = (await fetchJson(fetcher, url)) as {
    version: number;
    tagLabels?: Record<string, string>;
    keywords?: Record<
      string,
      { label?: string | null; description?: string | null }
    >;
    names?: Record<string, string>;
    // Each distinct enchantment definition is stored once; a card names it by position.
    enchantments: CardDefinition['enchantments'][string][];
    cards: Record<
      string,
      Omit<CardDefinition, 'enchantments'> & {
        enchantments: Record<string, number>;
      }
    >;
  };
  if (body.version !== 2 || !body.cards || !body.enchantments) {
    throw new Error('Invalid Card Text');
  }
  const cards: Record<string, CardDefinition> = {};
  for (const [id, card] of Object.entries(body.cards)) {
    const named: CardDefinition['enchantments'] = {};
    for (const [name, position] of Object.entries(card.enchantments)) {
      const effect = body.enchantments[position];
      if (!effect) throw new Error('Invalid Card Text');
      named[name] = effect;
    }
    cards[id.toLowerCase()] = { ...card, enchantments: named };
  }
  const names: Record<string, string> = {};
  if (body.names && typeof body.names === 'object') {
    for (const [id, title] of Object.entries(body.names)) {
      if (typeof title === 'string' && title.trim()) {
        names[id.toLowerCase()] = title.trim();
      }
    }
  }
  const keywords: Record<string, CardKeywordInfo> = {};
  if (body.keywords && typeof body.keywords === 'object') {
    for (const [key, entry] of Object.entries(body.keywords)) {
      if (!entry || typeof entry !== 'object') continue;
      const label =
        typeof entry.label === 'string' && entry.label.trim()
          ? entry.label.trim()
          : null;
      const rawDesc =
        typeof entry.description === 'string'
          ? stripMarkupTags(entry.description)
          : '';
      keywords[key.toLowerCase()] = {
        label,
        description: rawDesc || null
      };
    }
  }
  return { cards, names, tagLabels: body.tagLabels ?? {}, keywords };
}

export async function loadEncounters(
  fetcher: CardCatalogFetch,
  url: string
): Promise<EncounterCatalogData> {
  const body = (await fetchJson(fetcher, url)) as {
    version: number;
    encounters?: Record<string, EncounterDefinition>;
    cardMeta?: Record<string, CardFilterMeta>;
  };
  if (
    body.version !== 1 ||
    !body.encounters ||
    typeof body.encounters !== 'object'
  ) {
    throw new Error('Invalid Encounter Catalog');
  }
  const encounters: Record<string, EncounterDefinition> = {};
  for (const [id, item] of Object.entries(body.encounters)) {
    encounters[id.toLowerCase()] = item;
  }
  const cardMeta: Record<string, CardFilterMeta> = {};
  if (body.cardMeta && typeof body.cardMeta === 'object') {
    for (const [id, meta] of Object.entries(body.cardMeta)) {
      cardMeta[id.toLowerCase()] = meta;
    }
  }
  return { encounters, cardMeta };
}

/** Stable cached `CardFx` handle per client, source base, material file, and size mode. */
export function getCardFx(
  internals: ClientInternals,
  source: CardSource,
  file: string,
  tiny: boolean,
  slots?: number
): CardFx {
  const base = source.base;
  const key = `${base}\0${file}\0${tiny}\0${slots ?? ''}`;
  let found = internals.materials.get(key);
  if (!found) {
    found = {
      tiny,
      slots,
      material: () =>
        requestResource(internals, base + file, () =>
          fetchJson(internals.fetch, base + file)
        ) as Promise<FxMaterial>,
      texture: async (filename) => {
        if (
          !ART_FILE_PATTERN.test(filename) &&
          !TEXTURE_FILE_PATTERN.test(filename)
        ) {
          throw new Error('Invalid texture filename');
        }
        const response = await internals.fetch(base + filename);
        if (!response.ok) throw new Error('Unavailable card texture');
        return response.blob();
      }
    };
    internals.materials.set(key, found);
  }
  return found;
}
