import { useEffect, useId, type InputHTMLAttributes } from 'react';
import { Badge } from '@bazaarplusplus/ui';
import {
  RankBadge,
  RunOutcomeBadge,
  type RunOutcomeTier
} from '@bazaarplusplus/ui/game';

import aliasTable from '../../../../bazaarplusplus-analyzer/contracts/v6/hero-aliases.json';
import type { AccountRoutePage, Locale } from '../../app/router';
import {
  fillCopy,
  getSiteCopy,
  type AccountErrorKey
} from '../../content/site-copy';
import { getIntlLocale } from '../../shared/lib/intl-locale';
import { errorCode, isSignedOut, type AccountRecord } from './account-api';

const aliases = new Map(Object.entries(aliasTable.aliases));

export function heroName(hero: string): string {
  return aliases.get(hero) ?? hero;
}

/** Matches the mod's HistoryPanelFormatter.GetRunOutcomeTier, as the installer does. */
function runOutcomeTier(
  victories: number | null,
  losses: number | null
): RunOutcomeTier {
  const wins = victories ?? 0;
  const battles = wins + (losses ?? 0);
  if (wins === 10 && battles === 10) return 'diamond';
  if (wins >= 10) return 'gold';
  if (wins >= 7) return 'silver';
  if (wins >= 4) return 'bronze';
  return 'misfortune';
}

export function RunOutcome({
  locale,
  victories,
  losses
}: {
  locale: Locale;
  victories: number | null;
  losses: number | null;
}) {
  const tier = runOutcomeTier(victories, losses);
  return (
    <RunOutcomeBadge
      tier={tier}
      label={getSiteCopy(locale).account.outcomes[tier]}
    />
  );
}

const KNOWN_ERRORS = new Set<string>([
  'invalid_credentials',
  'invalid_verification_code',
  'invalid_password',
  'email_already_registered',
  'game_account_already_bound',
  'rate_limited',
  'captcha_failed',
  'captcha_unavailable'
]);

export function errorMessage(locale: Locale, error: unknown): string {
  const code = errorCode(error);
  const key = (
    code && KNOWN_ERRORS.has(code) ? code : 'request_failed'
  ) as AccountErrorKey;
  return getSiteCopy(locale).account.errors[key];
}

export function FormError({ children }: { children: string | null }) {
  return children ? (
    <p role="alert" className="text-bpp-small text-bpp-danger-text">
      {children}
    </p>
  ) : null;
}

export function Field({
  label,
  ...input
}: { label: string } & InputHTMLAttributes<HTMLInputElement>) {
  const id = useId();
  return (
    <div className="bpp-field">
      <label htmlFor={id} className="bpp-field-label">
        {label}
      </label>
      <input id={id} className="bpp-input w-full" {...input} />
    </div>
  );
}

/** Hands over to sign-in once any request reports the session is gone. */
export function useSignedOutRedirect(
  errors: unknown[],
  replacePage: (page: AccountRoutePage) => void
): boolean {
  const signedOut = errors.some(isSignedOut);
  useEffect(() => {
    if (signedOut) replacePage('login');
  }, [signedOut, replacePage]);
  return signedOut;
}

export const ACCOUNT_QUERY = ['account'] as const;

export function runRatingDelta(run: AccountRecord, locale: Locale) {
  if (run.final_player_rating == null || run.final_player_rating_delta == null)
    return null;
  return new Intl.NumberFormat(getIntlLocale(locale), {
    signDisplay: 'exceptZero'
  }).format(run.final_player_rating_delta);
}

export function RunWinLoss({
  run,
  locale,
  badge = false
}: {
  run: AccountRecord;
  locale: Locale;
  badge?: boolean;
}) {
  const copy = getSiteCopy(locale).account;
  const wins = run.victories ?? '—';
  const losses = run.losses ?? '—';
  if (badge) {
    return (
      <Badge
        dot={false}
        className="inline-grid grid-cols-2 gap-0 px-0 tabular-nums"
      >
        <span className="inline-flex items-baseline justify-center gap-1 px-2">
          <strong
            className={`min-w-[2ch] text-right ${(run.victories ?? 0) > 0 ? 'text-bpp-success' : 'text-bpp-text-3'}`}
          >
            {wins}
          </strong>{' '}
          <span className="text-bpp-micro">{copy.winCountLabel}</span>
        </span>
        <span className="inline-flex items-baseline justify-center gap-1 border-l border-bpp-line-strong px-2">
          <strong
            className={`min-w-[2ch] text-right ${(run.losses ?? 0) > 0 ? 'text-bpp-danger-text' : 'text-bpp-text-3'}`}
          >
            {losses}
          </strong>{' '}
          <span className="text-bpp-micro">{copy.lossCountLabel}</span>
        </span>
      </Badge>
    );
  }
  return (
    <span className="text-bpp-body-medium whitespace-nowrap text-bpp-text-1">
      {fillCopy(copy.winLoss, { wins, losses })}
    </span>
  );
}

/** Wins and losses, final rank, and rating with its change. */
export function RunFacts({
  run,
  locale
}: {
  run: AccountRecord;
  locale: Locale;
}) {
  const delta = runRatingDelta(run, locale);
  const rating =
    run.final_player_rating == null
      ? null
      : `${run.final_player_rating}${delta == null ? '' : ` (${delta})`}`;
  return (
    <>
      <RunWinLoss run={run} locale={locale} />
      <RankBadge rank={run.final_player_rank} />
      {rating != null && <span className="text-bpp-text-2">{rating}</span>}
    </>
  );
}
