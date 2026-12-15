import { useEffect, useState, type ReactNode } from 'react';
import {
  focusManager,
  onlineManager,
  useMutation,
  useQuery,
  useQueryClient,
  type QueryClient
} from '@tanstack/react-query';
import {
  Badge,
  Button,
  Dialog,
  DialogBody,
  DialogCard,
  DialogFooter,
  DialogHeader,
  StatusBanner,
  StatusPanel
} from '@bazaarplusplus/ui';

import {
  buildRouteHref,
  type AccountRoutePage,
  type Locale,
  type ResolvedSpaLocation
} from '../../app/router';
import { fillCopy, getSiteCopy } from '../../content/site-copy';
import { ChevronRightIcon } from '../../shared/components/icons';
import PageLayout, { PageHeading } from '../../shared/components/PageLayout';
import { getIntlLocale } from '../../shared/lib/intl-locale';
import {
  isAccountMismatch,
  postAccount,
  type BindCode,
  type Me
} from './account-api';
import {
  ACCOUNT_QUERY,
  Field,
  FormError,
  clearAccountDependentQueries,
  errorMessage,
  loadSyncedMe,
  useSignedOutRedirect
} from './account-ui';

type Props = {
  location: ResolvedSpaLocation;
  replacePage: (page: AccountRoutePage) => void;
};

function countdown(ms: number): string {
  const seconds = Math.max(0, Math.ceil(ms / 1000));
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

function assertOnline(): void {
  if (
    !onlineManager.isOnline() ||
    (typeof navigator !== 'undefined' && !navigator.onLine)
  ) {
    throw new Error('offline');
  }
}

const ME_QUERY = [...ACCOUNT_QUERY, 'me'] as const;

function revalidateMe(queryClient: QueryClient): void {
  const state = queryClient.getQueryState(ME_QUERY);
  if (
    state !== undefined &&
    state.data === undefined &&
    state.fetchStatus !== 'idle'
  ) {
    void queryClient.cancelQueries(
      { queryKey: ME_QUERY, exact: true },
      { silent: true }
    );
  }
  void queryClient.refetchQueries(
    { queryKey: ME_QUERY, exact: true },
    { cancelRefetch: true }
  );
}

function refreshOnAccountMismatch(
  queryClient: QueryClient,
  error: unknown
): void {
  if (isAccountMismatch(error)) {
    revalidateMe(queryClient);
  }
}

type Redirect = Props['replacePage'];

function BindCodePanel({
  locale,
  replacePage,
  checkBinding,
  expectedEmail,
  expectedLinkedAtMs,
  mode = 'bind',
  revalidating = false
}: {
  locale: Locale;
  replacePage: Redirect;
  checkBinding: () => Promise<boolean>;
  expectedEmail: string;
  expectedLinkedAtMs: number | null;
  mode?: 'bind' | 'upgrade';
  revalidating?: boolean;
}) {
  const copy = getSiteCopy(locale).account;
  const queryClient = useQueryClient();
  const intro = mode === 'upgrade' ? copy.upgradeIntro : copy.bindIntro;
  const steps = mode === 'upgrade' ? copy.upgradeSteps : copy.bindSteps;
  const generateLabel =
    mode === 'upgrade' ? copy.generateUpgradeCode : copy.generateCode;
  const checkLabel = mode === 'upgrade' ? copy.checkUpgrade : copy.checkBinding;
  const pendingMessage =
    mode === 'upgrade' ? copy.upgradePending : copy.bindingPending;
  const [code, setCode] = useState<BindCode | null>(null);
  const [now, setNow] = useState(() => Date.now());
  const [clipboardState, setClipboardState] = useState<
    'idle' | 'copied' | 'failed'
  >('idle');
  const verify = useMutation({
    networkMode: 'always',
    retry: false,
    mutationFn: () => {
      assertOnline();
      return checkBinding();
    }
  });
  const generate = useMutation({
    networkMode: 'always',
    retry: false,
    mutationFn: () => {
      assertOnline();
      return postAccount<BindCode>('bind-code', {
        expected_email: expectedEmail,
        expected_linked_at_ms: expectedLinkedAtMs
      });
    },
    onSuccess: (next) => {
      setCode(next);
      setNow(Date.now());
      setClipboardState('idle');
      verify.reset();
    },
    onError: (error) => {
      refreshOnAccountMismatch(queryClient, error);
    }
  });
  useSignedOutRedirect([generate.error, verify.error], replacePage);
  useEffect(() => {
    if (!code) return;
    const timer = window.setInterval(() => {
      const current = Date.now();
      setNow(current);
      if (current >= code.expires_at_ms) window.clearInterval(timer);
    }, 1000);
    return () => window.clearInterval(timer);
  }, [code]);
  const remaining = code ? code.expires_at_ms - now : 0;
  const live = code !== null && remaining > 0;
  const shown = code ? `${code.code.slice(0, 4)}-${code.code.slice(4)}` : '';

  if (revalidating) return null;

  return (
    <div className="grid min-w-0 gap-4">
      <div className="grid gap-1 text-bpp-body text-bpp-text-2">
        <p>{intro}</p>
        <p>{steps}</p>
      </div>
      {live ? (
        <>
          <div className="grid min-w-0 gap-2 rounded-bpp-control border border-bpp-line bg-bpp-canvas p-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <span className="text-bpp-small font-medium text-bpp-text-2">
                {copy.bindCode}
              </span>
              <Badge dot={false}>
                <span className="tabular-nums" role="timer">
                  {fillCopy(copy.expiresIn, { time: countdown(remaining) })}
                </span>
              </Badge>
            </div>
            <div className="flex flex-wrap items-center justify-between gap-2">
              <output
                aria-label={copy.bindCode}
                className="font-bpp-mono text-lg font-semibold tracking-widest text-bpp-text-1 tabular-nums select-all"
              >
                {shown}
              </output>
              <Button
                size="sm"
                onClick={async () => {
                  try {
                    await navigator.clipboard.writeText(code.code);
                    setClipboardState('copied');
                  } catch {
                    setClipboardState('failed');
                  }
                }}
              >
                {clipboardState === 'copied' ? copy.copied : copy.copy}
              </Button>
            </div>
          </div>
          {clipboardState === 'failed' && (
            <StatusBanner tone="warning" message={copy.copyFailed} />
          )}
          <div className="flex flex-wrap gap-2">
            <Button
              variant="primary"
              busy={verify.isPending}
              disabled={generate.isPending}
              onClick={() => verify.mutate()}
            >
              {checkLabel}
            </Button>
            <Button
              variant="ghost"
              busy={generate.isPending}
              disabled={verify.isPending}
              onClick={() => generate.mutate()}
            >
              {copy.regenerateCode}
            </Button>
          </div>
          {verify.isSuccess && !verify.data && (
            <StatusBanner message={pendingMessage} />
          )}
        </>
      ) : (
        <div className="flex flex-wrap items-center gap-2">
          <Button
            variant="primary"
            busy={generate.isPending}
            onClick={() => generate.mutate()}
          >
            {code ? copy.regenerateCode : generateLabel}
          </Button>
          {code && <Badge tone="warn">{copy.expired}</Badge>}
        </div>
      )}
      {generate.isError && (
        <StatusBanner
          tone="error"
          message={errorMessage(locale, generate.error)}
        />
      )}
      {verify.isError && (
        <StatusBanner
          tone="error"
          message={errorMessage(locale, verify.error)}
        />
      )}
    </div>
  );
}

function ConfirmDialog({
  id,
  title,
  body,
  busy,
  error,
  confirmDisabled,
  confirmVariant = 'danger',
  onConfirm,
  onClose,
  children,
  cancel
}: {
  id: string;
  title: string;
  body: string;
  busy: boolean;
  error: string | null;
  confirmDisabled?: boolean;
  confirmVariant?: 'primary' | 'danger';
  onConfirm: () => void;
  onClose: () => void;
  children?: ReactNode;
  cancel: string;
}) {
  return (
    <Dialog labelledBy={id} dismissible={!busy} onClose={onClose}>
      <DialogCard size="sm">
        <DialogHeader titleId={id} title={title} />
        <DialogBody>
          <form
            id={`${id}-form`}
            className="flex flex-col gap-4"
            onSubmit={(event) => {
              event.preventDefault();
              onConfirm();
            }}
          >
            <p>{body}</p>
            {children}
            <FormError>{error}</FormError>
          </form>
        </DialogBody>
        <DialogFooter>
          <Button disabled={busy} onClick={onClose}>
            {cancel}
          </Button>
          <Button
            type="submit"
            form={`${id}-form`}
            variant={confirmVariant}
            busy={busy}
            disabled={confirmDisabled}
          >
            {title}
          </Button>
        </DialogFooter>
      </DialogCard>
    </Dialog>
  );
}

function GameAccount({
  me,
  locale,
  replacePage,
  checkBinding,
  checkUpgrade,
  revalidating
}: {
  me: Me;
  locale: Locale;
  replacePage: Redirect;
  checkBinding: () => Promise<boolean>;
  checkUpgrade: () => Promise<boolean>;
  revalidating: boolean;
}) {
  const copy = getSiteCopy(locale).account;
  const queryClient = useQueryClient();
  const [confirm, setConfirm] = useState(false);
  const unlink = useMutation({
    networkMode: 'always',
    retry: false,
    mutationFn: () => {
      assertOnline();
      return postAccount('unlink', {
        expected_email: me.email,
        expected_linked_at_ms: me.game?.linked_at_ms ?? null
      });
    },
    onSuccess: () => {
      setConfirm(false);
      clearAccountDependentQueries(queryClient);
      void queryClient.invalidateQueries({ queryKey: ACCOUNT_QUERY });
    },
    onError: (error) => {
      if (isAccountMismatch(error)) setConfirm(false);
      refreshOnAccountMismatch(queryClient, error);
    }
  });
  useSignedOutRedirect([unlink.error], replacePage);
  const date = new Intl.DateTimeFormat(getIntlLocale(locale), {
    dateStyle: 'medium'
  });
  return (
    <section
      className={revalidating ? 'hidden' : 'bpp-panel bpp-panel-pad'}
      aria-hidden={revalidating || undefined}
    >
      {!revalidating && (
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 className="bpp-panel-title">{copy.game}</h2>
          <Badge tone={me.game ? 'ok' : 'neutral'}>
            {me.game ? copy.linked : copy.unlinked}
          </Badge>
        </div>
      )}
      {me.game ? (
        <div className="grid min-w-0 gap-4">
          {!revalidating && (
            <div className="flex min-w-0 flex-wrap items-center justify-between gap-3">
              <div className="grid min-w-0 gap-1">
                <span className="text-lg font-semibold break-words text-bpp-text-1">
                  {me.game.user_name ?? '—'}
                </span>
                <span className="text-bpp-small text-bpp-text-3">
                  {fillCopy(copy.linkedAt, {
                    date: date.format(me.game.linked_at_ms)
                  })}
                </span>
              </div>
              <Button
                size="sm"
                variant="ghost"
                onClick={() => {
                  unlink.reset();
                  setConfirm(true);
                }}
              >
                {copy.unlink}
              </Button>
            </div>
          )}
          {me.game.can_upgrade_sdk && (
            <div className="grid min-w-0 gap-3 border-t border-bpp-line pt-4">
              {!revalidating && (
                <h3 className="text-bpp-small font-semibold text-bpp-text-1">
                  {copy.upgradeTitle}
                </h3>
              )}
              <BindCodePanel
                key={`${me.email}:${me.game.linked_at_ms}`}
                mode="upgrade"
                locale={locale}
                replacePage={replacePage}
                checkBinding={checkUpgrade}
                expectedEmail={me.email}
                expectedLinkedAtMs={me.game.linked_at_ms}
                revalidating={revalidating}
              />
            </div>
          )}
        </div>
      ) : (
        <BindCodePanel
          key={`${me.email}:unlinked`}
          locale={locale}
          replacePage={replacePage}
          checkBinding={checkBinding}
          expectedEmail={me.email}
          expectedLinkedAtMs={null}
          revalidating={revalidating}
        />
      )}
      {!revalidating && confirm && (
        <ConfirmDialog
          id="unlink-title"
          title={copy.unlink}
          body={copy.unlinkWarning}
          cancel={copy.cancel}
          busy={unlink.isPending}
          error={unlink.isError ? errorMessage(locale, unlink.error) : null}
          onConfirm={() => unlink.mutate()}
          onClose={() => setConfirm(false)}
        />
      )}
    </section>
  );
}

function DeleteAccount({
  locale,
  expectedEmail,
  onDeleted
}: {
  locale: Locale;
  expectedEmail: string;
  onDeleted: () => void;
}) {
  const copy = getSiteCopy(locale).account;
  const queryClient = useQueryClient();
  const [open, setOpen] = useState(false);
  const [password, setPassword] = useState('');
  const remove = useMutation({
    networkMode: 'always',
    retry: false,
    mutationFn: () => {
      assertOnline();
      return postAccount('account/delete', {
        password,
        expected_email: expectedEmail
      });
    },
    onSuccess: onDeleted,
    onError: (error) => {
      if (isAccountMismatch(error)) setOpen(false);
      refreshOnAccountMismatch(queryClient, error);
    }
  });
  return (
    <>
      <Button
        variant="ghost"
        size="sm"
        onClick={() => {
          remove.reset();
          setPassword('');
          setOpen(true);
        }}
      >
        {copy.deleteAccount}
      </Button>
      {open && (
        <ConfirmDialog
          id="delete-title"
          title={copy.deleteAccount}
          body={copy.deleteWarning}
          cancel={copy.cancel}
          busy={remove.isPending}
          confirmDisabled={password.length === 0}
          error={remove.isError ? errorMessage(locale, remove.error) : null}
          onConfirm={() => remove.mutate()}
          onClose={() => setOpen(false)}
        >
          <Field
            label={copy.password}
            type="password"
            autoComplete="current-password"
            required
            value={password}
            onChange={(e) => setPassword(e.target.value)}
          />
        </ConfirmDialog>
      )}
    </>
  );
}

export default function ProfilePage({ location, replacePage }: Props) {
  const siteCopy = getSiteCopy(location.locale);
  const copy = siteCopy.account;
  const [confirmLogoutEmail, setConfirmLogoutEmail] = useState<string | null>(
    null
  );
  const queryClient = useQueryClient();
  const me = useQuery({
    queryKey: ME_QUERY,
    queryFn: ({ signal }) => loadSyncedMe(queryClient, signal),
    staleTime: 0,
    retry: false,
    refetchOnWindowFocus: false
  });
  useEffect(() => {
    let scheduled = false;
    const revalidate = () => {
      if (scheduled) return;
      scheduled = true;
      revalidateMe(queryClient);
      queueMicrotask(() => {
        scheduled = false;
      });
    };
    const unsubscribeFocus = focusManager.subscribe((focused) => {
      if (focused) revalidate();
    });
    window.addEventListener('focus', revalidate);
    return () => {
      unsubscribeFocus();
      window.removeEventListener('focus', revalidate);
    };
  }, [queryClient]);
  function leave() {
    queryClient.removeQueries({ queryKey: ACCOUNT_QUERY });
    replacePage('login');
  }
  const logout = useMutation({
    networkMode: 'always',
    retry: false,
    mutationFn: (expectedEmail: string) => {
      assertOnline();
      return postAccount('logout', { expected_email: expectedEmail });
    },
    onSuccess: leave,
    onError: (error) => {
      if (isAccountMismatch(error)) setConfirmLogoutEmail(null);
      refreshOnAccountMismatch(queryClient, error);
    }
  });
  const signedOut = useSignedOutRedirect([me.error, logout.error], replacePage);
  if (signedOut) return null;
  const revalidating = me.isPending || me.fetchStatus !== 'idle';
  return (
    <PageLayout location={location} busy={revalidating}>
      <div className="w-full max-w-2xl">
        <PageHeading
          compact
          title={siteCopy.pageTitles.account}
          actions={
            !revalidating &&
            !me.isError &&
            me.data?.game && (
              <Button
                href={buildRouteHref('/records', location.locale)}
                variant="primary"
                icon={<ChevronRightIcon className="size-4 rotate-180" />}
              >
                {copy.backToRecords}
              </Button>
            )
          }
        />
      </div>
      {revalidating && (
        <StatusPanel kind="loading" compact title={copy.loading} />
      )}
      {me.isError && !revalidating && (
        <StatusPanel
          kind="error"
          title={copy.loadError}
          actions={
            <Button onClick={() => void me.refetch()}>{copy.retry}</Button>
          }
        />
      )}
      {!me.isError && me.data && (
        <div
          className={revalidating ? 'hidden' : 'grid min-w-0 max-w-2xl gap-4'}
          aria-hidden={revalidating || undefined}
        >
          <GameAccount
            key={`${me.data.email}:${me.data.game?.linked_at_ms ?? 'unlinked'}`}
            me={me.data}
            locale={location.locale}
            replacePage={replacePage}
            revalidating={revalidating}
            checkBinding={async () =>
              Boolean((await me.refetch({ throwOnError: true })).data?.game)
            }
            checkUpgrade={async () => {
              const next = (await me.refetch({ throwOnError: true })).data;
              return Boolean(next?.game && next.game.can_upgrade_sdk === false);
            }}
          />
          {!revalidating && (
            <section className="bpp-panel bpp-panel-pad">
              <h2 className="bpp-panel-title">{copy.websiteAccount}</h2>
              <div className="flex min-w-0 flex-wrap items-center justify-between gap-x-3 gap-y-2">
                <p className="min-w-0 text-bpp-body break-words text-bpp-text-2">
                  {me.data.email}
                </p>
                <div className="flex flex-wrap items-center gap-1">
                  <Button
                    size="sm"
                    variant="ghost"
                    onClick={() => {
                      logout.reset();
                      setConfirmLogoutEmail(me.data.email);
                    }}
                  >
                    {copy.logout}
                  </Button>
                  <DeleteAccount
                    locale={location.locale}
                    expectedEmail={me.data.email}
                    onDeleted={leave}
                  />
                </div>
              </div>
              {confirmLogoutEmail === me.data.email && (
                <ConfirmDialog
                  id="logout-title"
                  title={copy.logout}
                  body={copy.logoutWarning}
                  cancel={copy.cancel}
                  confirmVariant="primary"
                  busy={logout.isPending}
                  error={
                    logout.isError
                      ? errorMessage(location.locale, logout.error)
                      : null
                  }
                  onConfirm={() => logout.mutate(me.data.email)}
                  onClose={() => setConfirmLogoutEmail(null)}
                />
              )}
            </section>
          )}
        </div>
      )}
    </PageLayout>
  );
}
