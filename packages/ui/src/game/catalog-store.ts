import {
  catalogDigest,
  catalogVersions,
  catalogUrl,
  isCatalogRecord,
  readCatalogIndex,
  readSocketFx,
  type SocketFxAttribute,
  type CardSource
} from '../catalog';
import type { SocketFxSource } from './socket-fx/program';
import type { CardDefinition } from './CardDetail';
import type { CardFx, FxMaterial } from './enchantment-fx/program';
import type {
  CardFilterMeta,
  EncounterCatalogData,
  EncounterDefinition
} from './encounter-types';
import { canonicalHeroKey } from './hero-identity';

export {
  publishedCardSource,
  type CardSource,
  type HeroIconVariant
} from '../catalog';

export type CardCatalogFetch = (input: string) => Promise<Response>;

export interface CardCatalogClientOptions {
  /** Custom fetch implementation for reading index, Card Text, and FX assets. */
  fetch?: CardCatalogFetch;
  /** Maximum cached JSON resource entries kept in LRU order (default 256). */
  maxEntries?: number;
}

export interface CardCatalogClient {
  /** Drops cached resources and refreshes any currently mounted catalog readers. */
  clear: () => void;
}

export type Snapshot<T> = { data?: T; error?: unknown; pending: boolean };

export type CatalogEntry = {
  snapshot: Snapshot<unknown>;
  listeners: Set<() => void>;
  load: () => Promise<unknown>;
  promise?: Promise<unknown>;
  activeToken?: object;
};

export type ClientInternals = {
  entries: Map<string, CatalogEntry>;
  materials: Map<string, CardFx>;
  fetch: CardCatalogFetch;
  maxEntries: number;
};

export type CardKeywordInfo = {
  label: string | null;
  description: string | null;
};

export type CardTextData = {
  cards: Record<string, CardDefinition>;
  socketEffects: Record<string, CardDefinition>;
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
      for (const [key, entry] of entries) {
        if (entry.listeners.size === 0) {
          entries.delete(key);
          continue;
        }
        // Keep the entry object so existing useSyncExternalStore subscriptions
        // remain attached, but invalidate and restart its request in place.
        entry.snapshot = PENDING_SNAPSHOT;
        entry.promise = undefined;
        entry.activeToken = undefined;
        startEntry(entry).catch(() => {
          // The snapshot carries the error.
        });
        for (const notify of entry.listeners) notify();
      }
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
  if (found.promise) return found.promise;
  const settle = (snapshot: Snapshot<unknown>) => {
    found.snapshot = snapshot;
    for (const notify of found.listeners) notify();
  };
  const token = {};
  found.activeToken = token;
  const promise = found.load().then(
    (data) => {
      if (found.activeToken === token) settle({ data, pending: false });
      return data;
    },
    (error: unknown) => {
      if (found.activeToken === token) settle({ error, pending: false });
      throw error;
    }
  );
  found.promise = promise;
  return promise;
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
    // Evict a failed fetch once unmounted so the next open retries,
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
  const promise = startEntry(found) as Promise<T>;
  return promise.catch((error: unknown) => {
    if (internals.entries.get(key) === found && found.promise === promise) {
      internals.entries.delete(key);
    }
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

// 6.5.1 offline catalogs predate the exporter's fullBleed flag.
const FULL_BLEED_PORTRAIT = 'e2ecd4d3e29b434ac3d5.webp';

function lookup<T>(
  entries: Record<string, T>,
  key = (id: string) => id.toLowerCase()
) {
  return new Map(
    Object.entries(entries).map(([id, value]) => [key(id), value])
  );
}

export function indexKey(source: CardSource): string {
  return `index ${source.base} ${source.revision ?? ''}`;
}

export async function loadIndex(fetcher: CardCatalogFetch, source: CardSource) {
  const index = readCatalogIndex(
    await fetchJson(fetcher, catalogUrl(source.base, 'index.json'))
  );
  for (const layers of Object.values(index.encounterArt)) {
    if (
      layers.fullBleed === undefined &&
      layers.portrait === FULL_BLEED_PORTRAIT
    )
      layers.fullBleed = true;
  }
  return {
    art: lookup(index.cards),
    names: lookup(index.names),
    fx: lookup(index.fx),
    socketFx: lookup(index.socketFx),
    heroes: lookup(index.heroes, canonicalHeroKey),
    encounterArt: lookup(index.encounterArt),
    icons: lookup(index.icons),
    cardChrome: lookup(index.cardChrome),
    text: index.text,
    encounters: index.encounters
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
  const body = await fetchJson(fetcher, url);
  if (!isCatalogRecord(body)) throw new Error('Invalid Card Text');
  if (
    body.version !== catalogVersions.text ||
    !isCatalogRecord(body.cards) ||
    !Array.isArray(body.enchantments) ||
    (body.socketEffects !== undefined && !isCatalogRecord(body.socketEffects))
  ) {
    throw new Error('Invalid Card Text');
  }
  const cards: Record<string, CardDefinition> = {};
  for (const [id, card] of Object.entries(body.cards)) {
    if (!isCatalogRecord(card) || !isCatalogRecord(card.enchantments)) {
      throw new Error('Invalid Card Text');
    }
    const named: CardDefinition['enchantments'] = {};
    for (const [name, position] of Object.entries(card.enchantments)) {
      if (
        typeof position !== 'number' ||
        !Number.isInteger(position) ||
        position < 0
      )
        throw new Error('Invalid Card Text');
      const effect = body.enchantments[position];
      if (!isCatalogRecord(effect)) throw new Error('Invalid Card Text');
      named[name] = effect as CardDefinition['enchantments'][string];
    }
    cards[id.toLowerCase()] = {
      ...card,
      enchantments: named
    } as CardDefinition;
  }
  const socketEffects: Record<string, CardDefinition> = {};
  if (isCatalogRecord(body.socketEffects)) {
    for (const [id, card] of Object.entries(body.socketEffects)) {
      if (!isCatalogRecord(card) || !isCatalogRecord(card.enchantments)) {
        throw new Error('Invalid Card Text');
      }
      const named: CardDefinition['enchantments'] = {};
      for (const [name, position] of Object.entries(card.enchantments)) {
        if (
          typeof position !== 'number' ||
          !Number.isInteger(position) ||
          position < 0
        )
          throw new Error('Invalid Card Text');
        const effect = body.enchantments[position];
        if (!isCatalogRecord(effect)) throw new Error('Invalid Card Text');
        named[name] = effect as CardDefinition['enchantments'][string];
      }
      socketEffects[id.toLowerCase()] = {
        ...card,
        enchantments: named
      } as CardDefinition;
    }
  }
  const names: Record<string, string> = {};
  if (isCatalogRecord(body.names)) {
    for (const [id, title] of Object.entries(body.names)) {
      if (typeof title === 'string' && title.trim()) {
        names[id.toLowerCase()] = title.trim();
      }
    }
  }
  const keywords: Record<string, CardKeywordInfo> = {};
  if (isCatalogRecord(body.keywords)) {
    for (const [key, entry] of Object.entries(body.keywords)) {
      if (!isCatalogRecord(entry)) continue;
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
  const tagLabels: Record<string, string> = {};
  if (isCatalogRecord(body.tagLabels)) {
    for (const [key, value] of Object.entries(body.tagLabels)) {
      if (typeof value === 'string') tagLabels[key] = value;
    }
  }
  return { cards, socketEffects, names, tagLabels, keywords };
}

export async function loadEncounters(
  fetcher: CardCatalogFetch,
  url: string
): Promise<EncounterCatalogData> {
  const body = await fetchJson(fetcher, url);
  if (!isCatalogRecord(body)) throw new Error('Invalid Encounter Catalog');
  if (
    body.version !== catalogVersions.encounters ||
    !isCatalogRecord(body.encounters)
  ) {
    throw new Error('Invalid Encounter Catalog');
  }
  const encounters: Record<string, EncounterDefinition> = {};
  for (const [id, item] of Object.entries(body.encounters)) {
    if (!isCatalogRecord(item)) throw new Error('Invalid Encounter Catalog');
    encounters[id.toLowerCase()] = item as EncounterDefinition;
  }
  const cardMeta: Record<string, CardFilterMeta> = {};
  if (body.cardMeta !== undefined && !isCatalogRecord(body.cardMeta)) {
    throw new Error('Invalid Encounter Catalog');
  }
  if (isCatalogRecord(body.cardMeta)) {
    for (const [id, meta] of Object.entries(body.cardMeta)) {
      if (!isCatalogRecord(meta)) throw new Error('Invalid Encounter Catalog');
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
        requestResource(internals, catalogUrl(base, file), () =>
          fetchJson(internals.fetch, catalogUrl(base, file))
        ) as Promise<FxMaterial>,
      texture: textureLoader(internals, base, true)
    };
    internals.materials.set(key, found);
  }
  return found;
}

function textureLoader(
  internals: ClientInternals,
  base: string,
  allowArt: boolean
) {
  return async (filename: string) => {
    if (
      (!allowArt || !catalogDigest('art', filename)) &&
      !catalogDigest('texture', filename)
    ) {
      throw new Error('Invalid texture filename');
    }
    const response = await internals.fetch(catalogUrl(base, filename));
    if (!response.ok) throw new Error('Unavailable card texture');
    return response.blob();
  };
}

export function getSocketFx(
  internals: ClientInternals,
  source: CardSource,
  file: string,
  attribute: SocketFxAttribute
): SocketFxSource {
  const url = catalogUrl(source.base, file);
  return {
    material: () =>
      requestResource(internals, 'socket ' + attribute + ' ' + url, async () =>
        readSocketFx(await fetchJson(internals.fetch, url), attribute)
      ),
    texture: textureLoader(internals, source.base, false)
  };
}
