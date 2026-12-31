import { listen } from '@tauri-apps/api/event';
import { getCurrentWindow } from '@tauri-apps/api/window';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';

/** A WebView hidden to the tray may omit `visibilitychange`, so Rust emits `HIDDEN_EVENT`. */
export const MAIN_WINDOW_HIDDEN_EVENT = 'main-window-hidden';

const RESUME_COALESCE_MS = 100;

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

let skipStartupUpdateCheckOnBoot = false;
let trayRestoredStreamReadOnly = false;
const routeSyncSeqByGeneration = new Map<number, number>();

export function currentWindowGeneration(): number {
  if (typeof window === 'undefined') return 1;
  const value = window.__BPP_WINDOW_GENERATION__;
  return typeof value === 'number' && Number.isInteger(value) && value >= 1
    ? value
    : 1;
}

/** Monotonic route-sync sequence that survives same-generation WebView reloads. */
export function nextRouteSyncSequence(generation: number): number {
  const storageKey = `__bpp_route_sync_seq_${generation}`;
  let previous = routeSyncSeqByGeneration.get(generation) ?? 0;
  try {
    const stored = Number(window.sessionStorage.getItem(storageKey) ?? '0');
    if (Number.isInteger(stored) && stored > previous) {
      previous = stored;
    }
  } catch {
    // Ignore storage access restrictions and keep the in-memory counter.
  }
  const next = previous + 1;
  routeSyncSeqByGeneration.set(generation, next);
  try {
    window.sessionStorage.setItem(storageKey, String(next));
  } catch {
    // Ignore storage write failures.
  }
  return next;
}

export function shouldSkipStartupUpdateCheck(): boolean {
  return skipStartupUpdateCheckOnBoot;
}

export function isTrayRestoredStreamReadOnly(): boolean {
  return trayRestoredStreamReadOnly;
}

export function clearTrayRestoredStreamReadOnly(): void {
  trayRestoredStreamReadOnly = false;
}

/** Acquire a Rust-confirmed keep-mounted lease before starting an uninterruptible operation. */
export async function acquireMainWindowKeepMountedLease(): Promise<
  (() => void) | null
> {
  if (!hasTauriRuntime()) return () => undefined;
  try {
    const leaseId = await commandClient.acquireMainWindowKeepMounted(
      currentWindowGeneration()
    );
    let released = false;
    return () => {
      if (released) return;
      released = true;
      void commandClient
        .releaseMainWindowKeepMounted(leaseId)
        .catch(() => undefined);
    };
  } catch {
    return null;
  }
}

/** Apply the one-shot restore state injected by Rust when recreating the main window from the tray. */
export function restoreTrayRoute(): boolean {
  skipStartupUpdateCheckOnBoot = false;
  trayRestoredStreamReadOnly = false;
  if (typeof window === 'undefined') return false;
  const state = window.__BPP_RESTORE_STATE__;
  delete window.__BPP_RESTORE_STATE__;
  if (!state || typeof state !== 'object') {
    return false;
  }
  skipStartupUpdateCheckOnBoot = state.skipStartupUpdateCheck;
  trayRestoredStreamReadOnly = state.streamReadOnlyOnMount;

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
