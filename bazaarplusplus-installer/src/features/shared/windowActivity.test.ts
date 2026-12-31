// @vitest-environment jsdom

import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { runInNewContext } from 'node:vm';
import { act, createElement } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter, useLocation } from 'react-router-dom';
import type { Event as TauriEvent } from '@tauri-apps/api/event';
import { afterEach, describe, expect, it, vi } from 'vite-plus/test';
import { hasTauriRuntime } from '../../api/runtime';
import {
  acquireMainWindowKeepMountedLease,
  clearTrayRestoredStreamReadOnly,
  currentWindowGeneration,
  isTrayRestoredStreamReadOnly,
  MAIN_WINDOW_HIDDEN_EVENT,
  nextRouteSyncSequence,
  observeWindowHidden,
  observeWindowResume,
  restoreTrayRoute,
  shouldSkipStartupUpdateCheck
} from './windowActivity';

const windowApi = vi.hoisted(() => ({ onFocusChanged: vi.fn() }));
vi.mock('@tauri-apps/api/window', () => ({
  getCurrentWindow: () => windowApi
}));
const eventApi = vi.hoisted(() => ({ listen: vi.fn() }));
vi.mock('@tauri-apps/api/event', () => eventApi);
const commandApi = vi.hoisted(() => ({
  acquireMainWindowKeepMounted: vi.fn(),
  releaseMainWindowKeepMounted: vi.fn()
}));
vi.mock('../../api/commandClient', () => ({ commandClient: commandApi }));
vi.mock('../../api/runtime', () => ({ hasTauriRuntime: vi.fn(() => false) }));
afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  commandApi.acquireMainWindowKeepMounted.mockReset();
  commandApi.releaseMainWindowKeepMounted.mockReset();
  vi.mocked(hasTauriRuntime).mockReturnValue(false);
});

function dispatch(event: string) {
  const target = event === 'focus' ? window : document;
  target.dispatchEvent(new Event(event));
}

describe('window resume', () => {
  it('falls back to browser focus if native registration fails', async () => {
    vi.mocked(hasTauriRuntime).mockReturnValue(true);
    windowApi.onFocusChanged.mockRejectedValue(
      new Error('listener unavailable')
    );
    const resumed = vi.fn();
    const dispose = observeWindowResume(resumed);
    await Promise.resolve();
    await Promise.resolve();
    window.dispatchEvent(new Event('focus'));
    expect(resumed).toHaveBeenCalledOnce();
    dispose();
    window.dispatchEvent(new Event('focus'));
    expect(resumed).toHaveBeenCalledOnce();
  });

  it.each([
    { events: ['focus'] },
    { events: ['visibilitychange'] },
    { events: ['focus', 'visibilitychange'] },
    { events: ['visibilitychange', 'focus'] }
  ])('reports one resume for $events within 100 ms', ({ events }) => {
    const [first, second] = events;
    vi.useFakeTimers();
    vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
    const resumed = vi.fn();
    const dispose = observeWindowResume(resumed);
    dispatch(first);
    expect(resumed).toHaveBeenCalledOnce();
    vi.advanceTimersByTime(99);
    if (second) dispatch(second);
    vi.advanceTimersByTime(101);
    expect(resumed).toHaveBeenCalledOnce();
    dispose();
    dispatch(first);
    expect(resumed).toHaveBeenCalledOnce();
  });

  it('reports distinct resumes more than 100 ms apart', () => {
    vi.useFakeTimers();
    const resumed = vi.fn();
    const dispose = observeWindowResume(resumed);
    window.dispatchEvent(new Event('focus'));
    vi.advanceTimersByTime(101);
    window.dispatchEvent(new Event('focus'));
    expect(resumed).toHaveBeenCalledTimes(2);
    dispose();
  });

  it('uses native focus and releases a listener whose registration finishes after disposal', async () => {
    vi.useFakeTimers();
    vi.mocked(hasTauriRuntime).mockReturnValue(true);
    let focused!: (event: TauriEvent<boolean>) => void;
    let registered!: (stop: () => void) => void;
    windowApi.onFocusChanged.mockImplementation((callback: typeof focused) => {
      focused = callback;
      return new Promise<() => void>((resolve) => {
        registered = resolve;
      });
    });
    const resumed = vi.fn();
    const dispose = observeWindowResume(resumed);
    focused({ event: 'tauri://blur', id: 1, payload: false });
    expect(resumed).not.toHaveBeenCalled();
    focused({ event: 'tauri://focus', id: 1, payload: true });
    expect(resumed).toHaveBeenCalledOnce();
    // A single restore may report both native focus and visibility.
    const visibility = vi.spyOn(document, 'visibilityState', 'get');
    visibility.mockReturnValue('visible');
    document.dispatchEvent(new Event('visibilitychange'));
    expect(resumed).toHaveBeenCalledOnce();
    dispose();
    focused({ event: 'tauri://focus', id: 1, payload: true });
    document.dispatchEvent(new Event('visibilitychange'));
    const stopped = vi.fn();
    registered(stopped);
    await Promise.resolve();
    expect(stopped).toHaveBeenCalledOnce();
    expect(resumed).toHaveBeenCalledOnce();
  });

  it('names the event the native side emits after hiding to the tray', () => {
    const native = readFileSync(
      join(__dirname, '../../../src-tauri/src/main_window.rs'),
      'utf8'
    );
    expect(native).toContain(
      `HIDDEN_EVENT: &str = "${MAIN_WINDOW_HIDDEN_EVENT}";`
    );
  });
});

describe('window hidden', () => {
  it('reports the native hide-to-tray event and a hidden page until disposal', async () => {
    vi.mocked(hasTauriRuntime).mockReturnValue(true);
    let announce!: () => void;
    const stop = vi.fn();
    eventApi.listen.mockImplementation(
      (event: string, callback: () => void) => {
        expect(event).toBe(MAIN_WINDOW_HIDDEN_EVENT);
        announce = callback;
        return Promise.resolve(stop);
      }
    );
    const hidden = vi.fn();
    const dispose = observeWindowHidden(hidden);
    await Promise.resolve();
    announce();
    expect(hidden).toHaveBeenCalledOnce();

    const visibility = vi.spyOn(document, 'visibilityState', 'get');
    visibility.mockReturnValue('visible');
    document.dispatchEvent(new Event('visibilitychange'));
    expect(hidden).toHaveBeenCalledOnce();
    visibility.mockReturnValue('hidden');
    document.dispatchEvent(new Event('visibilitychange'));
    expect(hidden).toHaveBeenCalledTimes(2);

    dispose();
    expect(stop).toHaveBeenCalledOnce();
    announce();
    document.dispatchEvent(new Event('visibilitychange'));
    expect(hidden).toHaveBeenCalledTimes(2);
  });

  it('releases a native listener whose registration finishes after disposal', async () => {
    vi.mocked(hasTauriRuntime).mockReturnValue(true);
    let registered!: (stop: () => void) => void;
    eventApi.listen.mockImplementation(
      () =>
        new Promise<() => void>((resolve) => {
          registered = resolve;
        })
    );
    const dispose = observeWindowHidden(vi.fn());
    dispose();
    const stopped = vi.fn();
    registered(stopped);
    await Promise.resolve();
    expect(stopped).toHaveBeenCalledOnce();
  });
});

describe('tray route restoration and leases', () => {
  afterEach(() => {
    delete window.__BPP_RESTORE_STATE__;
    delete window.__BPP_WINDOW_GENERATION__;
    window.sessionStorage.clear();
    window.history.replaceState(null, '', '/');
    restoreTrayRoute();
  });

  it('applies route, historySearch location state, and one-shot flags for BrowserRouter', () => {
    window.__BPP_WINDOW_GENERATION__ = 4;
    window.__BPP_RESTORE_STATE__ = {
      route: '/history/run-42?tab=battles#summary',
      historySearch: '?hero=Mak&page=3',
      skipStartupUpdateCheck: true,
      streamReadOnlyOnMount: true
    };
    expect(currentWindowGeneration()).toBe(4);
    expect(restoreTrayRoute()).toBe(true);
    expect(window.location.pathname).toBe('/history/run-42');
    expect(window.location.search).toBe('?tab=battles');
    expect(window.location.hash).toBe('#summary');
    expect(shouldSkipStartupUpdateCheck()).toBe(true);
    expect(isTrayRestoredStreamReadOnly()).toBe(true);
    expect(window.__BPP_RESTORE_STATE__).toBeUndefined();

    (
      globalThis as unknown as { IS_REACT_ACT_ENVIRONMENT?: boolean }
    ).IS_REACT_ACT_ENVIRONMENT = true;
    let capturedLocation: { pathname: string; state: unknown } | null = null;
    function LocationProbe() {
      const loc = useLocation();
      capturedLocation = { pathname: loc.pathname, state: loc.state };
      return null;
    }
    const container = document.createElement('div');
    document.body.appendChild(container);
    const root = createRoot(container);
    try {
      act(() => {
        root.render(
          createElement(BrowserRouter, null, createElement(LocationProbe))
        );
      });
      expect(capturedLocation).toEqual({
        pathname: '/history/run-42',
        state: { historySearch: '?hero=Mak&page=3' }
      });
    } finally {
      act(() => {
        root.unmount();
      });
      container.remove();
    }

    clearTrayRestoredStreamReadOnly();
    expect(isTrayRestoredStreamReadOnly()).toBe(false);
    expect(restoreTrayRoute()).toBe(false);
    expect(shouldSkipStartupUpdateCheck()).toBe(false);
  });

  it.each(['', 'stream', '//evil.example/x', 'https://evil.example/x'])(
    'ignores unsafe or non-relative route %j',
    (route) => {
      window.history.replaceState(null, '', '/');
      window.__BPP_RESTORE_STATE__ = {
        route,
        historySearch: null,
        skipStartupUpdateCheck: false,
        streamReadOnlyOnMount: false
      };
      expect(restoreTrayRoute()).toBe(false);
      expect(window.location.pathname).toBe('/');
      expect(window.__BPP_RESTORE_STATE__).toBeUndefined();
    }
  );

  it('keeps route sync sequence monotonic across same-generation reloads', () => {
    const first = nextRouteSyncSequence(7);
    const second = nextRouteSyncSequence(7);
    expect(second).toBe(first + 1);
    // Simulate reload by seeding a higher persisted sequence in sessionStorage.
    window.sessionStorage.setItem('__bpp_route_sync_seq_7', '41');
    expect(nextRouteSyncSequence(7)).toBe(42);
  });

  it('executes the native sessionStorage-guarded init script once on top frame and skips reloads and iframes', () => {
    const native = readFileSync(
      join(__dirname, '../../../src-tauri/src/main_window.rs'),
      'utf8'
    );
    expect(native).toContain('if (window === window.top)');
    expect(native).toContain('__bpp_tray_restore_consumed_');

    const generation = 3;
    const consumedKey = `__bpp_tray_restore_consumed_${generation}`;
    const payload = JSON.stringify({
      route: '/stream',
      historySearch: null,
      skipStartupUpdateCheck: true,
      streamReadOnlyOnMount: true
    });
    const script =
      `if (window === window.top) { ` +
      `window.__BPP_WINDOW_GENERATION__ = ${generation}; ` +
      `try { ` +
      `if (!window.sessionStorage.getItem("${consumedKey}")) { ` +
      `window.sessionStorage.setItem("${consumedKey}", "1"); ` +
      `window.__BPP_RESTORE_STATE__ = ${payload}; ` +
      `} ` +
      `} catch (_e) { ` +
      `window.__BPP_RESTORE_STATE__ = ${payload}; ` +
      `} ` +
      `}`;

    const storage = new Map<string, string>();
    const fakeStorage = {
      getItem: (k: string) => storage.get(k) ?? null,
      setItem: (k: string, v: string) => {
        storage.set(k, v);
      }
    };
    const run = (win: Record<string, unknown>) =>
      runInNewContext(script, { window: win });

    // Subframe (iframe): must not touch generation or restore state.
    const iframeWindow: Record<string, unknown> = {
      top: {},
      sessionStorage: fakeStorage
    };
    run(iframeWindow);
    expect(iframeWindow.__BPP_WINDOW_GENERATION__).toBeUndefined();
    expect(iframeWindow.__BPP_RESTORE_STATE__).toBeUndefined();

    // First load of top frame: injects generation + restore state once.
    const topWindow: Record<string, unknown> = { sessionStorage: fakeStorage };
    topWindow.top = topWindow;
    run(topWindow);
    expect(topWindow.__BPP_WINDOW_GENERATION__).toBe(3);
    expect(topWindow.__BPP_RESTORE_STATE__).toMatchObject({
      route: '/stream',
      streamReadOnlyOnMount: true
    });

    // Reload in the same recreated WebView: keeps generation, skips stale route replay.
    delete topWindow.__BPP_RESTORE_STATE__;
    run(topWindow);
    expect(topWindow.__BPP_WINDOW_GENERATION__).toBe(3);
    expect(topWindow.__BPP_RESTORE_STATE__).toBeUndefined();
  });

  it('acquires and idempotently releases native keep-mounted leases and returns null on rejection', async () => {
    vi.mocked(hasTauriRuntime).mockReturnValue(true);
    window.__BPP_WINDOW_GENERATION__ = 5;
    commandApi.acquireMainWindowKeepMounted.mockResolvedValueOnce(99);
    commandApi.releaseMainWindowKeepMounted.mockResolvedValue(undefined);

    const release = await acquireMainWindowKeepMountedLease();
    expect(commandApi.acquireMainWindowKeepMounted).toHaveBeenCalledWith(5);
    expect(release).not.toBeNull();
    release?.();
    release?.();
    expect(commandApi.releaseMainWindowKeepMounted).toHaveBeenCalledTimes(1);
    expect(commandApi.releaseMainWindowKeepMounted).toHaveBeenCalledWith(99);

    commandApi.acquireMainWindowKeepMounted.mockRejectedValueOnce(
      new Error('main window is closing or stale')
    );
    await expect(acquireMainWindowKeepMountedLease()).resolves.toBeNull();
  });
});
