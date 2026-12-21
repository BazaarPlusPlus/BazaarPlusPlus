import { Fragment, useSyncExternalStore } from 'react';
import { cx } from '../cx';
import {
  CardArt,
  EnchantLabel,
  SocketEffectIcon,
  TierLabel,
  tierClass,
  type GameCard
} from './Card';
import { CardText, type CardTextLine } from './CardText';
import { EncounterArt } from './EncounterTile';
import { useOptionalCardCatalog } from './catalog';
import type { CardKeywordInfo } from './catalog-store';
import {
  hasResolvedSocketLines,
  type SocketEffectMeta
} from './socket-effects';
import { FxFace } from './enchantment-fx/Face';
import { tagLabelOverrides } from './terms';
import {
  cardTiers,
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

type TierAttributeEntry = {
  tier: CardTier;
  value: number;
};

function TierStatValues({
  entries,
  activeTier,
  prefix = '',
  suffix = ''
}: {
  entries: readonly TierAttributeEntry[];
  activeTier: CardTier | null;
  prefix?: string;
  suffix?: string;
}) {
  if (entries.length === 0) return null;
  const allSame = entries.every((entry) => entry.value === entries[0].value);
  if (allSame) {
    return (
      <span>
        {prefix}
        {entries[0].value}
        {suffix}
      </span>
    );
  }
  return (
    <span className="bpp-detail-stat-ladder">
      {entries.map((entry, index) => {
        const Value = activeTier === entry.tier ? 'strong' : 'span';
        return (
          <Fragment key={entry.tier}>
            {index > 0 && <span className="bpp-effect-step">»</span>}
            <Value
              className={`bpp-effect-value bpp-tier-${entry.tier.toLowerCase()}`}
            >
              {prefix}
              {entry.value}
            </Value>
          </Fragment>
        );
      })}
      {suffix}
    </span>
  );
}

function formatUnitSuffix(unit: string): string {
  if (!unit) return '';
  return /^[a-zA-Z]/.test(unit) ? unit : ` ${unit}`;
}

function occurrenceKey(
  prefix: string,
  value: unknown,
  occurrences: Map<string, number>
): string {
  const identity = JSON.stringify(value);
  const occurrence = occurrences.get(identity) ?? 0;
  occurrences.set(identity, occurrence + 1);
  return `${prefix}-${identity}-${occurrence}`;
}

export type CardDefinition = {
  title: string | null;
  codexVisible?: boolean;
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
        CritChance?: number;
        Multicast?: number;
        [key: string]: number | undefined;
      }
    >
  >;
  lines: CardTextLine[];
  quests?: {
    entries: {
      condition: CardTextLine[];
      reward: CardTextLine[];
    }[];
  }[];
  enchantments: Record<string, { tags: string[]; lines: CardTextLine[] }>;
  socketEffect?: Omit<SocketEffectMeta, 'title' | 'badge' | 'tooltip'>;
};

export function SocketEffectDetail({
  card,
  definition,
  keywords,
  labels,
  titleId
}: {
  card: GameCard;
  definition?: CardDefinition;
  keywords?: Record<string, CardKeywordInfo>;
  labels: CardDetailLabels;
  titleId?: string;
  preview?: boolean;
}) {
  const effect = card.socketEffect;
  if (!effect) return null;
  return (
    <article className="bpp-card-detail bpp-socket-effect-detail">
      <header className="bpp-detail-head">
        <div
          className="bpp-socket-effect-detail-mark"
          data-attribute={effect.attribute}
          data-tag={effect.tag?.toLowerCase()}
          aria-hidden="true"
        >
          <SocketEffectIcon effect={effect} />
          {effect.kind === 'musicNote' && (
            <span aria-hidden="true">♪ {effect.musicNote}</span>
          )}
        </div>
        <div>
          <h2 id={titleId}>{effect.title}</h2>
          <Tags tags={[effect.badge]} />
        </div>
      </header>
      {definition?.lines?.length &&
      hasResolvedSocketLines(definition.lines, card.tier) ? (
        <div className="bpp-socket-effect-detail-lines">
          {definition.lines.map((line) => (
            <CardText
              key={line.id}
              line={line}
              tier={card.tier}
              unavailable={labels.missingLine ?? labels.unavailable}
              keywords={keywords}
              unknownValueHint={labels.unknownValueHint}
            />
          ))}
        </div>
      ) : (
        <p className="bpp-card-detail-text">{effect.tooltip}</p>
      )}
    </article>
  );
}

export type CardDetailLabels = {
  sizes: Record<string, string>;
  enchantments: string;
  /** The switch between the card's own enchantment and every enchantment it can take. */
  allEnchantments: string;
  cooldown: string;
  ammo: string;
  crit?: string;
  multicast?: string;
  lifesteal?: string;
  quests?: string;
  questOr?: string;
  questCondition?: string;
  questReward?: string;
  seconds: string;
  unavailable: string;
  missingLine?: string;
  unknownValueHint?: string;
  tierOnly?: string;
};

export function CardDetail({
  card,
  definition,
  labels,
  tagLabels,
  enchantLabels,
  tierLabels,
  keywords,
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
  keywords?: Record<string, CardKeywordInfo>;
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
  const critIcon = catalog?.icon('crit') ?? null;
  const ammoIcon = catalog?.icon('ammo') ?? null;
  const multicastIcon = catalog?.icon('multicast') ?? null;
  const lifestealIcon = catalog?.icon('lifesteal') ?? null;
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
  const overrides = catalog ? tagLabelOverrides[catalog.locale] : undefined;
  const localizedTags = (tags: string[]) =>
    tags.map((tag) => overrides?.[tag] ?? tagLabels[tag]).filter(Boolean);

  const orderedTiers = cardTiers.filter(
    (t) => definition?.attributes[t] != null
  );
  const questKeyOccurrences = new Map<string, number>();
  const cooldownEntries: TierAttributeEntry[] = [];
  const critEntries: TierAttributeEntry[] = [];
  const ammoEntries: TierAttributeEntry[] = [];
  const multicastEntries: TierAttributeEntry[] = [];
  let hasLifesteal = false;
  for (const t of orderedTiers) {
    const tierAttrs = definition?.attributes[t];
    if (!tierAttrs) continue;
    if (tierAttrs.CooldownMax != null && tierAttrs.CooldownMax > 0) {
      cooldownEntries.push({
        tier: t,
        value: Number((tierAttrs.CooldownMax / 1000).toFixed(2))
      });
    }
    if (tierAttrs.AmmoMax != null && tierAttrs.AmmoMax > 0) {
      ammoEntries.push({ tier: t, value: tierAttrs.AmmoMax });
    }
    if (tierAttrs.CritChance != null && tierAttrs.CritChance > 0) {
      critEntries.push({ tier: t, value: tierAttrs.CritChance });
    }
    if (tierAttrs.Multicast != null && tierAttrs.Multicast > 0) {
      multicastEntries.push({
        tier: t,
        value: Math.round(tierAttrs.Multicast)
      });
    }
    if (tierAttrs.Lifesteal != null && tierAttrs.Lifesteal > 0) {
      hasLifesteal = true;
    }
  }
  const hasMulticast = multicastEntries.some((entry) => entry.value > 1);
  const showStats =
    cooldownEntries.length > 0 ||
    ammoEntries.length > 0 ||
    critEntries.length > 0 ||
    hasMulticast ||
    hasLifesteal;

  const renderTierGate = (tiers: CardTier[]) => {
    const tierNodes = tiers.map((t, idx) => (
      <Fragment key={t}>
        {idx > 0 && ' · '}
        <span className={`bpp-detail-tier-word bpp-tier-${t.toLowerCase()}`}>
          {tierLabels[t] ?? t}
        </span>
      </Fragment>
    ));
    const template = labels.tierOnly;
    if (template && template.includes('{tiers}')) {
      const [before, after] = template.split('{tiers}');
      return (
        <span className="bpp-detail-tier-gate">
          {before}
          {tierNodes}
          {after}
        </span>
      );
    }
    return <span className="bpp-detail-tier-gate">{tierNodes}</span>;
  };

  const lines = (effects: CardTextLine[]) =>
    effects.map((line) => (
      <div key={line.id}>
        {orderedTiers.length > 0 &&
          line.tiers.length < orderedTiers.length &&
          renderTierGate(line.tiers)}
        <CardText
          line={line}
          tier={card.tier}
          unavailable={labels.missingLine ?? labels.unavailable}
          keywords={keywords}
          unknownValueHint={labels.unknownValueHint}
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
  const secondsSuffix = formatUnitSuffix(labels.seconds);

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
                <FxFace
                  source={card.fx}
                  enchant={card.enchant}
                  fixedTime={card.fxTime}
                />
              )}
            </div>
          )
        )}
        <div>
          <div className="bpp-detail-title-row">
            <h2 id={titleId}>{definition?.title ?? card.name}</h2>
            <EnchantLabel enchant={card.enchant} label={card.enchantLabel} />
          </div>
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
          {showStats && (
            <p className="bpp-detail-stats">
              {cooldownEntries.length > 0 && (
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
                  <TierStatValues
                    entries={cooldownEntries}
                    activeTier={card.tier}
                    suffix={secondsSuffix}
                  />
                </span>
              )}
              {ammoEntries.length > 0 && (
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
                  {labels.ammo}{' '}
                  <TierStatValues
                    entries={ammoEntries}
                    activeTier={card.tier}
                  />
                </span>
              )}
              {critEntries.length > 0 && (
                <span className="bpp-detail-stat">
                  {critIcon && (
                    <img
                      className="bpp-inline-icon"
                      src={critIcon}
                      alt=""
                      aria-hidden="true"
                      decoding="async"
                    />
                  )}
                  {labels.crit ?? 'Crit'}{' '}
                  <TierStatValues
                    entries={critEntries}
                    activeTier={card.tier}
                    suffix="%"
                  />
                </span>
              )}
              {hasMulticast && (
                <span className="bpp-detail-stat">
                  {multicastIcon && (
                    <img
                      className="bpp-inline-icon"
                      src={multicastIcon}
                      alt=""
                      aria-hidden="true"
                      decoding="async"
                    />
                  )}
                  {labels.multicast ? `${labels.multicast} ` : null}
                  <TierStatValues
                    entries={multicastEntries}
                    activeTier={card.tier}
                    prefix="×"
                  />
                </span>
              )}
              {hasLifesteal && (
                <span className="bpp-detail-stat">
                  {lifestealIcon && (
                    <img
                      className="bpp-inline-icon"
                      src={lifestealIcon}
                      alt=""
                      aria-hidden="true"
                      decoding="async"
                    />
                  )}
                  {labels.lifesteal ?? 'Lifesteal'}
                </span>
              )}
            </p>
          )}
        </div>
      </header>
      {definition ? (
        definition.lines.length > 0 && (
          <div className="bpp-detail-effects">{lines(definition.lines)}</div>
        )
      ) : (
        <p className="bpp-card-unavailable">{labels.unavailable}</p>
      )}
      {definition?.quests && definition.quests.length > 0 && (
        <section className="bpp-detail-quests">
          <h3>{labels.quests ?? 'Quests'}</h3>
          {definition.quests.map((quest) => {
            const entryKeyOccurrences = new Map<string, number>();
            return (
              <div
                className="bpp-detail-quest"
                key={occurrenceKey('quest', quest, questKeyOccurrences)}
              >
                {quest.entries.map((entry, entryIndex) => (
                  <Fragment
                    key={occurrenceKey('entry', entry, entryKeyOccurrences)}
                  >
                    {entryIndex > 0 && (
                      <div className="bpp-detail-quest-or">
                        <span>{labels.questOr ?? 'or'}</span>
                      </div>
                    )}
                    <div className="bpp-detail-quest-entry">
                      <div className="bpp-detail-quest-condition">
                        <span className="bpp-detail-quest-label">
                          {labels.questCondition ?? 'Condition'}
                        </span>
                        {lines(entry.condition)}
                      </div>
                      <div className="bpp-detail-quest-reward">
                        <span className="bpp-detail-quest-label">
                          {labels.questReward ?? 'Reward'}
                        </span>
                        {lines(entry.reward)}
                      </div>
                    </div>
                  </Fragment>
                ))}
              </div>
            );
          })}
        </section>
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
                {!all && current.length === 0 ? ` (${effects.length})` : ''}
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
