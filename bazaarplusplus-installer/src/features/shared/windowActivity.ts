import { listen } from '@tauri-apps/api/event';
import { getCurrentWindow } from '@tauri-apps/api/window';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';

/** A WebView hidden to the tray may omit `visibilitychange`, so Rust emits `HIDDEN_EVENT`. */
export const MAIN_WINDOW_HIDDEN_EVENT = 'main-window-hidden';

const RESUME_COALESCE_MS = 100;
const LEASE_RELEASE_RETRY_DELAYS_MS = [150, 450];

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
let installedUpdateVersionBoot: string | null = null;
let trayRestoredStreamReadOnly = false;
let routeSyncSequence = 0;

function createDocumentId(): string {
  if (
    typeof crypto !== 'undefined' &&
    typeof crypto.randomUUID === 'function'
  ) {
    return crypto.randomUUID();
  }
  return `doc-${Date.now()}-${Math.random().toString(36).slice(2, 12)}`;
}

const documentId = createDocumentId();

export function currentWindowGeneration(): number {
  if (typeof window === 'undefined') return 1;
  const value = window.__BPP_WINDOW_GENERATION__;
  return typeof value === 'number' && Number.isInteger(value) && value >= 1
    ? value
    : 1;
}

export function currentDocumentId(): string {
  return documentId;
}

export function nextRouteSyncSequence(): number {
  routeSyncSequence += 1;
  return routeSyncSequence;
}

/** Announce a new JS document instance so Rust evicts any orphaned leases from a prior reload. */
export function registerMainWindowDocument(): void {
  if (!hasTauriRuntime()) return;
  void commandClient
    .beginMainWindowDocument(currentWindowGeneration(), documentId)
    .catch(() => undefined);
}

export function shouldSkipStartupUpdateCheck(): boolean {
  return skipStartupUpdateCheckOnBoot;
}

export function installedUpdateVersionOnBoot(): string | null {
  return installedUpdateVersionBoot;
}

export function isTrayRestoredStreamReadOnly(): boolean {
  return trayRestoredStreamReadOnly;
}

export function clearTrayRestoredStreamReadOnly(): void {
  trayRestoredStreamReadOnly = false;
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
  try {
    const leaseId = await commandClient.acquireMainWindowKeepMounted(
      currentWindowGeneration(),
      documentId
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

/** Apply the one-shot restore state injected by Rust when recreating the main window from the tray. */
export function restoreTrayRoute(): boolean {
  skipStartupUpdateCheckOnBoot = false;
  installedUpdateVersionBoot = null;
  trayRestoredStreamReadOnly = false;
  if (typeof window === 'undefined') return false;
  const state = window.__BPP_RESTORE_STATE__;
  delete window.__BPP_RESTORE_STATE__;
  if (!state || typeof state !== 'object') {
    return false;
  }
  skipStartupUpdateCheckOnBoot = state.skipStartupUpdateCheck;
  installedUpdateVersionBoot =
    typeof state.installedUpdateVersion === 'string' &&
    state.installedUpdateVersion.length > 0
      ? state.installedUpdateVersion
      : null;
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
