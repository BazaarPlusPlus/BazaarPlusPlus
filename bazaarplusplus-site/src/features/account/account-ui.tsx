import { useEffect, type InputHTMLAttributes } from 'react';
import type { QueryClient } from '@tanstack/react-query';
import { Badge, Field as UiField, Input } from '@bazaarplusplus/ui';
import {
  RankBadge,
  RunOutcomeBadge,
  runOutcomeTier
} from '@bazaarplusplus/ui/game';

import type { AccountRoutePage, Locale } from '../../app/router';
import {
  fillCopy,
  getSiteCopy,
  type AccountErrorKey
} from '../../content/site-copy';
import { getIntlLocale } from '../../shared/lib/intl-locale';
import {
  errorCode,
  isSignedOut,
  loadMe,
  type AccountRecord,
  type Me
} from './account-api';

export function RunOutcome({
  locale,
  victories,
  prestige
}: {
  locale: Locale;
  victories: number | null;
  prestige: number | null;
}) {
  const tier = runOutcomeTier(victories, prestige);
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
  className,
  ...input
}: { label: string } & InputHTMLAttributes<HTMLInputElement>) {
  return (
    <UiField label={label}>
      {(id) => (
        <Input
          id={id}
          className={className ? `w-full ${className}` : 'w-full'}
          {...input}
        />
      )}
    </UiField>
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

export const ACCOUNT_LINK_DEPENDENT_KEYS = [
  'runs',
  'review-achievements',
  'run',
  'run-detail',
  'run-decisions',
  'run-review',
  'review-share'
] as const;

export function clearAccountDependentQueries(queryClient: QueryClient): void {
  for (const key of ACCOUNT_LINK_DEPENDENT_KEYS) {
    const queryKey = [...ACCOUNT_QUERY, key];
    queryClient.removeQueries({ queryKey, type: 'inactive' });
    void queryClient.resetQueries({ queryKey, type: 'active' });
  }
}

export async function loadSyncedMe(
  queryClient: QueryClient,
  signal: AbortSignal
): Promise<Me> {
  const previous = queryClient.getQueryData<Me>([...ACCOUNT_QUERY, 'me']);
  const raw = await loadMe(signal);
  if (signal.aborted) return raw;
  // During a mixed-version rollout an older Worker omits `can_upgrade_sdk`;
  // preserve an active legacy upgrade state only for the same account link
  // until the server explicitly reports false.
  const next =
    raw.game &&
    raw.game.can_upgrade_sdk === undefined &&
    previous?.email === raw.email &&
    previous.game?.linked_at_ms === raw.game.linked_at_ms &&
    previous.game.can_upgrade_sdk === true
      ? { ...raw, game: { ...raw.game, can_upgrade_sdk: true } }
      : raw;

  if (previous !== undefined) {
    const accountChanged = previous.email !== next.email;
    const linkChanged =
      previous.game?.linked_at_ms !== next.game?.linked_at_ms ||
      previous.game?.can_upgrade_sdk !== next.game?.can_upgrade_sdk;
    if (accountChanged) {
      // Never retain or display another BPP account's cached records/reviews.
      clearAccountDependentQueries(queryClient);
    } else if (linkChanged) {
      for (const key of ACCOUNT_LINK_DEPENDENT_KEYS) {
        void queryClient.invalidateQueries({
          queryKey: [...ACCOUNT_QUERY, key]
        });
      }
    }
  }
  return next;
}

export function runRatingDelta(run: AccountRecord, locale: Locale) {
  if (run.final_player_rating == null || run.final_player_rating_delta == null)
    return null;
  return new Intl.NumberFormat(getIntlLocale(locale), {
    signDisplay: 'exceptZero'
  }).format(run.final_player_rating_delta);
}

export function runPeakTitle(run: AccountRecord, locale: Locale) {
  if (run.final_player_peak_rating == null) return undefined;
  return `${getSiteCopy(locale).account.seasonPeak} ${run.final_player_peak_rating}`;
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
      {rating != null && (
        <span className="text-bpp-text-2" title={runPeakTitle(run, locale)}>
          {rating}
        </span>
      )}
    </>
  );
}
