import {
  useLayoutEffect,
  useRef,
  useState,
  type FocusEvent,
  type PointerEvent,
  type ReactNode
} from 'react';
import type {
  CardSize,
  CardTier,
  Enchantment,
  EncounterArtLayers
} from './types';

import type { CardFx } from './enchantment-fx/program';
import { FxFace } from './enchantment-fx/Face';
import { useOptionalCardCatalog } from './catalog';
import { DiffNewIcon, DiffUpgradeIcon } from './game-icons';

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

export function CardTile({
  card,
  title,
  nameLayout,
  compact = false
}: {
  card: GameCard;
  title?: string;
  nameLayout?: 'below' | 'beside';
  compact?: boolean;
}) {
  const Element = card.onOpen ? 'button' : 'span';
  const { hover, panel } = usePreview(card.preview);
  const compactBeside = compact && nameLayout === 'beside';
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
        className={`bpp-card ${tierClass(card.tier)}`}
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
  showName = false
}: {
  card: GameCard;
  title?: string;
  showName?: boolean;
}) {
  const Element = card.onOpen ? 'button' : 'span';
  const { hover, panel } = usePreview(card.preview, 'vertical');
  const frame = `bpp-skill-tile ${tierClass(card.tier)}`;
  const art = (
    <CardArt
      src={card.art}
      alt={showName ? '' : card.name}
      fallback={card.name}
    />
  );
  return (
    <>
      <Element
        {...hover}
        type={card.onOpen ? 'button' : undefined}
        onClick={card.onOpen}
        className={showName ? 'bpp-skill-entry' : frame}
        {...tileName([card.name, card.tierLabel], card, title)}
      >
        {showName ? (
          <>
            <span aria-hidden="true" className={frame}>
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
