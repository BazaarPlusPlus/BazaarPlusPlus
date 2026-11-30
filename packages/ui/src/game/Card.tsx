import {
  useLayoutEffect,
  useRef,
  useState,
  type FocusEvent,
  type PointerEvent,
  type ReactNode
} from 'react';
import type {
  CardFrameMode,
  CardSize,
  CardStats,
  CardTier,
  Enchantment,
  EncounterArtLayers
} from './types';

import type { CardFx } from './enchantment-fx/program';
import { FxFace } from './enchantment-fx/Face';
import { useOptionalCardCatalog } from './catalog';
import { DiffNewIcon, DiffUpgradeIcon } from './game-icons';
import { gameTerms } from './terms';

const ENCHANT_ICON: Partial<Record<Enchantment, string>> = {
  Deadly: 'crit',
  Fiery: 'burn',
  Golden: 'coins',
  Heavy: 'slow',
  Icy: 'freeze',
  Mossy: 'regen',
  Obsidian: 'damage',
  Restorative: 'heal',
  Shielded: 'shield',
  Shiny: 'multicast',
  Toxic: 'poison',
  Turbo: 'haste'
};

export type GameCard = {
  fx?: CardFx;
  name: string;
  art: string | null;
  tier: CardTier | null;
  tierLabel: string;
  enchant: Enchantment | null;
  enchantLabel: string;
  /** Skills use round artwork in the detail even while Card Text is loading. */
  isSkill?: boolean;
  encounterKind?: 'encounter' | 'monster' | 'pvp';
  encounterArt?: EncounterArtLayers;
  /** Board width in slots; the square art stretches to 1:2, 2:2 or 3:2 as in the game. */
  size?: CardSize | null;
  onOpen?: () => void;
  /** Shown near the tile on mouse hover or keyboard focus. */
  preview?: ReactNode;
  change?: 'new' | 'tier-up' | null;
  /** Optional numeric card-face stats: attribute gems, multicast, and ammo. */
  stats?: CardStats;
};

type PreviewPlacement = 'beside' | 'vertical';

function Preview({
  anchor,
  placement,
  children
}: {
  anchor: HTMLElement;
  placement: PreviewPlacement;
  children: ReactNode;
}) {
  const ref = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const panel = ref.current;
    if (!panel) return;
    const row = anchor.closest('.bpp-skill-strip, .bpp-day-summary-diffs');
    panel.showPopover();
    const place = () => {
      const gap = 8;
      const box = anchor.getBoundingClientRect();
      const { offsetWidth: width, offsetHeight: height } = panel;
      if (placement === 'vertical') {
        const bounds = row?.getBoundingClientRect() ?? box;
        const belowTop = Math.max(gap, bounds.bottom + gap);
        const aboveBottom = Math.min(innerHeight - gap, bounds.top - gap);
        const belowSpace = innerHeight - gap - belowTop;
        const aboveSpace = aboveBottom - gap;
        const fullHeight = panel.scrollHeight + height - panel.clientHeight;
        const below = belowSpace >= fullHeight || belowSpace >= aboveSpace;
        panel.style.maxHeight = `${Math.max(0, below ? belowSpace : aboveSpace)}px`;
        panel.style.left = `${Math.max(gap, Math.min(box.left, innerWidth - width - gap))}px`;
        panel.style.top = `${below ? belowTop : aboveBottom - panel.offsetHeight}px`;
        return;
      }
      const left =
        box.right + gap + width <= innerWidth
          ? box.right + gap
          : Math.max(gap, box.left - gap - width);
      const top = Math.max(gap, Math.min(box.top, innerHeight - height - gap));
      panel.style.left = `${left}px`;
      panel.style.top = `${top}px`;
    };
    place();
    // The definition may arrive after the panel opens.
    const sizes = new ResizeObserver(place);
    sizes.observe(panel);
    addEventListener('scroll', place, true);
    addEventListener('resize', place);
    return () => {
      sizes.disconnect();
      removeEventListener('scroll', place, true);
      removeEventListener('resize', place);
      if (panel.matches(':popover-open')) panel.hidePopover();
    };
  }, [anchor, placement]);
  return (
    <div ref={ref} popover="manual" aria-hidden className="bpp-card-preview">
      {children}
    </div>
  );
}

export function usePreview(
  preview: ReactNode | undefined,
  placement: PreviewPlacement = 'beside'
) {
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);
  if (!preview) return { hover: {}, panel: null };
  const handlers = {
    onPointerEnter: (event: PointerEvent<HTMLElement>) => {
      if (event.pointerType === 'mouse') setAnchor(event.currentTarget);
    },
    onPointerLeave: () => setAnchor(null),
    onFocus: (event: FocusEvent<HTMLElement>) => {
      if (event.currentTarget.matches(':focus-visible'))
        setAnchor(event.currentTarget);
    },
    onBlur: () => setAnchor(null)
  };
  return {
    hover: handlers,
    panel: anchor && (
      <Preview anchor={anchor} placement={placement}>
        {preview}
      </Preview>
    )
  };
}

export function CardArt({
  src,
  alt,
  fallback
}: {
  src: string | null;
  alt: string;
  fallback: ReactNode;
}) {
  const [failed, setFailed] = useState<string | null>(null);
  if (!src || src === failed)
    return fallback ? (
      <span className="bpp-card-fallback">{fallback}</span>
    ) : null;
  return (
    <img
      className="bpp-card-art"
      src={src}
      alt={alt}
      decoding="async"
      loading="lazy"
      onError={() => setFailed(src)}
    />
  );
}

export function EnchantLabel({
  enchant,
  label
}: {
  enchant: Enchantment | null;
  label: string;
}) {
  const catalog = useOptionalCardCatalog();
  const iconKey = enchant ? ENCHANT_ICON[enchant] : undefined;
  const iconSrc = iconKey ? (catalog?.icon(iconKey) ?? null) : null;
  return (
    label && (
      <span
        className={`bpp-enchant ${enchantClass(enchant)}`}
        data-has-icon={iconSrc ? 'true' : undefined}
      >
        {iconSrc && (
          <img
            className="bpp-enchant-icon"
            src={iconSrc}
            alt=""
            aria-hidden="true"
            decoding="async"
          />
        )}
        {label}
      </span>
    )
  );
}

export function TierLabel({ label }: { label: string }) {
  return label && <span className="bpp-tier-label">{label}</span>;
}

function enchantClass(enchant: Enchantment | null) {
  return enchant ? `bpp-enchant-${enchant.toLowerCase()}` : '';
}

export function tierClass(tier: CardTier | null | undefined) {
  return tier ? `bpp-tier-${tier.toLowerCase()}` : '';
}

/** The tile's name; a tile with a hover preview shows no native tooltip over it. */
function tileName(parts: string[], card: GameCard, title?: string) {
  const text = parts.filter(Boolean).join(' · ');
  return card.preview ? { 'aria-label': text } : { title: title ?? text };
}

function describeCardStats(
  stats: CardStats | undefined,
  locale: 'en' | 'zh'
): string | undefined {
  if (!stats) return undefined;
  const labels = gameTerms[locale].stats;
  const parts: string[] = [];
  for (const gem of stats.gems ?? []) {
    parts.push(`${labels[gem.kind]} ${gem.value}`);
  }
  if (stats.multicast && stats.multicast > 1) {
    parts.push(`${labels.multicast} ×${stats.multicast}`);
  }
  if (stats.ammo && stats.ammo.max > 0) {
    parts.push(`${labels.ammo} ${stats.ammo.current}/${stats.ammo.max}`);
  }
  return parts.length ? parts.join(locale === 'zh' ? '、' : ', ') : undefined;
}

function CardStatsOverlay({ stats }: { stats: CardStats }) {
  const catalog = useOptionalCardCatalog();
  const gems = stats.gems ?? [];
  const multicast =
    stats.multicast && stats.multicast > 1 ? stats.multicast : null;
  const ammo = stats.ammo && stats.ammo.max > 0 ? stats.ammo : null;
  if (!gems.length && !multicast && !ammo) return null;

  const multicastPlate = catalog?.chrome('multicast-plate') ?? null;
  const ammoBar = catalog?.chrome('ammo-bar') ?? null;
  const pipGlow = catalog?.chrome('ammo-pip-glow') ?? null;
  const pipEmpty = catalog?.chrome('ammo-pip-empty') ?? null;

  return (
    <span className="bpp-card-stats" aria-hidden="true">
      {(gems.length > 0 || multicast !== null) && (
        <span className="bpp-card-stats-top">
          {gems.length > 0 && (
            <span className="bpp-card-gems" data-count={gems.length}>
              {gems.map((gem) => {
                const texture = catalog?.chrome(`gem-${gem.kind}`) ?? null;
                return (
                  <span
                    key={gem.kind}
                    className="bpp-card-gem"
                    data-gem={gem.kind}
                    data-textured={texture ? 'true' : undefined}
                    style={
                      texture
                        ? { backgroundImage: `url(${texture})` }
                        : undefined
                    }
                  >
                    {gem.value}
                  </span>
                );
              })}
            </span>
          )}
          {multicast !== null && (
            <span
              className="bpp-card-multicast"
              data-textured={multicastPlate ? 'true' : undefined}
            >
              {multicastPlate && (
                <img
                  className="bpp-card-multicast-bg"
                  src={multicastPlate}
                  alt=""
                  decoding="async"
                />
              )}
              <span className="bpp-card-multicast-label">×{multicast}</span>
            </span>
          )}
        </span>
      )}
      {ammo && (
        <span
          className="bpp-card-ammo"
          data-textured={ammoBar ? 'true' : undefined}
          style={ammoBar ? { borderImageSource: `url(${ammoBar})` } : undefined}
        >
          {Array.from({ length: ammo.max }, (_, index) => {
            const loaded = index < ammo.current;
            const pipSrc = loaded ? pipGlow : pipEmpty;
            return pipSrc ? (
              <img
                key={index}
                className="bpp-card-ammo-pip"
                src={pipSrc}
                alt=""
                decoding="async"
              />
            ) : (
              <span
                key={index}
                className="bpp-card-ammo-pip"
                data-loaded={loaded ? 'true' : undefined}
              />
            );
          })}
        </span>
      )}
    </span>
  );
}

export function CardTile({
  card,
  title,
  nameLayout,
  compact = false,
  frame = 'auto'
}: {
  card: GameCard;
  title?: string;
  nameLayout?: 'below' | 'beside';
  compact?: boolean;
  frame?: CardFrameMode;
}) {
  const Element = card.onOpen ? 'button' : 'span';
  const catalog = useOptionalCardCatalog();
  const { hover, panel } = usePreview(card.preview);
  const compactBeside = compact && nameLayout === 'beside';
  const [failedFrame, setFailedFrame] = useState<string | null>(null);
  const frameUrl =
    frame !== 'css' && !nameLayout && card.tier && card.size
      ? (catalog?.chrome(`frame-${card.tier.toLowerCase()}-${card.size}`) ??
        null)
      : null;
  const nativeFrame = frameUrl && frameUrl !== failedFrame ? frameUrl : null;
  const statsDescription = describeCardStats(
    card.stats,
    catalog?.locale ?? 'en'
  );
  const enchantment = (
    <EnchantLabel enchant={card.enchant} label={card.enchantLabel} />
  );
  return (
    <>
      <Element
        {...hover}
        type={card.onOpen ? 'button' : undefined}
        onClick={card.onOpen}
        data-size={card.size ?? undefined}
        data-name-layout={nameLayout}
        data-compact={compactBeside || undefined}
        data-frame={nativeFrame ? 'native' : undefined}
        className={`bpp-card ${tierClass(card.tier)}`}
        aria-description={statsDescription}
        {...tileName(
          [card.name, card.tierLabel, card.enchantLabel],
          card,
          title
        )}
      >
        <span className="bpp-card-face">
          <CardArt
            src={card.art}
            alt={nameLayout ? '' : card.name}
            fallback={nameLayout ? '' : card.name}
          />
          {card.fx && card.enchant && (
            <FxFace
              source={card.fx}
              enchant={card.enchant}
              still={compactBeside}
            />
          )}
        </span>
        {nativeFrame && (
          <img
            className="bpp-card-frame"
            src={nativeFrame}
            alt=""
            aria-hidden="true"
            decoding="async"
            onError={() => setFailedFrame(nativeFrame)}
          />
        )}
        {card.stats && <CardStatsOverlay stats={card.stats} />}
        {nameLayout && (
          <span className="bpp-card-name">
            {card.name}
            {compactBeside && enchantment}
          </span>
        )}
        <TierLabel label={card.tierLabel} />
        {!compactBeside && enchantment}
        {card.change && (
          <span
            aria-hidden="true"
            className="bpp-card-change"
            data-change={card.change}
          >
            {card.change === 'new' ? (
              <DiffNewIcon size={12} />
            ) : (
              <DiffUpgradeIcon size={12} />
            )}
          </span>
        )}
      </Element>
      {panel}
    </>
  );
}

/** Skills retain their round, tiered illustration with or without a visible name. */
export function SkillTile({
  card,
  title,
  showName = false,
  frame = 'auto'
}: {
  card: GameCard;
  title?: string;
  showName?: boolean;
  frame?: CardFrameMode;
}) {
  const Element = card.onOpen ? 'button' : 'span';
  const catalog = useOptionalCardCatalog();
  const { hover, panel } = usePreview(card.preview, 'vertical');
  const [failedFrame, setFailedFrame] = useState<string | null>(null);
  const frameUrl =
    frame !== 'css' && card.tier
      ? (catalog?.chrome(`frame-${card.tier.toLowerCase()}-skill`) ?? null)
      : null;
  const nativeFrame = frameUrl && frameUrl !== failedFrame ? frameUrl : null;
  const tileClass = `bpp-skill-tile ${tierClass(card.tier)}`;
  const art = (
    <>
      <CardArt
        src={card.art}
        alt={showName ? '' : card.name}
        fallback={card.name}
      />
      {nativeFrame && (
        <img
          className="bpp-skill-frame"
          src={nativeFrame}
          alt=""
          aria-hidden="true"
          decoding="async"
          onError={() => setFailedFrame(nativeFrame)}
        />
      )}
    </>
  );
  return (
    <>
      <Element
        {...hover}
        type={card.onOpen ? 'button' : undefined}
        onClick={card.onOpen}
        data-frame={!showName && nativeFrame ? 'native' : undefined}
        className={showName ? 'bpp-skill-entry' : tileClass}
        {...tileName([card.name, card.tierLabel], card, title)}
      >
        {showName ? (
          <>
            <span
              aria-hidden="true"
              data-frame={nativeFrame ? 'native' : undefined}
              className={tileClass}
            >
              {art}
            </span>
            <span className="bpp-skill-name">{card.name}</span>
          </>
        ) : (
          art
        )}
        <TierLabel label={card.tierLabel} />
      </Element>
      {panel}
    </>
  );
}

export function CardChip({
  card,
  title,
  placeholder = false
}: {
  card: GameCard;
  title: string;
  placeholder?: boolean;
}) {
  const Element = card.onOpen ? 'button' : 'span';
  return (
    <Element
      type={card.onOpen ? 'button' : undefined}
      onClick={card.onOpen}
      className={`bpp-card-chip ${tierClass(card.tier)}`}
      title={title}
    >
      {(card.art || placeholder) && (
        <span className="bpp-card-chip-art" data-size={card.size ?? undefined}>
          <CardArt src={card.art} alt="" fallback="" />
          {card.fx && card.enchant && (
            <FxFace source={card.fx} enchant={card.enchant} still />
          )}
        </span>
      )}
      <span>{card.name}</span>
      <TierLabel label={card.tierLabel} />
      <EnchantLabel enchant={card.enchant} label={card.enchantLabel} />
    </Element>
  );
}
