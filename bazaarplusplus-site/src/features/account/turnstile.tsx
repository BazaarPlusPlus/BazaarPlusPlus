import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type ReactElement
} from 'react';
import { Button } from '@bazaarplusplus/ui';

import type { Locale } from '../../app/router';
import { getSiteCopy } from '../../content/site-copy';

/** Loaded only by the forms that need it, never proxied or cached (Cloudflare's rule). */
const TURNSTILE_SCRIPT_URL =
  'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';

// Cloudflare's always-pass test site key, for builds without a real key
// (local dev, `vp preview`, e2e). Deploys set VITE_TURNSTILE_SITE_KEY.
const TEST_SITE_KEY = '1x00000000000000000000AA';
const SITE_KEY: string =
  import.meta.env.VITE_TURNSTILE_SITE_KEY || TEST_SITE_KEY;

// A script that neither loads nor errors by then counts as failed, so a stalled
// connection on a weak network ends in the retry prompt instead of a silent wait.
const SCRIPT_TIMEOUT_MS = 10_000;
// After a failure the check tries again by itself, once per delay.
const AUTO_RETRY_DELAYS_MS = [3_000, 8_000];
// A check that passes quickly never flashes the progress line.
const SLOW_AFTER_MS = 1_500;

/** The form the token is for; the server checks it against the route. */
export type TurnstileAction = 'login' | 'register' | 'reset';

type RenderOptions = {
  sitekey: string;
  action: TurnstileAction;
  theme: 'dark';
  appearance: 'interaction-only';
  language: string;
  retry: 'never';
  callback: (token: string) => void;
  'expired-callback': () => void;
  'error-callback': (code?: string) => boolean;
};

type TurnstileApi = {
  render(container: HTMLElement, options: RenderOptions): string;
  reset(widgetId: string): void;
  remove(widgetId: string): void;
};

declare global {
  interface Window {
    turnstile?: TurnstileApi;
  }
}

let loading: Promise<TurnstileApi> | null = null;

function loadTurnstile(): Promise<TurnstileApi> {
  if (window.turnstile) return Promise.resolve(window.turnstile);
  loading ??= new Promise((resolve, reject) => {
    const script = document.createElement('script');
    let settled = false;
    const fail = () => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      // The next call starts a fresh attempt. A timed-out script that still
      // arrives later defines window.turnstile, which that call picks up.
      loading = null;
      script.remove();
      reject(new Error('Turnstile did not load'));
    };
    const timer = setTimeout(fail, SCRIPT_TIMEOUT_MS);
    script.src = TURNSTILE_SCRIPT_URL;
    script.async = true;
    script.addEventListener('load', () => {
      if (settled) return;
      if (!window.turnstile) return fail();
      settled = true;
      clearTimeout(timer);
      resolve(window.turnstile);
    });
    script.addEventListener('error', fail);
    document.head.append(script);
  });
  return loading;
}

export type TurnstileStatus = 'pending' | 'ready' | 'failed';

export type Turnstile = {
  /** The current single-use token, or null until the check passes. */
  token: string | null;
  status: TurnstileStatus;
  /** A submit is waiting for the check to pass. */
  queued: boolean;
  /**
   * Sends the form with a token: now if one is ready, else as soon as the
   * check passes. Starts the check again when it has failed.
   */
  submit: (send: (token: string) => void) => void;
  /** Spends the token: call after every submit, success or failure. */
  reset: () => void;
  /** The widget, which shows itself only when the visitor must interact, and the check's progress or failure with a retry. */
  widget: ReactElement;
};

type Control = { retry: () => void };

/**
 * A managed Turnstile widget that recovers from weak networks: the script
 * load times out, failures retry by themselves and on reconnect, and the
 * visitor can always retry by hand. It lives while `widget` is mounted, so a
 * form step can drop it.
 */
export function useTurnstile(
  locale: Locale,
  action: TurnstileAction
): Turnstile {
  const copy = getSiteCopy(locale).account;
  const control = useRef<Control | null>(null);
  const pendingSend = useRef<((token: string) => void) | null>(null);
  const [token, setToken] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const [queued, setQueued] = useState(false);
  const [slow, setSlow] = useState(false);
  const status: TurnstileStatus = failed
    ? 'failed'
    : token
      ? 'ready'
      : 'pending';

  useEffect(() => {
    if (status !== 'pending') return;
    const timer = setTimeout(() => setSlow(true), SLOW_AFTER_MS);
    return () => {
      clearTimeout(timer);
      setSlow(false);
    };
  }, [status]);

  const attach = useCallback(
    (element: HTMLDivElement) => {
      let live = true;
      let widgetId: string | null = null;
      let failures = 0;
      let isFailed = false;
      let retryTimer: ReturnType<typeof setTimeout> | undefined;

      const fail = () => {
        if (!live) return;
        isFailed = true;
        setToken(null);
        setFailed(true);
        // A submit waiting on a failed check is dropped; the visitor sees why.
        pendingSend.current = null;
        setQueued(false);
        const delay = AUTO_RETRY_DELAYS_MS[failures];
        failures += 1;
        if (delay !== undefined) retryTimer = setTimeout(attempt, delay);
      };

      const pass = (next: string) => {
        if (!live) return;
        failures = 0;
        isFailed = false;
        setFailed(false);
        setToken(next);
        const send = pendingSend.current;
        if (send) {
          pendingSend.current = null;
          setQueued(false);
          send(next);
        }
      };

      async function attempt() {
        clearTimeout(retryTimer);
        if (!live) return;
        isFailed = false;
        setFailed(false);
        setToken(null);
        if (widgetId !== null && window.turnstile) {
          window.turnstile.reset(widgetId);
          return;
        }
        let api: TurnstileApi;
        try {
          api = await loadTurnstile();
        } catch {
          fail();
          return;
        }
        // A retry that started while this load was in flight renders it.
        if (!live || widgetId !== null) return;
        try {
          widgetId = api.render(element, {
            sitekey: SITE_KEY,
            action,
            theme: 'dark',
            appearance: 'interaction-only',
            language: locale === 'zh' ? 'zh-CN' : 'en',
            // This hook owns retries, so the visitor can see and drive them.
            retry: 'never',
            callback: pass,
            // The widget refreshes an expired token by itself.
            'expired-callback': () => {
              if (live) setToken(null);
            },
            'error-callback': () => {
              fail();
              return true;
            }
          });
        } catch {
          fail();
        }
      }

      const onOnline = () => {
        if (isFailed) void attempt();
      };
      window.addEventListener('online', onOnline);
      control.current = {
        retry: () => {
          failures = 0;
          void attempt();
        }
      };
      void attempt();

      return () => {
        live = false;
        clearTimeout(retryTimer);
        window.removeEventListener('online', onOnline);
        if (widgetId !== null) window.turnstile?.remove(widgetId);
        widgetId = null;
        control.current = null;
        pendingSend.current = null;
        setToken(null);
        setFailed(false);
        setQueued(false);
      };
    },
    [locale, action]
  );

  const reset = useCallback(() => {
    setToken(null);
    control.current?.retry();
  }, []);

  const submit = (send: (token: string) => void) => {
    if (token) {
      send(token);
      return;
    }
    pendingSend.current = send;
    setQueued(true);
    if (failed) control.current?.retry();
  };

  return {
    token,
    status,
    queued,
    submit,
    reset,
    widget: (
      <>
        <div ref={attach} className="empty:hidden" />
        {status === 'failed' ? (
          <div className="flex items-center justify-between gap-3">
            <p role="alert" className="text-bpp-small text-bpp-danger-text">
              {copy.captchaLoadFailed}
            </p>
            <Button
              size="sm"
              variant="ghost"
              onClick={() => control.current?.retry()}
            >
              {copy.retry}
            </Button>
          </div>
        ) : status === 'pending' && slow ? (
          <p role="status" className="text-bpp-small text-bpp-text-2">
            {copy.captchaChecking}
          </p>
        ) : null}
      </>
    )
  };
}
