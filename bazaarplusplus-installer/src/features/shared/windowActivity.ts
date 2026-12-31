import { listen } from '@tauri-apps/api/event';
import { getCurrentWindow } from '@tauri-apps/api/window';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
import type { MainWindowBootState } from '../../types/generated/commands';

/** A WebView hidden to the tray may omit `visibilitychange`, so Rust emits `HIDDEN_EVENT`. */
export const MAIN_WINDOW_HIDDEN_EVENT = 'main-window-hidden';

const RESUME_COALESCE_MS = 100;
const BOOT_RETRY_DELAYS_MS = [100, 250];
const LEASE_RELEASE_RETRY_DELAYS_MS = [150, 450];
const TERMINAL_WINDOW_ERROR =
  /\b(closing|stale|mismatch|no active document)\b/i;

const noop: () => void = () => undefined;

/** Release registrations that finish after disposal so they cannot leak listeners. */
function nativeListener(
  register: () => Promise<() => void>,
  onFailure: () => void = noop
): () => void {
  let active = true;
  let stop: (() => void) | undefined;
  void register()
    .then((registered) => {
      if (active) stop = registered;
      else registered();
    })
    .catch(() => {
      if (active) onFailure();
    });
  return () => {
    active = false;
    stop?.();
  };
}

/** An uncovered macOS window can become visible without gaining focus. */
export function observeWindowResume(onResume: () => void): () => void {
  let active = true;
  let lastResume = -Infinity;
  const resume = () => {
    const now = performance.now();
    if (!active || now - lastResume < RESUME_COALESCE_MS) return;
    lastResume = now;
    onResume();
  };
  const visibilityChanged = () => {
    if (document.visibilityState === 'visible') resume();
  };
  const observeDomFocus = () => window.addEventListener('focus', resume);
  document.addEventListener('visibilitychange', visibilityChanged);
  let stopNative = noop;
  if (hasTauriRuntime()) {
    stopNative = nativeListener(
      () =>
        getCurrentWindow().onFocusChanged(({ payload: focused }) => {
          if (focused) resume();
        }),
      observeDomFocus
    );
  } else {
    observeDomFocus();
  }
  return () => {
    active = false;
    window.removeEventListener('focus', resume);
    document.removeEventListener('visibilitychange', visibilityChanged);
    stopNative();
  };
}

export function observeWindowHidden(onHidden: () => void): () => void {
  let active = true;
  const hidden = () => {
    if (active) onHidden();
  };
  const visibilityChanged = () => {
    if (document.visibilityState === 'hidden') hidden();
  };
  document.addEventListener('visibilitychange', visibilityChanged);
  const stopNative = hasTauriRuntime()
    ? nativeListener(() => listen(MAIN_WINDOW_HIDDEN_EVENT, hidden))
    : noop;
  return () => {
    active = false;
    document.removeEventListener('visibilitychange', visibilityChanged);
    stopNative();
  };
}

let routeSyncSequence = 0;
let bootStatePromise: Promise<MainWindowBootState | null> | null = null;
let cachedBootState: MainWindowBootState | null = null;
let streamReadOnlyCleared = false;

export function currentWindowGeneration(): number {
  if (typeof window === 'undefined') return 1;
  const value = window.__BPP_WINDOW_GENERATION__;
  return typeof value === 'number' && Number.isInteger(value) && value >= 1
    ? value
    : 1;
}

export function nextRouteSyncSequence(): number {
  routeSyncSequence += 1;
  return routeSyncSequence;
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

async function fetchBootStateWithRetry(
  generation: number
): Promise<MainWindowBootState | null> {
  for (let attempt = 0; attempt <= BOOT_RETRY_DELAYS_MS.length; attempt += 1) {
    try {
      const state = await commandClient.beginMainWindowDocument(generation);
      cachedBootState = streamReadOnlyCleared
        ? { ...state, streamReadOnlyOnMount: false }
        : state;
      return cachedBootState;
    } catch (error) {
      if (TERMINAL_WINDOW_ERROR.test(errorMessage(error))) {
        return null;
      }
      const delayMs = BOOT_RETRY_DELAYS_MS[attempt];
      if (delayMs === undefined) {
        return null;
      }
      await new Promise<void>((resolve) => {
        globalThis.setTimeout(resolve, delayMs);
      });
    }
  }
  return null;
}

/** Register this JS document with Rust and fetch live process boot state (survives reloads). */
export function registerMainWindowDocument(): Promise<MainWindowBootState | null> {
  if (!hasTauriRuntime()) return Promise.resolve(null);
  if (cachedBootState !== null) return Promise.resolve(cachedBootState);
  bootStatePromise ??= fetchBootStateWithRetry(currentWindowGeneration()).then(
    (state) => {
      if (state === null) {
        // Never permanently poison the document after a failed boot registration.
        bootStatePromise = null;
      }
      return state;
    }
  );
  return bootStatePromise;
}

export function awaitMainWindowBootState(): Promise<MainWindowBootState | null> {
  if (!hasTauriRuntime()) return Promise.resolve(null);
  if (cachedBootState !== null) return Promise.resolve(cachedBootState);
  return registerMainWindowDocument().then((state) =>
    state ? cachedBootState : null
  );
}

export function installedUpdateVersionOnBoot(): string | null {
  return cachedBootState?.installedUpdateVersion ?? null;
}

export function clearTrayRestoredStreamReadOnly(): void {
  streamReadOnlyCleared = true;
  if (cachedBootState) {
    cachedBootState = { ...cachedBootState, streamReadOnlyOnMount: false };
  }
}

/** Test-only reset for module-level boot state cache. */
export function resetMainWindowBootStateForTest(): void {
  bootStatePromise = null;
  cachedBootState = null;
  streamReadOnlyCleared = false;
  routeSyncSequence = 0;
}

function releaseLeaseWithRetry(leaseId: number, attempt = 0): void {
  void commandClient.releaseMainWindowKeepMounted(leaseId).catch(() => {
    const delayMs = LEASE_RELEASE_RETRY_DELAYS_MS[attempt];
    if (delayMs === undefined) return;
    globalThis.setTimeout(
      () => releaseLeaseWithRetry(leaseId, attempt + 1),
      delayMs
    );
  });
}

/** Acquire a Rust-confirmed keep-mounted lease before starting an uninterruptible operation. */
export async function acquireMainWindowKeepMountedLease(): Promise<
  (() => void) | null
> {
  if (!hasTauriRuntime()) return () => undefined;
  const boot = await awaitMainWindowBootState();
  if (!boot) return null;
  try {
    const leaseId = await commandClient.acquireMainWindowKeepMounted(
      currentWindowGeneration(),
      boot.documentId
    );
    let releaseRequested = false;
    return () => {
      if (releaseRequested) return;
      releaseRequested = true;
      releaseLeaseWithRetry(leaseId);
    };
  } catch {
    return null;
  }
}

/** Apply the one-shot route/history seed injected by Rust when recreating the main window. */
export function restoreTrayRoute(): boolean {
  if (typeof window === 'undefined') return false;
  const state = window.__BPP_RESTORE_STATE__;
  delete window.__BPP_RESTORE_STATE__;
  if (!state || typeof state !== 'object') {
    return false;
  }

  const route = state.route;
  if (
    typeof route !== 'string' ||
    !route.startsWith('/') ||
    route.startsWith('//')
  ) {
    return false;
  }
  const historySearch =
    typeof state.historySearch === 'string' && state.historySearch.length > 0
      ? state.historySearch
      : null;
  const current =
    window.location.pathname + window.location.search + window.location.hash;
  if (route === current && historySearch === null) return false;
  const historyState =
    historySearch !== null
      ? { usr: { historySearch }, key: 'bpp-restore', idx: 0 }
      : null;
  window.history.replaceState(historyState, '', route);
  return true;
}
