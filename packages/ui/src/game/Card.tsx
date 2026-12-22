import { useState, type ReactNode } from 'react';
import { cx } from '../cx';
import { CardStatsOverlay, describeCardStats } from './CardStats';
import { usePreview, type PreviewContent } from './HoverPreview';
import { useOptionalCardCatalog } from './catalog';
import type { GameIconKey } from './catalog-keys';
import type { SocketFxAttribute } from '../catalog';
import { SocketFace } from './socket-fx/Face';
import { FxFace } from './enchantment-fx/Face';
import type { CardFx } from './enchantment-fx/program';
import { DiffNewIcon, DiffUpgradeIcon } from './game-icons';
import type {
  CardFrameMode,
  CardSize,
  CardStats,
  CardTier,
  Enchantment,
  EncounterArtLayers
} from './types';
import type { SocketEffectMeta } from './socket-effects';

export { usePreview };

const ENCHANT_ICON: Partial<Record<Enchantment, GameIconKey>> = {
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
  /** Undefined inherits covered board sockets. Null disables socket overlays. */
  socketFx?: SocketFxAttribute | readonly SocketFxAttribute[] | null;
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
  /** Shown near the tile on mouse hover or keyboard focus. Pass a factory to defer rendering. */
  preview?: PreviewContent;
  change?: 'new' | 'tier-up' | null;
  /** Optional numeric card-face stats: attribute gems, multicast, and ammo. */
  stats?: CardStats;
  /** Optional deterministic FX clock used by visual comparison harnesses. */
  fxTime?: number;
  socketEffect?: SocketEffectMeta;
};

function socketEffectFallbackGlyph(effect: SocketEffectMeta): string | null {
  if (effect.kind === 'musicNote') {
    const glyphs: Partial<
      Record<NonNullable<SocketEffectMeta['tag']>, string>
    > = {
      Weapon: '⚔',
      Burn: '♨',
      Slow: '◷',
      Shield: '🛡',
      Heal: '✚',
      Haste: '⚡',
      Tempo: '↯'
    };
    return (effect.tag && glyphs[effect.tag]) ?? '✦';
  }
  if (effect.attribute === 'heated') return '♨';
  if (effect.attribute === 'chilled') return '❄';
  return '✦';
}

/** Uses the catalog's official attribute icon and keeps a readable text fallback. */
export function SocketEffectIcon({
  effect,
  className
}: {
  effect: SocketEffectMeta;
  className?: string;
}) {
  const catalog = useOptionalCardCatalog();
  const src = catalog?.icon(effect.icon) ?? null;
  const [failedSrc, setFailedSrc] = useState<string | null>(null);
  const usableSrc = src && src !== failedSrc ? src : null;
  return usableSrc ? (
    <img
      className={cx('bpp-socket-effect-icon-image', className)}
      src={usableSrc}
      alt=""
      aria-hidden="true"
      decoding="async"
      onError={() => setFailedSrc(usableSrc)}
    />
  ) : socketEffectFallbackGlyph(effect) ? (
    <span
      className={cx('bpp-socket-effect-icon-fallback', className)}
      aria-hidden="true"
    >
      {socketEffectFallbackGlyph(effect)}
    </span>
  ) : null;
}

export function SocketEffectBadge({ card }: { card: GameCard }) {
  const effect = card.socketEffect;
  const fallbackPreview = effect
    ? () => (
        <div className="bpp-card-detail bpp-socket-effect-detail">
          <strong>{effect.title}</strong>
          <span className="bpp-tier-label">{effect.badge}</span>
          <p className="bpp-card-detail-text">{effect.tooltip}</p>
        </div>
      )
    : undefined;
  const { hover, panel } = usePreview(
    effect ? (card.preview ?? fallbackPreview) : undefined,
    'vertical'
  );
  if (!effect) return null;
  const content = (
    <>
      <span className="bpp-socket-effect-icon">
        <SocketEffectIcon effect={effect} />
      </span>
      {effect.kind === 'musicNote' && (
        <span className="bpp-socket-effect-note" aria-hidden="true">
          ♪ {effect.musicNote}
        </span>
      )}
      {effect.kind === 'attribute' && (
        <span className="bpp-socket-effect-name">{effect.title}</span>
      )}
    </>
  );
  return (
    <>
      {card.onOpen ? (
        <button
          {...hover}
          type="button"
          className="bpp-socket-effect"
          data-kind={effect.kind}
          data-tag={effect.tag?.toLowerCase()}
          data-attribute={effect.attribute}
          aria-label={effect.title}
          onClick={card.onOpen}
        >
          {content}
        </button>
      ) : (
        <span
          {...hover}
          // oxlint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- Static badges still expose their hover preview to keyboard users.
          tabIndex={0}
          role="group"
          className="bpp-socket-effect"
          data-kind={effect.kind}
          data-tag={effect.tag?.toLowerCase()}
          data-attribute={effect.attribute}
          aria-label={effect.title}
        >
          {content}
        </span>
      )}
      {panel}
    </>
  );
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

export function CardSocketFx({
  card,
  attributes,
  board = false,
  still = false
}: {
  card: GameCard;
  attributes: NonNullable<GameCard['socketFx']>;
  board?: boolean;
  still?: boolean;
}) {
  const catalog = useOptionalCardCatalog();
  if (!catalog || card.isSkill) return null;
  const effects = typeof attributes === 'string' ? [attributes] : attributes;
  const layers = [...new Set(effects)].map((attribute) => {
    const source = catalog.socketFx(attribute);
    return (
      source && (
        <SocketFace
          key={attribute}
          source={source}
          size={card.size ?? 2}
          fixedTime={card.fxTime}
          still={still}
        />
      )
    );
  });
  if (!layers.some(Boolean)) return null;
  return board ? (
    <span className="bpp-board-card-fx" aria-hidden="true">
      {layers}
    </span>
  ) : (
    layers
  );
}

export function CardTile({
  card,
  title,
  nameLayout,
  compact = false,
  frame = 'auto',
  className
}: {
  card: GameCard;
  title?: string;
  nameLayout?: 'below' | 'beside';
  compact?: boolean;
  frame?: CardFrameMode;
  className?: string;
}) {
  const interactive = Boolean(card.onOpen);
  const Element = interactive ? 'button' : 'span';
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
  const chromeMode: 'native' | 'flat' = nativeFrame ? 'native' : 'flat';
  const statsDescription = describeCardStats(
    card.stats,
    catalog?.locale ?? 'en'
  );
  const hiddenLabel = interactive
    ? card.tierLabel
    : [card.tierLabel, statsDescription].filter(Boolean).join(' · ');
  const enchantment = (
    <EnchantLabel enchant={card.enchant} label={card.enchantLabel} />
  );
  return (
    <>
      <Element
        {...hover}
        type={interactive ? 'button' : undefined}
        onClick={card.onOpen}
        data-size={card.size ?? undefined}
        data-name-layout={nameLayout}
        data-compact={compactBeside || undefined}
        data-frame={nativeFrame ? 'native' : undefined}
        className={cx('bpp-card', tierClass(card.tier), className)}
        aria-description={interactive ? statsDescription : undefined}
        {...tileName(
          [card.name, card.tierLabel, card.enchantLabel],
          card,
          title
        )}
      >
        {card.socketFx && (
          <CardSocketFx
            card={card}
            attributes={card.socketFx}
            still={compactBeside}
          />
        )}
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
              fixedTime={card.fxTime}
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
            loading="lazy"
            onError={() => setFailedFrame(nativeFrame)}
          />
        )}
        {card.stats && (
          <CardStatsOverlay stats={card.stats} mode={chromeMode} />
        )}
        {nameLayout && (
          <span className="bpp-card-name">
            {nameLayout === 'below' ? (
              <span className="bpp-card-name-text">{card.name}</span>
            ) : (
              card.name
            )}
            {compactBeside && enchantment}
          </span>
        )}
        <TierLabel label={hiddenLabel} />
        {!compactBeside && enchantment}
        {card.change && (
          <span
            aria-hidden="true"
            className="bpp-card-change"
            data-change={card.change}
            title={
              card.change === 'new'
                ? catalog?.terms.replay.added
                : catalog?.terms.replay.upgraded
            }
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
  frame = 'auto',
  className
}: {
  card: GameCard;
  title?: string;
  showName?: boolean;
  frame?: CardFrameMode;
  className?: string;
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
  const tileClass = cx('bpp-skill-tile', tierClass(card.tier));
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
          loading="lazy"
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
        className={cx(showName ? 'bpp-skill-entry' : tileClass, className)}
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
  placeholder = false,
  className
}: {
  card: GameCard;
  title: string;
  placeholder?: boolean;
  className?: string;
}) {
  const Element = card.onOpen ? 'button' : 'span';
  const { hover, panel } = usePreview(card.preview);
  return (
    <>
      <Element
        {...hover}
        type={card.onOpen ? 'button' : undefined}
        onClick={card.onOpen}
        className={cx('bpp-card-chip', tierClass(card.tier), className)}
        {...(card.preview ? { 'aria-label': title } : { title })}
      >
        {(card.art || placeholder) && (
          <span
            className="bpp-card-chip-art"
            data-size={card.isSkill ? undefined : (card.size ?? undefined)}
            data-skill={card.isSkill || undefined}
          >
            <CardArt src={card.art} alt="" fallback="" />
            {card.fx && card.enchant && (
              <FxFace
                source={card.fx}
                enchant={card.enchant}
                fixedTime={card.fxTime}
                still
              />
            )}
          </span>
        )}
        <span>{card.name}</span>
        <TierLabel label={card.tierLabel} />
        <EnchantLabel enchant={card.enchant} label={card.enchantLabel} />
      </Element>
      {panel}
    </>
  );
}
