import type { CardTextLine } from './CardText';
import { gameTerms, type GameLocale, type SocketEffectCopy } from './terms';
import type { CardTier } from './types';

export type SocketEffectKind = 'musicNote' | 'attribute';

export type SocketEffectMeta = {
  kind: SocketEffectKind;
  musicNote?: string;
  attribute?: 'heated' | 'chilled';
  tag?: 'Weapon' | 'Burn' | 'Slow' | 'Shield' | 'Heal' | 'Haste' | 'Tempo';
  icon: string;
  title: string;
  badge: string;
  tooltip: string;
};

type SocketEffectCopyKey =
  | 'A'
  | 'B'
  | 'C'
  | 'D'
  | 'E'
  | 'F'
  | 'G'
  | 'heated'
  | 'chilled';

type StaticSocketEffect = Omit<
  SocketEffectMeta,
  'title' | 'badge' | 'tooltip'
> & { copy: SocketEffectCopyKey };

const entries: Record<string, StaticSocketEffect> = {
  'a9adbfdc-567e-4fe6-a9e3-7eded0bc1279': {
    kind: 'musicNote',
    musicNote: 'A',
    tag: 'Weapon',
    icon: 'damage',
    copy: 'A'
  },
  '9d043620-fcd5-40d7-94c0-208d31480562': {
    kind: 'musicNote',
    musicNote: 'B',
    tag: 'Burn',
    icon: 'burn',
    copy: 'B'
  },
  'c82b1942-e666-495e-8ed2-54ad13e15c97': {
    kind: 'musicNote',
    musicNote: 'C',
    tag: 'Slow',
    icon: 'slow',
    copy: 'C'
  },
  '38686c0c-ef93-4fb3-81ce-4f5f6d918f11': {
    kind: 'musicNote',
    musicNote: 'D',
    tag: 'Shield',
    icon: 'shield',
    copy: 'D'
  },
  '001092a2-3703-4f7d-b686-ce812f6622ea': {
    kind: 'musicNote',
    musicNote: 'E',
    tag: 'Heal',
    icon: 'heal',
    copy: 'E'
  },
  '04eca54a-69bf-4874-8b6d-56d284bb58be': {
    kind: 'musicNote',
    musicNote: 'F',
    tag: 'Haste',
    icon: 'haste',
    copy: 'F'
  },
  '681de13d-5388-4638-b2e7-20bc566fdda1': {
    kind: 'musicNote',
    musicNote: 'G',
    tag: 'Tempo',
    icon: 'tempo',
    copy: 'G'
  },
  'c017c0dd-af3c-47e0-b510-3661d9dcd7f2': {
    kind: 'attribute',
    attribute: 'heated',
    icon: 'burn',
    copy: 'heated'
  },
  'd5515ae3-b98d-4272-8add-82f441969ffe': {
    kind: 'attribute',
    attribute: 'chilled',
    icon: 'freeze',
    copy: 'chilled'
  }
};

function copyFor(
  key: SocketEffectCopyKey,
  locale: GameLocale
): SocketEffectCopy {
  const terms = gameTerms[locale].socketEffects;
  return key === 'heated'
    ? terms.heated
    : key === 'chilled'
      ? terms.chilled
      : terms.notes[key];
}

export function socketEffectMeta(
  templateId: string | null | undefined,
  locale: GameLocale
): SocketEffectMeta | undefined {
  if (!templateId) return undefined;
  const entry = entries[templateId.toLowerCase()];
  if (!entry) return undefined;
  return { ...entry, ...copyFor(entry.copy, locale) };
}

export function isSocketEffectTemplate(templateId: string | null | undefined) {
  return !!templateId && templateId.toLowerCase() in entries;
}

export const knownSocketEffectIds = Object.keys(entries);

type CatalogSocketLine = Pick<
  CardTextLine,
  'available' | 'resolved' | 'tiers' | 'segments'
>;

function numberText(value: number): string {
  return Number.isInteger(value)
    ? String(value)
    : String(Number(value.toFixed(2)));
}

function lineHasResolvedSocketValues(
  line: CatalogSocketLine,
  tier: CardTier | null
): boolean {
  if (!line.available || line.resolved !== 'full') return false;
  const selectedTier = socketLineTier(line, tier);
  return line.segments.every((segment) => {
    if (!('token' in segment)) return true;
    const values = segment.tiers;
    return Boolean(
      selectedTier && values && values[selectedTier] !== undefined
    );
  });
}

function socketLineTier(
  line: CatalogSocketLine,
  tier: CardTier | null
): CardTier | null {
  return tier && line.tiers.includes(tier) ? tier : (line.tiers[0] ?? null);
}

export function hasResolvedSocketLines(
  lines: readonly CatalogSocketLine[] | undefined,
  tier: CardTier | null
): boolean {
  return Boolean(
    lines?.length &&
    lines.every((line) => lineHasResolvedSocketValues(line, tier))
  );
}

/** Converts catalog lines to plain text for compact Board indicators. */
export function resolvedSocketTooltip(
  lines: readonly CatalogSocketLine[] | undefined,
  tier: CardTier | null
): string | undefined {
  if (!hasResolvedSocketLines(lines, tier)) return undefined;
  const text = lines
    ?.map((line) => {
      const selectedTier = socketLineTier(line, tier);
      return line.segments
        .map((segment, index) => {
          if ('text' in segment) return segment.text;
          if ('label' in segment) return segment.label || segment.keyword;
          if ('token' in segment) {
            const value = selectedTier
              ? segment.tiers?.[selectedTier]
              : undefined;
            if (value === undefined) return '';
            const next = line.segments[index + 1];
            const percent =
              segment.unit === 'percent' &&
              (!next || !('text' in next) || !/^[%％]/.test(next.text));
            return `${numberText(value)}${percent ? '%' : ''}`;
          }
          return '';
        })
        .join('');
    })
    .join('\n')
    .replaceAll(/[ \t]+/g, ' ')
    .replaceAll(/ *\n */g, '\n')
    .trim();
  return text && !/\{[^}]+\}/.test(text) ? text : undefined;
}
