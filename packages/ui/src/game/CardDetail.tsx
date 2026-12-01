import { useSyncExternalStore } from 'react';
import { cx } from '../cx';
import { FxFace } from './enchantment-fx/Face';
import {
  CardArt,
  EnchantLabel,
  TierLabel,
  tierClass,
  type GameCard
} from './Card';
import { useOptionalCardCatalog } from './catalog';
import { CardText, type CardTextLine } from './CardText';
import { EncounterArt } from './EncounterTile';
import {
  enchantments,
  type CardSize,
  type CardTier,
  type Enchantment
} from './types';

const DEFINITION_SIZES: Record<string, CardSize> = {
  Small: 1,
  Medium: 2,
  Large: 3
};

const SIZE_NAMES: Record<CardSize, string> = {
  1: 'Small',
  2: 'Medium',
  3: 'Large'
};

// One choice for every card detail and preview on the page, remembered across visits.
const ALL_ENCHANTMENTS = 'bpp.card-detail.all-enchantments';
const subscribers = new Set<() => void>();
let showAll: boolean | undefined;
function allEnchantments() {
  if (showAll === undefined)
    try {
      showAll = localStorage.getItem(ALL_ENCHANTMENTS) === '1';
    } catch {
      showAll = false;
    }
  return showAll;
}
function setAllEnchantments(next: boolean) {
  showAll = next;
  try {
    localStorage.setItem(ALL_ENCHANTMENTS, next ? '1' : '0');
  } catch {
    // Storage can be unavailable; the choice still holds for this page.
  }
  for (const notify of subscribers) notify();
}
function subscribe(notify: () => void) {
  subscribers.add(notify);
  return () => {
    subscribers.delete(notify);
  };
}
const noopSubscribe = () => () => {};
const alwaysFalse = () => false;

function Tags({ tags }: { tags: (string | false | undefined)[] }) {
  const shown = tags.filter(Boolean);
  return (
    shown.length > 0 && (
      <ul className="bpp-detail-tags">
        {shown.map((tag) => (
          <li key={String(tag)}>{tag}</li>
        ))}
      </ul>
    )
  );
}

export type CardDefinition = {
  title: string | null;
  type?: string;
  size: string;
  heroes?: string[];
  tags: string[];
  startingTier: CardTier;
  attributes: Partial<
    Record<
      CardTier,
      {
        CooldownMax?: number;
        AmmoMax?: number;
        [key: string]: number | undefined;
      }
    >
  >;
  lines: CardTextLine[];
  enchantments: Record<string, { tags: string[]; lines: CardTextLine[] }>;
};

export type CardDetailLabels = {
  sizes: Record<string, string>;
  enchantments: string;
  /** The switch between the card's own enchantment and every enchantment it can take. */
  allEnchantments: string;
  cooldown: string;
  ammo: string;
  seconds: string;
  unavailable: string;
};

export function CardDetail({
  card,
  definition,
  labels,
  tagLabels,
  enchantLabels,
  tierLabels,
  titleId,
  preview = false,
  showAllEnchantments,
  onShowAllEnchantmentsChange,
  className
}: {
  card: GameCard;
  definition?: CardDefinition;
  labels: CardDetailLabels;
  tagLabels: Record<string, string>;
  enchantLabels: Record<Enchantment, string>;
  tierLabels: Record<string, string>;
  titleId?: string;
  /** A hover preview is read-only: it follows the enchantment switch but does not show it. */
  preview?: boolean;
  /** Controlled state for showing every enchantment; bypasses shared localStorage when provided. */
  showAllEnchantments?: boolean;
  /** Called when the user toggles the "all enchantments" switch in controlled mode. */
  onShowAllEnchantmentsChange?: (next: boolean) => void;
  className?: string;
}) {
  const catalog = useOptionalCardCatalog();
  const cooldownIcon = catalog?.icon('cooldown') ?? null;
  const ammoIcon = catalog?.icon('ammo') ?? null;
  const controlled = showAllEnchantments !== undefined;
  const storedAll = useSyncExternalStore(
    controlled ? noopSubscribe : subscribe,
    controlled ? alwaysFalse : allEnchantments,
    alwaysFalse
  );
  const all = controlled ? showAllEnchantments : storedAll;
  const setAll = (next: boolean) => {
    if (controlled) {
      onShowAllEnchantmentsChange?.(next);
    } else {
      setAllEnchantments(next);
    }
  };
  const localizedTags = (tags: string[]) =>
    tags.map((tag) => tagLabels[tag]).filter(Boolean);
  const attrs = card.tier ? definition?.attributes[card.tier] : undefined;
  const qualities = Object.keys(definition?.attributes ?? {});
  const lines = (effects: CardTextLine[]) =>
    effects.map((line) => (
      <div key={line.id}>
        {line.tiers.length < qualities.length && (
          <span className="bpp-tier-label">
            {line.tiers.map((t) => tierLabels[t] ?? t).join(' · ')}
          </span>
        )}
        <CardText
          line={line}
          tier={card.tier}
          unavailable={labels.unavailable}
        />
      </div>
    ));
  const effects = Object.entries(definition?.enchantments ?? {});
  const current = effects.filter(([name]) => name === card.enchant);
  const entries = all
    ? [...current, ...effects.filter(([name]) => name !== card.enchant)]
    : current;
  const templateSize = DEFINITION_SIZES[definition?.size ?? ''];
  const effectiveSize: CardSize | undefined =
    card.size ??
    (templateSize
      ? card.enchant === 'Tiny' && templateSize > 1
        ? ((templateSize - 1) as CardSize)
        : templateSize
      : undefined);
  const sizeName = effectiveSize ? SIZE_NAMES[effectiveSize] : definition?.size;
  const isSkill = card.isSkill || definition?.type === 'Skill';
  return (
    <article className={cx('bpp-card-detail', className)}>
      <header className="bpp-detail-head">
        {card.encounterKind ? (
          <EncounterArt encounter={card} />
        ) : (
          card.art && (
            <div
              className={`bpp-detail-art ${tierClass(card.tier)}`}
              data-size={isSkill ? undefined : effectiveSize}
              data-skill={isSkill || undefined}
            >
              <CardArt src={card.art} alt="" fallback="" />
              {card.fx && card.enchant && (
                <FxFace source={card.fx} enchant={card.enchant} />
              )}
            </div>
          )
        )}
        <div>
          <h2 id={titleId}>{definition?.title ?? card.name}</h2>
          {/* The art's frame shows the tier; its word stays for screen readers. */}
          <TierLabel label={card.tierLabel} />
          {!isSkill && (
            <Tags
              tags={[
                definition && sizeName && (labels.sizes[sizeName] ?? sizeName),
                ...localizedTags(definition?.tags ?? [])
              ]}
            />
          )}
          {(attrs?.CooldownMax != null || attrs?.AmmoMax != null) && (
            <p className="bpp-detail-stats">
              {attrs?.CooldownMax != null && (
                <span className="bpp-detail-stat">
                  {cooldownIcon && (
                    <img
                      className="bpp-inline-icon"
                      src={cooldownIcon}
                      alt=""
                      aria-hidden="true"
                      decoding="async"
                    />
                  )}
                  {labels.cooldown}{' '}
                  {Number((attrs.CooldownMax / 1000).toFixed(2))}
                  {labels.seconds}
                </span>
              )}
              {attrs?.AmmoMax != null && (
                <span className="bpp-detail-stat">
                  {ammoIcon && (
                    <img
                      className="bpp-inline-icon"
                      src={ammoIcon}
                      alt=""
                      aria-hidden="true"
                      decoding="async"
                    />
                  )}
                  {labels.ammo} {attrs.AmmoMax}
                </span>
              )}
            </p>
          )}
        </div>
        <EnchantLabel enchant={card.enchant} label={card.enchantLabel} />
      </header>
      {definition ? (
        lines(definition.lines)
      ) : (
        <p className="bpp-card-unavailable">{labels.unavailable}</p>
      )}
      {effects.length > 0 && (entries.length > 0 || !preview) && (
        <section className="bpp-detail-enchants">
          <div className="bpp-detail-section-head">
            <h3>{labels.enchantments}</h3>
            {!preview && (
              <label className="bpp-detail-toggle">
                <input
                  type="checkbox"
                  checked={all}
                  onChange={(event) => setAll(event.target.checked)}
                />
                {labels.allEnchantments}
              </label>
            )}
          </div>
          {entries.map(([name, effect]) => {
            const enchant = enchantments.find((e) => e === name) ?? null;
            const tags = localizedTags(
              name === 'Obsidian'
                ? effect.tags.filter((tag) => tag !== 'Weapon')
                : effect.tags
            );
            return (
              <section
                key={name}
                className="bpp-detail-enchant"
                data-current={name === card.enchant}
              >
                <h4>
                  <EnchantLabel
                    enchant={enchant}
                    label={enchant ? enchantLabels[enchant] : name}
                  />
                </h4>
                <Tags tags={tags} />
                {lines(effect.lines)}
              </section>
            );
          })}
        </section>
      )}
    </article>
  );
}
