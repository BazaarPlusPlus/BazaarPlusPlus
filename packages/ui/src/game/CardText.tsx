import { Fragment } from 'react';
import { cx } from '../cx';
import { tierClass } from './Card';
import { useOptionalCardCatalog } from './catalog';
import type { CardKeywordInfo } from './catalog-store';
import { cardTiers, type CardTier } from './types';

const KEYWORD_CANONICAL: Record<string, string> = {
  burns: 'burn',
  burned: 'burn',
  charges: 'charge',
  cooldowns: 'cooldown',
  crit: 'crit chance',
  crits: 'crit chance',
  damages: 'damage',
  destroys: 'destroy',
  destroyed: 'destroy',
  enchants: 'enchant',
  enrage: 'enraged',
  freezes: 'freeze',
  frozen: 'freeze',
  hastes: 'haste',
  heals: 'heal',
  healing: 'heal',
  poisons: 'poison',
  poisoned: 'poison',
  regens: 'regen',
  regeneration: 'regen',
  reloads: 'reload',
  shields: 'shield',
  shielding: 'shield',
  slows: 'slow',
  transforms: 'transform',
  upgrades: 'upgrade'
};

// Card Text uses both singular and plural tag names. Keep the source class and tooltip.
const CHIP_KEYWORDS = new Set([
  'apparel',
  'aquatic',
  'core',
  'dinosaur',
  'dinosaurs',
  'dragon',
  'dragons',
  'drone',
  'drones',
  'food',
  'friend',
  'friends',
  'instrument',
  'instruments',
  'loot',
  'merchant',
  'potion',
  'potions',
  'property',
  'properties',
  'ray',
  'rays',
  'reagent',
  'reagents',
  'relic',
  'relics',
  'tech',
  'tool',
  'tools',
  'toy',
  'toys',
  'trap',
  'traps',
  'vehicle',
  'vehicles',
  'weapon',
  'weapons',
  'small',
  'medium',
  'large'
]);

const KEYWORD_ICON: Record<string, string> = {
  ammo: 'ammo',
  burn: 'burn',
  charge: 'charge',
  cooldown: 'cooldown',
  crit: 'crit',
  'crit chance': 'crit',
  damage: 'damage',
  destroy: 'destroy',
  enraged: 'rage',
  experience: 'xp',
  flying: 'flying',
  freeze: 'freeze',
  gold: 'coins',
  haste: 'haste',
  heal: 'heal',
  health: 'health',
  income: 'income',
  joy: 'joy',
  lifesteal: 'lifesteal',
  'max health': 'health',
  multicast: 'multicast',
  poison: 'poison',
  prestige: 'prestige',
  rage: 'rage',
  regen: 'regen',
  reload: 'reload',
  reroll: 'reroll',
  shield: 'shield',
  slow: 'slow',
  strength: 'strength',
  tempo: 'tempo',
  toughness: 'toughness',
  transform: 'transform',
  upgrade: 'upgrade',
  value: 'coins',
  xp: 'xp'
};

type StatTermKey =
  | 'damage'
  | 'burn'
  | 'heal'
  | 'shield'
  | 'poison'
  | 'regen'
  | 'lifesteal'
  | 'tempo'
  | 'rage';

const CORE_STAT_KEYWORDS = new Set<StatTermKey>([
  'damage',
  'shield',
  'burn',
  'heal',
  'poison',
  'regen',
  'rage',
  'lifesteal',
  'tempo'
]);

const STAT_TEXT_PREFIX: Record<StatTermKey, RegExp> = {
  damage: /^[\s%\uff05]*(?:damage\b|\u4f24\u5bb3)/i,
  burn: /^[\s%\uff05]*(?:burn(?:s|ing)?\b|\u707c\u70e7)/i,
  heal: /^[\s%\uff05]*(?:heal(?:s|ing)?\b|\u6cbb\u7597)/i,
  shield: /^[\s%\uff05]*(?:shield(?:s|ing)?\b|\u62a4\u76fe)/i,
  poison: /^[\s%\uff05]*(?:poison(?:s|ed)?\b|\u5267\u6bd2)/i,
  regen:
    /^[\s%\uff05]*(?:regen(?:eration|s)?\b|\u751f\u547d\u518d\u751f|\u518d\u751f)/i,
  lifesteal: /^[\s%\uff05]*(?:lifesteal\b|\u5438\u8840)/i,
  tempo: /^[\s%\uff05]*(?:tempo\b|\u8282\u594f)/i,
  rage: /^[\s%\uff05]*(?:rage\b|\u6012\u706b)/i
};

const GOLD_TIER_SUFFIX = /^(?:[\s-]?tier\b|\u7ea7)/i;
const SUBJECT_BREAK_PATTERN =
  /(?:item|\u7269\u54c1|\u65f6|\uff0c|,|\u3002|\.|and|\u548c|\u3001)/i;

function canonicalKeyword(raw: string): string {
  const normalized = raw.trim().toLowerCase();
  return KEYWORD_CANONICAL[normalized] ?? normalized;
}

type Segment =
  | { text: string }
  | { keyword: string; label: string }
  | {
      token: string;
      tiers?: Partial<Record<CardTier, number>>;
      unit?: string;
      keyword?: string;
    };

export type CardTextLine = {
  id: number;
  tiers: CardTier[];
  available: boolean;
  resolved: 'full' | 'partial' | 'none';
  segments: Segment[];
};

type RenderUnit =
  | { kind: 'text'; text: string }
  | { kind: 'br' }
  | {
      kind: 'keyword';
      rawKeyword: string;
      canonical: string;
      label: string;
      goldTier?: boolean;
    }
  | {
      kind: 'token';
      tiers?: Partial<Record<CardTier, number>>;
      percent?: string;
      inferredStat?: StatTermKey;
      unresolved: boolean;
    };

function isUnresolvedToken(
  segment: Segment,
  resolved: CardTextLine['resolved']
): boolean {
  return 'token' in segment && (!segment.tiers || resolved === 'none');
}

/**
 * Strips runtime-computed `[...]` parenthetical previews (e.g. `[Total Duration: {aura.9}]`
 * or `[{ability.0}%]`) whenever the enclosed tokens cannot be resolved statically outside combat.
 */
function stripUnresolvedBrackets(
  input: readonly Segment[],
  resolved: CardTextLine['resolved']
): Segment[] {
  let segments = input.map((seg) => ('text' in seg ? { ...seg } : seg));
  for (;;) {
    let changed = false;
    for (let i = 0; i < segments.length; i++) {
      const startSeg = segments[i];
      if (!('text' in startSeg)) continue;
      const openIdx = startSeg.text.lastIndexOf('[');
      if (openIdx < 0) continue;
      // Ignore `[...]` completely contained in one text segment with no tokens inside.
      if (startSeg.text.indexOf(']', openIdx + 1) >= 0) continue;

      let closeSegIdx = -1;
      let closeCharIdx = -1;
      let hasUnresolved = false;
      let hasResolved = false;

      for (let j = i + 1; j < segments.length; j++) {
        const cur = segments[j];
        if ('token' in cur) {
          if (isUnresolvedToken(cur, resolved)) hasUnresolved = true;
          else hasResolved = true;
        } else if ('text' in cur) {
          const nextOpen = cur.text.indexOf('[');
          const closePos = cur.text.indexOf(']');
          if (closePos >= 0 && (nextOpen < 0 || closePos < nextOpen)) {
            closeSegIdx = j;
            closeCharIdx = closePos;
            break;
          }
          if (nextOpen >= 0) break;
        }
      }

      if (closeSegIdx >= 0 && hasUnresolved && !hasResolved) {
        const before = startSeg.text.slice(0, openIdx).replace(/[ \t]+$/, '');
        const after = (segments[closeSegIdx] as { text: string }).text.slice(
          closeCharIdx + 1
        );
        const next: Segment[] = [
          ...segments.slice(0, i),
          ...(before ? [{ text: before }] : []),
          ...(after ? [{ text: after }] : []),
          ...segments.slice(closeSegIdx + 1)
        ];
        segments = next;
        changed = true;
        break;
      }
    }
    if (!changed) break;
  }
  return segments;
}

function normalizeNewlines(text: string): string {
  return text.replaceAll('\\n', '\n').replaceAll(/\r\n?/g, '\n');
}

function shouldInferStatBadge(
  segments: readonly Segment[],
  index: number,
  canonical: StatTermKey
): boolean {
  const prev = segments[index - 1];
  const prevMeaningful =
    prev && 'text' in prev && /^[\s+\uff0b]*$/.test(prev.text)
      ? segments[index - 2]
      : prev;
  if (
    prevMeaningful &&
    'label' in prevMeaningful &&
    canonicalKeyword(prevMeaningful.keyword) === canonical
  ) {
    return false;
  }

  const next = segments[index + 1];
  if (next && 'text' in next && STAT_TEXT_PREFIX[canonical].test(next.text)) {
    return false;
  }
  const nextMeaningful =
    next && 'text' in next && /^[\s%\uff05]*$/.test(next.text)
      ? segments[index + 2]
      : next;
  if (
    nextMeaningful &&
    'label' in nextMeaningful &&
    canonicalKeyword(nextMeaningful.keyword) === canonical
  ) {
    return false;
  }

  if (index >= 2) {
    const beforePrev = segments[index - 2];
    if (
      beforePrev &&
      'label' in beforePrev &&
      canonicalKeyword(beforePrev.keyword) === canonical &&
      prev &&
      'text' in prev &&
      !SUBJECT_BREAK_PATTERN.test(prev.text)
    ) {
      return false;
    }
  }

  return true;
}

type RenderParagraph = {
  key: string;
  units: RenderUnit[];
};

function buildParagraphs(line: CardTextLine): RenderParagraph[] {
  const cleaned = stripUnresolvedBrackets(line.segments, line.resolved);
  const paragraphs: RenderUnit[][] = [[]];

  const pushText = (raw: string) => {
    const normalized = normalizeNewlines(raw);
    const paraParts = normalized.split(/\n[ \t]*\n+/);
    paraParts.forEach((part, pIdx) => {
      if (pIdx > 0) {
        paragraphs.push([]);
      }
      const lineParts = part.split('\n');
      lineParts.forEach((piece, lIdx) => {
        const current = paragraphs[paragraphs.length - 1];
        if (lIdx > 0) {
          // Trim stray space directly before a hard line break.
          const last = current[current.length - 1];
          if (last?.kind === 'text') {
            last.text = last.text.replace(/[ \t]+$/, '');
          }
          current.push({ kind: 'br' });
        }
        let text = piece;
        if (pIdx > 0 && lIdx === 0) text = text.replace(/^[ \t]+/, '');
        if (lIdx > 0) text = text.replace(/^[ \t]+/, '');
        if (pIdx < paraParts.length - 1 && lIdx === lineParts.length - 1) {
          text = text.replace(/[ \t]+$/, '');
        }
        if (text) current.push({ kind: 'text', text });
      });
    });
  };

  for (let i = 0; i < cleaned.length; i++) {
    const segment = cleaned[i];
    const current = paragraphs[paragraphs.length - 1];
    if ('text' in segment) {
      const previous = cleaned[i - 1];
      const stripPercent =
        previous &&
        'token' in previous &&
        !isUnresolvedToken(previous, line.resolved);
      const text = stripPercent
        ? segment.text.replace(/^[%\uff05]/, '')
        : segment.text;
      if (text) pushText(text);
      continue;
    }

    if ('label' in segment) {
      const canonical = canonicalKeyword(segment.keyword);
      const next = cleaned[i + 1];
      const goldTier =
        canonical === 'gold' &&
        next &&
        'text' in next &&
        GOLD_TIER_SUFFIX.test(next.text);
      current.push({
        kind: 'keyword',
        rawKeyword: segment.keyword,
        canonical,
        label: segment.label,
        goldTier
      });
      continue;
    }

    const unresolved = isUnresolvedToken(segment, line.resolved);
    const next = cleaned[i + 1];
    const percent =
      !unresolved && next && 'text' in next
        ? next.text.match(/^[%\uff05]/)?.[0]
        : undefined;
    const canonical = segment.keyword
      ? canonicalKeyword(segment.keyword)
      : null;
    const inferredStat =
      canonical &&
      segment.unit !== 'seconds' &&
      segment.unit !== 'percent' &&
      CORE_STAT_KEYWORDS.has(canonical as StatTermKey) &&
      shouldInferStatBadge(cleaned, i, canonical as StatTermKey)
        ? (canonical as StatTermKey)
        : undefined;

    current.push({
      kind: 'token',
      tiers: segment.tiers,
      percent,
      inferredStat,
      unresolved
    });
  }

  let seq = 0;
  return paragraphs
    .filter((p) => p.length > 0)
    .map((units) => {
      seq += 1;
      return { key: `${line.id}-p${seq}`, units };
    });
}

export function CardText({
  line,
  tier,
  unavailable,
  keywords,
  unknownValue = '?',
  unknownValueHint
}: {
  line: CardTextLine;
  tier?: CardTier | null;
  unavailable: string;
  keywords?: Record<string, CardKeywordInfo>;
  unknownValue?: string;
  unknownValueHint?: string;
}) {
  const catalog = useOptionalCardCatalog();
  const hint = unknownValueHint ?? catalog?.terms.card.unknownValueHint;
  const unknownBadge = (
    <span className="bpp-effect-unknown" title={hint}>
      {unknownValue}
    </span>
  );

  if (!line.available) {
    return (
      <p className="bpp-effect-line bpp-card-unavailable">{unavailable}</p>
    );
  }

  const keywordDescription = (raw: string, canonical: string) =>
    keywords?.[raw.toLowerCase()]?.description ??
    keywords?.[canonical]?.description ??
    undefined;

  const statLabel = (stat: StatTermKey) =>
    keywords?.[stat]?.label ?? catalog?.terms.stats[stat] ?? null;

  const renderKeyword = (
    key: string,
    rawKeyword: string,
    canonical: string,
    label: string,
    goldTier = false,
    previous?: RenderUnit
  ) => {
    // Keep the existing plural class alongside the canonical tooltip lookup.
    const isPluralEnchant = rawKeyword.toLowerCase() === 'enchants';
    const keywordTier =
      canonical === 'gold' && !goldTier
        ? undefined
        : cardTiers.find((quality) => quality.toLowerCase() === canonical);
    const iconKey = goldTier ? undefined : KEYWORD_ICON[canonical];
    const iconSrc = iconKey ? (catalog?.icon(iconKey) ?? null) : null;
    const adjacent =
      previous?.kind === 'text'
        ? /\S$/.test(previous.text)
        : previous?.kind === 'token' || previous?.kind === 'keyword';
    // Gold's catalog description also refers to coins, never the tier.
    const description = goldTier
      ? undefined
      : keywordDescription(rawKeyword, canonical);
    return (
      <span
        key={key}
        className={cx(
          'bpp-keyword',
          `bpp-keyword-${canonical.replaceAll(' ', '-')}`,
          isPluralEnchant && 'bpp-keyword-enchants',
          CHIP_KEYWORDS.has(canonical) && 'bpp-keyword-chip',
          keywordTier && tierClass(keywordTier)
        )}
        title={description || undefined}
      >
        {iconSrc && (
          <img
            className="bpp-inline-icon"
            data-adjacent={adjacent || undefined}
            src={iconSrc}
            alt=""
            aria-hidden="true"
            decoding="async"
          />
        )}
        {label}
      </span>
    );
  };

  const paragraphs = buildParagraphs(line);

  return (
    <>
      {paragraphs.map(({ key: paragraphKey, units }) => (
        <p key={paragraphKey} className="bpp-effect-line">
          {units.map((unit, uIndex) => {
            const key = `${paragraphKey}-${uIndex}`;
            if (unit.kind === 'text') return unit.text;
            if (unit.kind === 'br') return <br key={key} />;
            if (unit.kind === 'keyword') {
              return renderKeyword(
                key,
                unit.rawKeyword,
                unit.canonical,
                unit.label,
                unit.goldTier,
                units[uIndex - 1]
              );
            }

            const inferredLabel = unit.inferredStat
              ? statLabel(unit.inferredStat)
              : null;
            const statSuffix =
              unit.inferredStat && inferredLabel ? (
                <>
                  {' '}
                  {renderKeyword(
                    `${key}-stat`,
                    unit.inferredStat,
                    unit.inferredStat,
                    inferredLabel
                  )}
                </>
              ) : null;

            if (unit.unresolved || !unit.tiers) {
              return (
                <Fragment key={key}>
                  {unknownBadge}
                  {statSuffix}
                </Fragment>
              );
            }

            const values = line.tiers.map((quality) => unit.tiers?.[quality]);
            // A value every tier shares reads once instead of repeating along the ladder.
            if (
              values.every(
                (value) => value !== undefined && value === values[0]
              )
            ) {
              const Value = tier ? 'strong' : 'span';
              return (
                <Fragment key={key}>
                  <Value className={`bpp-effect-value ${tierClass(tier)}`}>
                    {values[0]}
                    {unit.percent}
                  </Value>
                  {statSuffix}
                </Fragment>
              );
            }

            return (
              <Fragment key={key}>
                <span className="bpp-effect-ladder">
                  {line.tiers.map((quality, j) => {
                    const value = unit.tiers?.[quality];
                    const Value = tier === quality ? 'strong' : 'span';
                    return (
                      <Fragment key={quality}>
                        {j > 0 && <span className="bpp-effect-step">»</span>}
                        {value === undefined ? (
                          unknownBadge
                        ) : (
                          <Value
                            className={`bpp-effect-value bpp-tier-${quality.toLowerCase()}`}
                          >
                            {value}
                            {unit.percent}
                          </Value>
                        )}
                      </Fragment>
                    );
                  })}
                </span>
                {statSuffix}
              </Fragment>
            );
          })}
        </p>
      ))}
    </>
  );
}
