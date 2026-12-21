import {
  createContext,
  use,
  useCallback,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type ComponentType,
  type ReactNode
} from 'react';
import { Button } from '../Button';
import { Dialog, DialogBody, DialogCard } from '../Dialog';
import { catalogUrl } from '../catalog';
import { CloseIcon } from '../icons';
import type { SocketFxAttribute } from '../catalog';
import type { SocketFxSource } from './socket-fx/program';
import type { GameCard } from './Card';
import { CardDetail, SocketEffectDetail } from './CardDetail';
import { EncounterDetail } from './EncounterDetail';
import type { CardChromeKey, GameIconKey } from './catalog-keys';
import {
  createCardCatalogClient,
  defaultClient,
  getCardFx,
  getSocketFx,
  getResourceSnapshot,
  indexKey,
  internalsOf,
  loadEncounters,
  loadIndex,
  loadText,
  publishedCardSource,
  subscribeResource,
  type CardCatalogClient,
  type CardCatalogClientOptions,
  type CardCatalogFetch,
  type CardSource,
  type ClientInternals,
  type HeroIconVariant,
  type Snapshot
} from './catalog-store';
import { ChevronLeftIcon } from './game-icons';
import { canonicalHeroKey } from './hero-identity';
import {
  gameTerms,
  tagLabelOverrides,
  type GameLocale,
  type GameTerms
} from './terms';
import { cardTiers, enchantments, type CardSize } from './types';
import {
  resolvedSocketTooltip,
  socketEffectMeta,
  type SocketEffectMeta
} from './socket-effects';

export {
  createCardCatalogClient,
  publishedCardSource,
  type CardCatalogClient,
  type CardCatalogClientOptions,
  type CardCatalogFetch,
  type CardSource,
  type HeroIconVariant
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

function useResource<T>(
  internals: ClientInternals,
  key: string | null,
  load: () => Promise<T>
): Snapshot<T> {
  const subscribe = useCallback(
    (notify: () => void) => subscribeResource(internals, key, load, notify),
    [internals, key, load]
  );
  const getSnapshot = useCallback(
    () => getResourceSnapshot<T>(internals, key),
    [internals, key]
  );
  return useSyncExternalStore(subscribe, getSnapshot, getSnapshot);
}

function useIndex(internals: ClientInternals, source: CardSource | null) {
  const load = useCallback(
    () =>
      source
        ? loadIndex(internals.fetch, source)
        : Promise.reject(new Error('No card source')),
    [internals, source]
  );
  return useResource(internals, source && indexKey(source), load);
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
  const url = source && file ? catalogUrl(source.base, file) : null;
  const load = useCallback(
    () =>
      url
        ? loadText(internals.fetch, url)
        : Promise.reject(new Error('No Card Text')),
    [internals, url]
  );
  const text = useResource(internals, url, load);
  return {
    cards: text.data?.cards,
    socketEffects: text.data?.socketEffects,
    names: text.data?.names,
    tagLabels:
      language === locale
        ? { ...text.data?.tagLabels, ...tagLabelOverrides[locale] }
        : {},
    keywords: language === locale ? (text.data?.keywords ?? {}) : {},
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
  const url = source && file ? catalogUrl(source.base, file) : null;
  const load = useCallback(
    () =>
      url
        ? loadEncounters(internals.fetch, url)
        : Promise.reject(new Error('No Encounter Catalog')),
    [internals, url]
  );
  const result = useResource(internals, url, load);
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
  /** A card's art image URL by template ID; null when unavailable. */
  art: (templateId: string | null | undefined) => string | null;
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
  icon: (name: GameIconKey | (string & {}) | null | undefined) => string | null;
  /** An official normalized 2D card chrome URL (e.g. `frame-diamond-3`, `gem-damage`, `ammo-bar`); null when unavailable. */
  chrome: (
    name: CardChromeKey | (string & {}) | null | undefined
  ) => string | null;
  socketFx: (attribute: SocketFxAttribute) => SocketFxSource | null;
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

function DetailSkeleton({
  title,
  titleId,
  loadingLabel
}: {
  title: string;
  titleId?: string;
  loadingLabel: string;
}) {
  return (
    <div
      className="bpp-detail-skeleton"
      role="status"
      aria-live="polite"
      aria-busy="true"
    >
      <h2 id={titleId} className="bpp-tier-label">
        {title || loadingLabel}
      </h2>
      <div className="bpp-detail-skeleton-head" aria-hidden="true">
        <div className="bpp-skeleton-art" />
        <div className="bpp-detail-skeleton-copy">
          <div className="bpp-skeleton-line" data-width="medium" />
          <div className="bpp-skeleton-line" data-width="short" />
        </div>
      </div>
      <div className="bpp-skeleton-line" aria-hidden="true" />
      <div
        className="bpp-skeleton-line"
        data-width="medium"
        aria-hidden="true"
      />
      <span className="bpp-tier-label">{loadingLabel}</span>
    </div>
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
  const { cards, socketEffects, tagLabels, keywords, loading } = useCardText(
    internals,
    encounterDef ? null : source,
    locale
  );
  const cardDef = templateId ? cards?.[templateId.toLowerCase()] : undefined;
  const socketEffectDef = templateId
    ? socketEffects?.[templateId.toLowerCase()]
    : undefined;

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

  if (card.socketEffect) {
    return (
      <SocketEffectDetail
        card={card}
        definition={socketEffectDef}
        keywords={keywords}
        labels={terms.card}
        titleId={titleId}
        preview={preview}
      />
    );
  }

  const stillLoading = isEncounter
    ? encounterData.loading || loading
    : loading && !cardDef;
  if (!preview && stillLoading) {
    return (
      <DetailSkeleton
        title={card.name}
        titleId={titleId}
        loadingLabel={terms.loading}
      />
    );
  }

  return (
    <CardDetail
      card={card}
      definition={cardDef}
      tagLabels={tagLabels}
      keywords={keywords}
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
  const localeText = useCardText(
    internals,
    preloadLocaleText && locale === 'zh' ? source : null,
    locale
  );
  const titles = localeText.cards;
  const socketEffects = localeText.socketEffects;
  const extraTitles = localeText.names;
  const [selectionStack, setSelectionStack] = useState<Selection[]>([]);
  const selection = selectionStack.at(-1) ?? null;
  const terms = gameTerms[locale];
  const titleId = useId();
  const bodyRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (selection && bodyRef.current) bodyRef.current.scrollTop = 0;
  }, [selection]);

  // Split Asset/FX memo from Localized Text memo so WebGL FxFace handles stay stable when zhText arrives.
  const assets = useMemo(() => {
    const art = (id: string | null | undefined) => {
      if (!source || !id) return null;
      const file = index?.art.get(id.toLowerCase());
      return file ? catalogUrl(source.base, file) : null;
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
      return file ? catalogUrl(source.base, file) : null;
    };
    const icon = (iconName: GameIconKey | (string & {}) | null | undefined) => {
      if (!source || !iconName) return null;
      const file = index?.icons.get(iconName.trim().toLowerCase());
      return file ? catalogUrl(source.base, file) : null;
    };
    const chrome = (
      chromeName: CardChromeKey | (string & {}) | null | undefined
    ) => {
      if (!source || !chromeName) return null;
      const file = index?.cardChrome.get(chromeName.trim().toLowerCase());
      return file ? catalogUrl(source.base, file) : null;
    };
    const fx = (id: string, tiny: boolean, slots?: number) => {
      const file = index?.fx.get(id.toLowerCase());
      if (!source || !file) return undefined;
      return getCardFx(internals, source, file, tiny, slots);
    };
    const sockets = new Map<SocketFxAttribute, SocketFxSource>();
    const socketFx = (attribute: SocketFxAttribute) => {
      const file = index?.socketFx.get(attribute);
      if (!source || !file) return null;
      const cached = sockets.get(attribute);
      if (cached) return cached;
      const handle = getSocketFx(internals, source, file, attribute);
      sockets.set(attribute, handle);
      return handle;
    };
    const encounterLayers = (id: string) => {
      if (!source) return undefined;
      const layers = index?.encounterArt.get(id.toLowerCase());
      if (!layers) return undefined;
      return {
        background: catalogUrl(source.base, layers.background),
        portrait: catalogUrl(source.base, layers.portrait),
        ...(layers.fullBleed ? { fullBleed: true } : {})
      };
    };
    return {
      art,
      englishName,
      heroIcon,
      icon,
      chrome,
      fx,
      socketFx,
      encounterLayers
    };
  }, [internals, source, index]);

  const catalog = useMemo<Catalog>(() => {
    const name = (id: string) => {
      const key = id.toLowerCase();
      const fallbackSocket = socketEffectMeta(id, locale);
      const fallbackSocketTitle =
        locale === 'zh' &&
        (fallbackSocket?.attribute === 'heated' ||
          fallbackSocket?.attribute === 'chilled')
          ? fallbackSocket.title
          : undefined;
      return (
        fallbackSocketTitle ||
        socketEffects?.[key]?.title ||
        fallbackSocket?.title ||
        titles?.[key]?.title ||
        extraTitles?.[key] ||
        assets.englishName(id) ||
        null
      );
    };
    const card = (input: CardInput): GameCard => {
      const id = input.templateId;
      const tier = cardTiers.find((value) => value === input.tier) ?? null;
      const fallbackSocket = socketEffectMeta(id, locale);
      const catalogSocket = id ? socketEffects?.[id.toLowerCase()] : undefined;
      const catalogMetadata = catalogSocket?.socketEffect;
      const isSocketEffect = Boolean(
        fallbackSocket || catalogMetadata || input.type === 'SocketEffect'
      );
      const socketEffect = isSocketEffect
        ? (() => {
            const unknown = terms.socketEffects.unknown;
            const base =
              fallbackSocket ??
              ({
                kind: catalogMetadata?.kind ?? 'attribute',
                icon: catalogMetadata?.icon ?? 'gem',
                title:
                  input.name?.trim() ||
                  (id && assets.englishName(id)) ||
                  unknown.title,
                badge: unknown.badge,
                tooltip: unknown.tooltip
              } satisfies SocketEffectMeta);
            const title = catalogSocket?.title?.trim();
            const localizedAttributeTitle =
              locale === 'zh' &&
              (base.attribute === 'heated' || base.attribute === 'chilled')
                ? base.title
                : title;
            return {
              ...base,
              ...catalogMetadata,
              title: localizedAttributeTitle || base.title,
              tooltip:
                resolvedSocketTooltip(catalogSocket?.lines, tier) ??
                base.tooltip
            } satisfies SocketEffectMeta;
          })()
        : undefined;
      const enchant =
        enchantments.find((value) => value === input.enchant) ?? null;
      const layers = id ? assets.encounterLayers(id) : undefined;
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
          socketEffect?.title ||
          (id && name(id)) ||
          input.name ||
          (input.type === 'PvpEncounter'
            ? terms.pvp
            : (id?.slice(0, 8) ?? input.instanceId ?? '')),
        art: assets.art(id),
        fx:
          enchant && id
            ? assets.fx(id, enchant === 'Tiny', input.size ?? undefined)
            : undefined,
        tier,
        tierLabel: input.tier ? (tier ? terms.tiers[tier] : input.tier) : '',
        enchant,
        enchantLabel: enchant
          ? terms.enchantments[enchant]
          : (input.enchant ?? ''),
        isSkill: input.type === 'Skill' || undefined,
        encounterKind,
        encounterArt: layers,
        size:
          ([1, 2, 3] as const).find((n): n is CardSize => n === input.size) ??
          null,
        socketEffect
      };
      return {
        ...display,
        preview: id
          ? () => <Definition templateId={id} card={display} preview />
          : undefined,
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
      art: assets.art,
      name,
      englishName: assets.englishName,
      heroIcon: assets.heroIcon,
      icon: assets.icon,
      chrome: assets.chrome,
      socketFx: assets.socketFx,
      card
    };
  }, [source, locale, terms, assets, titles, extraTitles, socketEffects]);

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
            <Dialog labelledBy={titleId} onClose={close}>
              <DialogCard size={isEncounterSelection ? 'lg' : 'md'}>
                <div className="bpp-catalog-dialog-bar">
                  {selectionStack.length > 1 && (
                    <Button
                      variant="ghost"
                      size="sm"
                      icon={<ChevronLeftIcon size={14} />}
                      onClick={back}
                    >
                      {terms.encounter.back}
                    </Button>
                  )}
                  <Button
                    variant="ghost"
                    size="icon-sm"
                    className="bpp-catalog-dialog-close"
                    aria-label={terms.card.close}
                    icon={<CloseIcon />}
                    onClick={close}
                  />
                </div>
                <DialogBody ref={bodyRef}>
                  <Definition
                    key={`${selectionStack.length}:${selection.templateId ?? ''}`}
                    templateId={selection.templateId}
                    card={selection.card}
                    titleId={titleId}
                  />
                </DialogBody>
              </DialogCard>
            </Dialog>
          )}
        </Host>
      </CatalogContext.Provider>
    </ClientContext.Provider>
  );
}
