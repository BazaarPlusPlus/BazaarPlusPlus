import {
  createContext,
  use,
  useCallback,
  useMemo,
  useState,
  useSyncExternalStore,
  type ComponentType,
  type ReactNode
} from 'react';
import { Button } from '../Button';
import { Dialog, DialogBody, DialogCard, DialogFooter } from '../Dialog';
import type { GameCard } from './Card';
import { CardDetail, type CardDefinition } from './CardDetail';
import { EncounterDetail } from './EncounterDetail';
import type {
  CardFilterMeta,
  EncounterCatalogData,
  EncounterDefinition
} from './encounter-types';
import type { CardFx, FxMaterial } from './enchantment-fx/program';
import { gameTerms, type GameLocale, type GameTerms } from './terms';
import {
  cardTiers,
  enchantments,
  type CardSize,
  type EncounterArtLayers
} from './types';

/**
 * Where the card catalog is read from: a directory holding `index.json` and the files it
 * names. Every named file is immutable; `revision` changes when `index.json` does.
 */
export type CardSource = { base: string; revision?: string };

/** The published Card Art set (root ADR 0020). */
export const publishedCardSource: CardSource = {
  base: 'https://cdn.bazaarplusplus.com/card-art/'
};

/** A card as Runs record it; `name` is the product's own name for it, used when the catalog has none. */
export type CardInput = {
  templateId: string | null;
  instanceId?: string;
  type?: string | null;
  tier: string | null;
  enchant: string | null;
  size?: number | null;
  name?: string | null;
};

type Snapshot<T> = { data?: T; error?: unknown; pending: boolean };
type Entry = {
  snapshot: Snapshot<unknown>;
  listeners: Set<() => void>;
  load: () => Promise<unknown>;
  promise?: Promise<unknown>;
};

export type CardCatalogFetch = (input: string) => Promise<Response>;

export interface CardCatalogClientOptions {
  /** Custom fetch implementation for reading index, Card Text, and FX assets. */
  fetch?: CardCatalogFetch;
}

export interface CardCatalogClient {
  /** Drops cached index, Card Text, and Enchantment FX material entries. */
  clear: () => void;
}

type ClientInternals = {
  entries: Map<string, Entry>;
  fetch: CardCatalogFetch;
};

const clientInternals = new WeakMap<CardCatalogClient, ClientInternals>();
const IDLE: Snapshot<never> = { pending: false };

/**
 * Creates an isolated card catalog cache and fetcher for `<CardCatalog client={...}>`.
 * External apps and tests can pass a dedicated client instead of sharing the module default.
 */
export function createCardCatalogClient(
  options: CardCatalogClientOptions = {}
): CardCatalogClient {
  const entries = new Map<string, Entry>();
  const fetcher: CardCatalogFetch =
    options.fetch ?? ((url) => globalThis.fetch(url));
  const client: CardCatalogClient = {
    clear() {
      entries.clear();
    }
  };
  clientInternals.set(client, { entries, fetch: fetcher });
  return client;
}

// One shared cache per page when no custom client is passed.
const defaultClient = createCardCatalogClient();

function internalsOf(client: CardCatalogClient): ClientInternals {
  const found = clientInternals.get(client);
  if (!found)
    throw new Error(
      'CardCatalog client must come from createCardCatalogClient'
    );
  return found;
}

function entry(
  entries: Map<string, Entry>,
  key: string,
  load: () => Promise<unknown>
) {
  let found = entries.get(key);
  if (!found) {
    found = { snapshot: { pending: true }, listeners: new Set(), load };
    entries.set(key, found);
  }
  return found;
}

function start(found: Entry) {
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

function request<T>(
  entries: Map<string, Entry>,
  key: string,
  load: () => Promise<T>
): Promise<T> {
  const found = entry(entries, key, load);
  return (start(found) as Promise<T>).catch((error: unknown) => {
    // A failed request is tried again the next time something asks for it.
    if (entries.get(key) === found) entries.delete(key);
    throw error;
  });
}

function useResource<T>(
  entries: Map<string, Entry>,
  key: string | null,
  load: () => Promise<T>
): Snapshot<T> {
  const found = key ? entry(entries, key, load) : null;
  const subscribe = useCallback(
    (notify: () => void) => {
      if (!found) return () => {};
      found.listeners.add(notify);
      start(found).catch(() => {
        // The snapshot carries the error.
      });
      return () => {
        found.listeners.delete(notify);
        // Evict a failed fetch once unmounted so the next open retries (ADR 0025),
        // without triggering a re-fetch loop while still mounted.
        if (
          key &&
          found.listeners.size === 0 &&
          found.snapshot.error !== undefined &&
          entries.get(key) === found
        ) {
          entries.delete(key);
        }
      };
    },
    [entries, found, key]
  );
  return useSyncExternalStore(
    subscribe,
    () => found?.snapshot ?? IDLE,
    () => found?.snapshot ?? IDLE
  ) as Snapshot<T>;
}

async function json(fetcher: CardCatalogFetch, url: string) {
  const response = await fetcher(url);
  if (!response.ok) throw new Error(`${url} ${response.status}`);
  return (await response.json()) as unknown;
}

const ART = /^[0-9a-f]{8,64}\.webp$/;
const TEXTURE = /^tex-[0-9a-f]{20}\.webp$/;
const MATERIAL = /^fx-[0-9a-f]{20}\.json$/;
// The Lord of the Wastes portrait has hard edges on both sides.
const FULL_BLEED_PORTRAITS = new Set(['e2ecd4d3e29b434ac3d5.webp']);

export type HeroIconVariant = 'portrait' | 'emblem';

type HeroFiles = Partial<Record<HeroIconVariant, string>>;

type Index = {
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

function canonicalHeroKey(hero: string): string {
  const normalized = hero
    .trim()
    .toLowerCase()
    .replace(/[^a-z0-9]/g, '');
  switch (normalized) {
    case 'doo':
    case 'dooley':
      return 'dooley';
    case 'jul':
    case 'jules':
      return 'jules';
    case 'kar':
    case 'karnok':
      return 'karnok';
    case 'mak':
      return 'mak';
    case 'pyg':
    case 'pygmalien':
      return 'pygmalien';
    case 'ste':
    case 'stelle':
      return 'stelle';
    case 'dra':
    case 'hero8':
    case 'thedragons':
      return 'thedragons';
    case 'van':
    case 'vanessa':
      return 'vanessa';
    default:
      return normalized;
  }
}

function heroFiles(value: unknown): Map<string, HeroFiles> {
  const out = new Map<string, HeroFiles>();
  if (!value || typeof value !== 'object') return out;
  for (const [hero, raw] of Object.entries(value)) {
    if (!raw || typeof raw !== 'object') continue;
    const record = raw as Record<string, unknown>;
    const parsed: HeroFiles = {};
    if (typeof record.portrait === 'string' && ART.test(record.portrait))
      parsed.portrait = record.portrait;
    if (typeof record.emblem === 'string' && ART.test(record.emblem))
      parsed.emblem = record.emblem;
    if (parsed.portrait || parsed.emblem)
      out.set(canonicalHeroKey(hero), parsed);
  }
  return out;
}

function files(value: unknown, pattern: RegExp) {
  const out = new Map<string, string>();
  if (value && typeof value === 'object')
    for (const [id, file] of Object.entries(value))
      if (typeof file === 'string' && pattern.test(file))
        out.set(id.toLowerCase(), file);
  return out;
}

function encounterFiles(value: unknown) {
  const out = new Map<string, EncounterArtLayers>();
  if (value && typeof value === 'object') {
    for (const [id, raw] of Object.entries(value)) {
      if (!raw || typeof raw !== 'object') continue;
      const { background, portrait } = raw as Record<string, unknown>;
      if (
        typeof background === 'string' &&
        ART.test(background) &&
        typeof portrait === 'string' &&
        ART.test(portrait)
      )
        out.set(id.toLowerCase(), { background, portrait });
    }
  }
  return out;
}

async function loadIndex(
  fetcher: CardCatalogFetch,
  source: CardSource
): Promise<Index> {
  const body = (await json(fetcher, source.base + 'index.json')) as Record<
    string,
    unknown
  >;
  if (!body.cards || typeof body.cards !== 'object')
    throw new Error('Invalid card catalog index');
  const text: Index['text'] = {};
  const named = (body.text ?? {}) as Record<string, unknown>;
  for (const locale of ['en', 'zh'] as const) {
    const file = named[locale];
    if (
      typeof file === 'string' &&
      new RegExp(`^text-${locale}-[0-9a-f]{20}\\.json$`).test(file)
    )
      text[locale] = file;
  }
  const encounters: Index['encounters'] = {};
  const namedEncounters = (body.encounters ?? {}) as Record<string, unknown>;
  for (const locale of ['en', 'zh'] as const) {
    const file = namedEncounters[locale];
    if (
      typeof file === 'string' &&
      new RegExp(`^encounters-${locale}-[0-9a-f]{20}\\.json$`).test(file)
    )
      encounters[locale] = file;
  }
  return {
    art: files(body.cards, ART),
    names: files(body.names, /./),
    fx: files(body.fx, MATERIAL),
    heroes: heroFiles(body.heroes),
    encounterArt: encounterFiles(body.encounterArt),
    icons: files(body.icons, ART),
    cardChrome: files(body.cardChrome, ART),
    text,
    encounters
  };
}

type CardText = {
  cards: Record<string, CardDefinition>;
  names: Record<string, string>;
  tagLabels: Record<string, string>;
};

async function loadText(
  fetcher: CardCatalogFetch,
  url: string
): Promise<CardText> {
  const body = (await json(fetcher, url)) as {
    version: number;
    tagLabels?: Record<string, string>;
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
  if (body.version !== 2 || !body.cards || !body.enchantments)
    throw new Error('Invalid Card Text');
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
  return { cards, names, tagLabels: body.tagLabels ?? {} };
}

async function loadEncounters(
  fetcher: CardCatalogFetch,
  url: string
): Promise<EncounterCatalogData> {
  const body = (await json(fetcher, url)) as {
    version: number;
    encounters?: Record<string, EncounterDefinition>;
    cardMeta?: Record<string, CardFilterMeta>;
  };
  if (
    body.version !== 1 ||
    !body.encounters ||
    typeof body.encounters !== 'object'
  )
    throw new Error('Invalid Encounter Catalog');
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

function indexKey(source: CardSource) {
  return `index ${source.base} ${source.revision ?? ''}`;
}

function useIndex(internals: ClientInternals, source: CardSource | null) {
  return useResource(internals.entries, source && indexKey(source), () =>
    source
      ? loadIndex(internals.fetch, source)
      : Promise.reject(new Error('No card source'))
  );
}

/** The Card Text for a locale; English when the catalog has none for it. */
function useCardText(
  internals: ClientInternals,
  source: CardSource | null,
  locale: GameLocale
) {
  const index = useIndex(internals, source);
  const language = index.data?.text[locale] ? locale : 'en';
  const file = index.data?.text[language];
  const url = source && file ? source.base + file : null;
  const text = useResource(internals.entries, url, () =>
    url
      ? loadText(internals.fetch, url)
      : Promise.reject(new Error('No Card Text'))
  );
  return {
    cards: text.data?.cards,
    names: text.data?.names,
    tagLabels: language === locale ? (text.data?.tagLabels ?? {}) : {},
    loading: index.pending || text.pending,
    error: index.error ?? text.error
  };
}

/** Lazy encounter/monster/trainer catalog loader; does nothing when `source` is null. */
function useEncountersResource(
  internals: ClientInternals,
  source: CardSource | null,
  locale: GameLocale
) {
  const index = useIndex(internals, source);
  const language = index.data?.encounters[locale] ? locale : 'en';
  const file = index.data?.encounters[language];
  const url = source && file ? source.base + file : null;
  const result = useResource(internals.entries, url, () =>
    url
      ? loadEncounters(internals.fetch, url)
      : Promise.reject(new Error('No Encounter Catalog'))
  );
  const available = Boolean(file);
  return {
    encounters: result.data?.encounters,
    cardMeta: result.data?.cardMeta,
    available,
    loading: index.pending || (available && result.pending),
    error: index.error ?? result.error
  };
}

type Display = Omit<GameCard, 'preview' | 'onOpen'>;
type Selection = { templateId: string | null; card: Display };

type Catalog = {
  source: CardSource | null;
  locale: GameLocale;
  terms: GameTerms;
  /** A card's name in the catalog's locale; null when the catalog does not know it. */
  name: (templateId: string) => string | null;
  /** A card's English title from `index.names`, available in every locale without extra fetches. */
  englishName: (templateId: string) => string | null;
  /** A hero's icon URL (`portrait` medallion or `emblem` badge); null when unavailable. */
  heroIcon: (
    hero: string | null | undefined,
    variant?: HeroIconVariant
  ) => string | null;
  /** An official game UI/status/keyword icon URL (e.g. `burn`, `poison`, `xp`); null when unavailable. */
  icon: (name: string | null | undefined) => string | null;
  /** An official normalized 2D card chrome URL (e.g. `frame-diamond-3`, `gem-damage`, `ammo-bar`); null when unavailable. */
  chrome: (name: string | null | undefined) => string | null;
  /** The card as the board, replay and detail show it, with its preview and dialog. */
  card: (input: CardInput) => GameCard;
};

const CatalogContext = createContext<Catalog | null>(null);
const ClientContext = createContext<ClientInternals>(
  internalsOf(defaultClient)
);

export function useCardCatalog(): Catalog {
  const catalog = use(CatalogContext);
  if (!catalog) throw new Error('useCardCatalog needs a CardCatalog');
  return catalog;
}

/** Non-throwing lookup for shared components that may render outside `<CardCatalog>`. */
export function useOptionalCardCatalog(): Catalog | null {
  return use(CatalogContext);
}

/** Read all localized Item & Skill definitions from the active `<CardCatalog>` (lazy when `enabled`). */
export function useCardDefinitions(enabled = true) {
  const catalog = useOptionalCardCatalog();
  const internals = use(ClientContext);
  return useCardText(
    internals,
    enabled && catalog ? catalog.source : null,
    catalog?.locale ?? 'en'
  );
}

/** Read localized Monster, Trainer, Merchant, Event and Pedestal definitions lazily from `<CardCatalog>`. */
export function useEncounterCatalog(enabled = true) {
  const catalog = useOptionalCardCatalog();
  const internals = use(ClientContext);
  return useEncountersResource(
    internals,
    enabled && catalog ? catalog.source : null,
    catalog?.locale ?? 'en'
  );
}

function Definition({
  templateId,
  card,
  titleId,
  preview = false
}: {
  templateId: string | null;
  card: Display;
  titleId?: string;
  preview?: boolean;
}) {
  const { source, locale, terms } = useCardCatalog();
  const internals = use(ClientContext);
  const isEncounter =
    card.encounterKind === 'monster' || card.encounterKind === 'encounter';
  const encounterData = useEncountersResource(
    internals,
    isEncounter && templateId ? source : null,
    locale
  );
  const encounterDef =
    isEncounter && templateId
      ? encounterData.encounters?.[templateId.toLowerCase()]
      : undefined;
  const { cards, tagLabels, loading } = useCardText(
    internals,
    encounterDef ? null : source,
    locale
  );
  if (encounterDef) {
    return (
      <EncounterDetail
        encounter={card}
        definition={encounterDef}
        titleId={titleId}
        preview={preview}
        locale={locale}
      />
    );
  }
  return (
    <CardDetail
      card={card}
      definition={templateId ? cards?.[templateId.toLowerCase()] : undefined}
      tagLabels={tagLabels}
      labels={
        loading || (isEncounter && encounterData.loading)
          ? { ...terms.card, unavailable: terms.loading }
          : terms.card
      }
      tierLabels={terms.tiers}
      enchantLabels={terms.enchantments}
      titleId={titleId}
      preview={preview}
    />
  );
}

/** Shows the card dialog while `open`; a product with a modal stack replaces it. */
export type CardDialogHost = ComponentType<{
  open: boolean;
  children: ReactNode;
}>;

function PlainHost({ open, children }: { open: boolean; children: ReactNode }) {
  return open ? children : null;
}

/**
 * Card names, art, Enchantment FX and Card Text from one card catalog, for every card shown
 * inside it; clicking a card opens its detail dialog.
 */
export function CardCatalog({
  source,
  locale,
  preloadLocaleText = true,
  client = defaultClient,
  dialogHost: Host = PlainHost,
  children
}: {
  source: CardSource | null;
  locale: GameLocale;
  /** Skip the eager localized Card Text request on surfaces that only use art. */
  preloadLocaleText?: boolean;
  client?: CardCatalogClient;
  dialogHost?: CardDialogHost;
  children: ReactNode;
}) {
  const internals = internalsOf(client);
  const index = useIndex(internals, source).data;
  // Names in Chinese come from the Chinese Card Text, so it loads with the page.
  const zhText = useCardText(
    internals,
    preloadLocaleText && locale === 'zh' ? source : null,
    'zh'
  );
  const titles = zhText.cards;
  const extraTitles = zhText.names;
  const [selectionStack, setSelectionStack] = useState<Selection[]>([]);
  const selection = selectionStack.at(-1) ?? null;
  const terms = gameTerms[locale];
  const catalog = useMemo<Catalog>(() => {
    const materials = new Map<string, CardFx>();
    const name = (id: string) => {
      const key = id.toLowerCase();
      return (
        titles?.[key]?.title ||
        extraTitles?.[key] ||
        index?.names.get(key) ||
        null
      );
    };
    const englishName = (id: string) =>
      index?.names.get(id.toLowerCase()) ?? null;
    const heroIcon = (
      hero: string | null | undefined,
      variant: HeroIconVariant = 'portrait'
    ) => {
      if (!source || !hero) return null;
      const icons = index?.heroes.get(canonicalHeroKey(hero));
      const file = icons?.[variant] ?? icons?.portrait ?? icons?.emblem;
      return file ? source.base + file : null;
    };
    const icon = (iconName: string | null | undefined) => {
      if (!source || !iconName) return null;
      const file = index?.icons.get(iconName.trim().toLowerCase());
      return file ? source.base + file : null;
    };
    const chrome = (chromeName: string | null | undefined) => {
      if (!source || !chromeName) return null;
      const file = index?.cardChrome.get(chromeName.trim().toLowerCase());
      return file ? source.base + file : null;
    };
    const fx = (id: string, tiny: boolean, slots?: number) => {
      const file = index?.fx.get(id.toLowerCase());
      if (!source || !file) return;
      const key = `${file} ${tiny} ${slots}`;
      let found = materials.get(key);
      if (!found) {
        const base = source.base;
        found = {
          tiny,
          slots,
          material: () =>
            request(internals.entries, base + file, () =>
              json(internals.fetch, base + file)
            ) as Promise<FxMaterial>,
          texture: async (filename) => {
            if (!ART.test(filename) && !TEXTURE.test(filename))
              throw new Error('Invalid texture filename');
            const response = await internals.fetch(base + filename);
            if (!response.ok) throw new Error('Unavailable card texture');
            return response.blob();
          }
        };
        materials.set(key, found);
      }
      return found;
    };
    const card = (input: CardInput): GameCard => {
      const id = input.templateId;
      const tier = cardTiers.find((value) => value === input.tier) ?? null;
      const enchant =
        enchantments.find((value) => value === input.enchant) ?? null;
      const file = id ? index?.art.get(id.toLowerCase()) : undefined;
      const layers = id ? index?.encounterArt.get(id.toLowerCase()) : undefined;
      const encounterKind =
        input.type === 'CombatEncounter'
          ? 'monster'
          : input.type === 'PvpEncounter'
            ? 'pvp'
            : layers ||
                input.type === 'EventEncounter' ||
                input.type === 'PedestalEncounter'
              ? 'encounter'
              : undefined;
      const display: Display = {
        name:
          (id && name(id)) ||
          input.name ||
          (input.type === 'PvpEncounter'
            ? terms.pvp
            : (id?.slice(0, 8) ?? input.instanceId ?? '')),
        art: source && file ? source.base + file : null,
        fx:
          enchant && id
            ? fx(id, enchant === 'Tiny', input.size ?? undefined)
            : undefined,
        tier,
        tierLabel: input.tier ? (tier ? terms.tiers[tier] : input.tier) : '',
        enchant,
        enchantLabel: enchant
          ? terms.enchantments[enchant]
          : (input.enchant ?? ''),
        isSkill: input.type === 'Skill' || undefined,
        encounterKind,
        encounterArt:
          source && layers
            ? {
                background: source.base + layers.background,
                portrait: source.base + layers.portrait,
                fullBleed:
                  FULL_BLEED_PORTRAITS.has(layers.portrait) || undefined
              }
            : undefined,
        size:
          ([1, 2, 3] as const).find((n): n is CardSize => n === input.size) ??
          null
      };
      return {
        ...display,
        preview: id ? (
          <Definition templateId={id} card={display} preview />
        ) : undefined,
        onOpen: () =>
          setSelectionStack((prev) => [
            ...prev,
            { templateId: id, card: display }
          ])
      };
    };
    return {
      source,
      locale,
      terms,
      name,
      englishName,
      heroIcon,
      icon,
      chrome,
      card
    };
  }, [internals, source, locale, terms, index, titles, extraTitles]);
  const close = () => setSelectionStack([]);
  const back = () => setSelectionStack((prev) => prev.slice(0, -1));
  const isEncounterSelection =
    selection?.card.encounterKind === 'monster' ||
    selection?.card.encounterKind === 'encounter';
  return (
    <ClientContext.Provider value={internals}>
      <CatalogContext.Provider value={catalog}>
        {children}
        <Host open={!!selection}>
          {selection && (
            <Dialog labelledBy="card-detail-title" onClose={close}>
              <DialogCard size={isEncounterSelection ? 'lg' : 'md'}>
                <DialogBody>
                  <Definition
                    templateId={selection.templateId}
                    card={selection.card}
                    titleId="card-detail-title"
                  />
                </DialogBody>
                <DialogFooter>
                  {selectionStack.length > 1 && (
                    <Button variant="secondary" onClick={back}>
                      {terms.encounter.back}
                    </Button>
                  )}
                  <Button onClick={close}>{terms.card.close}</Button>
                </DialogFooter>
              </DialogCard>
            </Dialog>
          )}
        </Host>
      </CatalogContext.Provider>
    </ClientContext.Provider>
  );
}
