import { listen } from '@tauri-apps/api/event';
import { getCurrentWindow } from '@tauri-apps/api/window';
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

/** Apply the route injected by Rust when recreating the main window from the tray. */
export function restoreTrayRoute(): boolean {
  if (typeof window === 'undefined') return false;
  const route = window.__BPP_RESTORE_ROUTE__;
  delete window.__BPP_RESTORE_ROUTE__;
  if (
    typeof route !== 'string' ||
    !route.startsWith('/') ||
    route.startsWith('//')
  ) {
    return false;
  }
  const current =
    window.location.pathname + window.location.search + window.location.hash;
  if (route === current) return false;
  window.history.replaceState(null, '', route);
  return true;
}
