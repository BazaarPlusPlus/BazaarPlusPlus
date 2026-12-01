import {
  canonicalHeroId,
  heroName,
  type HeroId,
  type RunOutcomeTier
} from '@bazaarplusplus/ui/game';
import type { MessageKey } from '../../i18n/messages';
import type { Locale } from '../../i18n/messages';
import type { HistoryRunRow } from '../../types/backend';
import type { Translate } from '../../i18n/LocaleProvider';

const HERO_COLOR_VARS: Record<HeroId, string> = {
  Stelle: 'var(--bpp-hero-stelle)',
  Mak: 'var(--bpp-hero-mak)',
  Jules: 'var(--bpp-hero-jules)',
  Dooley: 'var(--bpp-hero-dooley)',
  Karnok: 'var(--bpp-hero-karnok)',
  Pygmalien: 'var(--bpp-hero-pygmalien)',
  Vanessa: 'var(--bpp-hero-vanessa)',
  TheDragons: 'var(--bpp-hero-dragons)'
};

export function heroColorVar(hero: string): string {
  const id = canonicalHeroId(hero);
  return id ? HERO_COLOR_VARS[id] : 'var(--bpp-hero-unknown)';
}

export function formatGameMode(mode: string, t: Translate): string {
  if (mode === 'Ranked') return t('runModeRanked');
  if (mode === 'Unranked') return t('runModeUnranked');
  if (mode === 'Normal') return t('runModeNormal');
  return mode;
}

export function formatHero(hero: string, locale: Locale): string {
  const id = canonicalHeroId(hero);
  return id ? heroName(id, locale) : hero;
}

const rankKeys: Record<string, MessageKey> = {
  bronze: 'rankBronze',
  silver: 'rankSilver',
  gold: 'rankGold',
  diamond: 'rankDiamond',
  master: 'rankMaster',
  masters: 'rankMaster',
  legend: 'rankLegendary',
  legendary: 'rankLegendary'
};

export function formatRank(rank: string, t: Translate): string {
  const match = /^\s*([A-Za-z]+)(.*)$/.exec(rank);
  const key = match ? rankKeys[match[1].toLowerCase()] : undefined;
  return key && match ? `${t(key)}${match[2].trimEnd()}` : rank;
}

export function formatRatingDelta(delta: number | null): string | null {
  if (delta === null) return null;
  if (delta > 0) return `+${delta}`;
  if (delta < 0) return `${delta}`;
  return '±0';
}

export function ratingDeltaTrend(delta: number): 'up' | 'down' | 'flat' {
  return delta > 0 ? 'up' : delta < 0 ? 'down' : 'flat';
}

const dateTimeFormatters: Record<Locale, Intl.DateTimeFormat> = {
  zh: new Intl.DateTimeFormat('zh-CN', {
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit'
  }),
  en: new Intl.DateTimeFormat('en-US', {
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit'
  })
};

const numberFormatters: Record<Locale, Intl.NumberFormat> = {
  zh: new Intl.NumberFormat('zh-CN', { maximumFractionDigits: 1 }),
  en: new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 })
};

const durationFormatters: Record<
  Locale,
  { minutes: Intl.NumberFormat; seconds: Intl.NumberFormat }
> = {
  zh: {
    minutes: new Intl.NumberFormat('zh-CN', {
      style: 'unit',
      unit: 'minute',
      unitDisplay: 'short'
    }),
    seconds: new Intl.NumberFormat('zh-CN', {
      style: 'unit',
      unit: 'second',
      unitDisplay: 'short'
    })
  },
  en: {
    minutes: new Intl.NumberFormat('en-US', {
      style: 'unit',
      unit: 'minute',
      unitDisplay: 'short'
    }),
    seconds: new Intl.NumberFormat('en-US', {
      style: 'unit',
      unit: 'second',
      unitDisplay: 'short'
    })
  }
};

export function formatDateTime(
  value: string | null | undefined,
  locale: Locale
) {
  if (!value) return '-';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return dateTimeFormatters[locale].format(date);
}

export function formatRunResultLabel(
  run: Pick<HistoryRunRow, 'result' | 'victories' | 'losses'>
): {
  key: MessageKey;
  tier: RunOutcomeTier | undefined;
  state?: 'active' | 'abandoned';
} {
  if (run.result === 'abandoned') {
    return { key: 'runResultAbandoned', tier: undefined, state: 'abandoned' };
  }
  if (run.result !== 'win' && run.result !== 'loss') {
    return { key: 'runResultActive', tier: undefined, state: 'active' };
  }

  // Match the mod's HistoryPanelFormatter.GetRunOutcomeTier, including null counts.
  const wins = run.victories ?? 0;
  const totalBattles = wins + (run.losses ?? 0);
  if (wins === 10 && totalBattles === 10) {
    return { key: 'runResultDiamond', tier: 'diamond' };
  }
  if (wins >= 10 && totalBattles > 10) {
    return { key: 'runResultGold', tier: 'gold' };
  }
  if (wins >= 7) {
    return { key: 'runResultSilver', tier: 'silver' };
  }
  if (wins >= 4) {
    return { key: 'runResultBronze', tier: 'bronze' };
  }
  return { key: 'runResultMisfortune', tier: 'misfortune' };
}

export function formatBattleResult(result: string): {
  key: MessageKey;
  tone: 'ok' | 'bad' | undefined;
} {
  switch (result) {
    case 'win':
      return { key: 'battleResultWin', tone: 'ok' };
    case 'loss':
      return { key: 'battleResultLoss', tone: 'bad' };
    default:
      return { key: 'battleResultNeutral', tone: undefined };
  }
}

export function toneColorClass(tone: 'ok' | 'bad' | undefined): string {
  if (tone === 'ok') return 'text-bpp-success';
  if (tone === 'bad') return 'text-bpp-danger';
  return 'text-bpp-text-3';
}

export function formatRunStatusKey(status: string): MessageKey {
  switch (status) {
    case 'completed':
      return 'runStatusCompleted';
    case 'abandoned':
      return 'runStatusAbandoned';
    default:
      return 'runStatusActive';
  }
}

export function formatDuration(
  durationMs: number | null | undefined,
  locale: Locale
): string {
  if (durationMs === null || durationMs === undefined || durationMs < 0) {
    return '-';
  }
  const totalSeconds = Math.round(durationMs / 1000);
  const minutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  if (minutes === 0) {
    return durationFormatters[locale].seconds.format(seconds);
  }
  if (seconds === 0) {
    return durationFormatters[locale].minutes.format(minutes);
  }
  return `${durationFormatters[locale].minutes.format(minutes)} ${durationFormatters[locale].seconds.format(seconds)}`;
}

export function formatBytes(
  bytes: number | null | undefined,
  locale: Locale
): string {
  if (bytes === null || bytes === undefined) {
    return '-';
  }
  if (bytes <= 0) {
    return '0 MB';
  }
  const mb = bytes / (1024 * 1024);
  if (mb >= 1024) {
    return `${numberFormatters[locale].format(mb / 1024)} GB`;
  }
  if (mb >= 1) {
    return `${numberFormatters[locale].format(mb)} MB`;
  }
  return `${Math.max(1, Math.round(bytes / 1024))} KB`;
}
