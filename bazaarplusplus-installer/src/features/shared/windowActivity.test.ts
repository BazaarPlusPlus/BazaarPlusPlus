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
  awaitMainWindowBootState,
  clearTrayRestoredStreamReadOnly,
  currentWindowGeneration,
  installedUpdateVersionOnBoot,
  MAIN_WINDOW_HIDDEN_EVENT,
  nextRouteSyncSequence,
  observeWindowHidden,
  observeWindowResume,
  registerMainWindowDocument,
  resetMainWindowBootStateForTest,
  restoreTrayRoute
} from './windowActivity';

const windowApi = vi.hoisted(() => ({ onFocusChanged: vi.fn() }));
vi.mock('@tauri-apps/api/window', () => ({
  getCurrentWindow: () => windowApi
}));
const eventApi = vi.hoisted(() => ({ listen: vi.fn() }));
vi.mock('@tauri-apps/api/event', () => eventApi);
const commandApi = vi.hoisted(() => ({
  beginMainWindowDocument: vi.fn(),
  acquireMainWindowKeepMounted: vi.fn(),
  releaseMainWindowKeepMounted: vi.fn()
}));
vi.mock('../../api/commandClient', () => ({ commandClient: commandApi }));
vi.mock('../../api/runtime', () => ({ hasTauriRuntime: vi.fn(() => false) }));
afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  commandApi.beginMainWindowDocument.mockReset();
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
    resetMainWindowBootStateForTest();
    restoreTrayRoute();
  });

  it('applies one-shot route and historySearch location state for BrowserRouter', () => {
    window.__BPP_WINDOW_GENERATION__ = 4;
    window.__BPP_RESTORE_STATE__ = {
      route: '/history/run-42?tab=battles#summary',
      historySearch: '?hero=Mak&page=3'
    };
    expect(currentWindowGeneration()).toBe(4);
    expect(restoreTrayRoute()).toBe(true);
    expect(window.location.pathname).toBe('/history/run-42');
    expect(window.location.search).toBe('?tab=battles');
    expect(window.location.hash).toBe('#summary');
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

    expect(restoreTrayRoute()).toBe(false);
  });

  it.each(['', 'stream', '//evil.example/x', 'https://evil.example/x'])(
    'ignores unsafe or non-relative route %j',
    (route) => {
      window.history.replaceState(null, '', '/');
      window.__BPP_RESTORE_STATE__ = {
        route,
        historySearch: null
      };
      expect(restoreTrayRoute()).toBe(false);
      expect(window.location.pathname).toBe('/');
      expect(window.__BPP_RESTORE_STATE__).toBeUndefined();
    }
  );

  it('registers ordered document boot state from Rust, clears stream read-only on leave, and increments sequences', async () => {
    vi.mocked(hasTauriRuntime).mockReturnValue(true);
    window.__BPP_WINDOW_GENERATION__ = 6;
    commandApi.beginMainWindowDocument.mockResolvedValueOnce({
      documentId: 12,
      skipStartupUpdateCheck: true,
      installedUpdateVersion: '7.2.0',
      streamReadOnlyOnMount: true,
      updaterInProgress: false,
      updaterInstallingVersion: null
    });
    const boot = await registerMainWindowDocument();
    expect(commandApi.beginMainWindowDocument).toHaveBeenCalledOnce();
    expect(commandApi.beginMainWindowDocument).toHaveBeenCalledWith(6);
    expect(boot).toEqual({
      documentId: 12,
      skipStartupUpdateCheck: true,
      installedUpdateVersion: '7.2.0',
      streamReadOnlyOnMount: true,
      updaterInProgress: false,
      updaterInstallingVersion: null
    });
    expect(installedUpdateVersionOnBoot()).toBe('7.2.0');

    clearTrayRestoredStreamReadOnly();
    expect((await awaitMainWindowBootState())?.streamReadOnlyOnMount).toBe(
      false
    );

    const first = nextRouteSyncSequence();
    const second = nextRouteSyncSequence();
    expect(second).toBe(first + 1);
  });

  it('recovers from transient boot registration failure without permanently poisoning leases', async () => {
    vi.useFakeTimers();
    vi.mocked(hasTauriRuntime).mockReturnValue(true);
    window.__BPP_WINDOW_GENERATION__ = 2;
    commandApi.beginMainWindowDocument
      .mockRejectedValueOnce(new Error('transient ipc timeout'))
      .mockResolvedValueOnce({
        documentId: 19,
        skipStartupUpdateCheck: false,
        installedUpdateVersion: null,
        streamReadOnlyOnMount: false,
        updaterInProgress: false,
        updaterInstallingVersion: null
      });
    commandApi.acquireMainWindowKeepMounted.mockResolvedValueOnce(55);

    const bootPromise = awaitMainWindowBootState();
    await vi.advanceTimersByTimeAsync(100);
    await expect(bootPromise).resolves.toMatchObject({ documentId: 19 });

    const release = await acquireMainWindowKeepMountedLease();
    expect(release).not.toBeNull();
    expect(commandApi.acquireMainWindowKeepMounted).toHaveBeenCalledWith(2, 19);

    // Exhausted transient failure clears the cached promise so a later attempt can succeed.
    resetMainWindowBootStateForTest();
    commandApi.beginMainWindowDocument
      .mockRejectedValueOnce(new Error('busy 1'))
      .mockRejectedValueOnce(new Error('busy 2'))
      .mockRejectedValueOnce(new Error('busy 3'))
      .mockResolvedValueOnce({
        documentId: 20,
        skipStartupUpdateCheck: false,
        installedUpdateVersion: null,
        streamReadOnlyOnMount: false,
        updaterInProgress: false,
        updaterInstallingVersion: null
      });
    const failedBoot = awaitMainWindowBootState();
    await vi.advanceTimersByTimeAsync(400);
    await expect(failedBoot).resolves.toBeNull();
    await expect(awaitMainWindowBootState()).resolves.toMatchObject({
      documentId: 20
    });
  });

  it('executes the real production main_window_init.js once on top frame and skips reloads, iframes, and storage failures', () => {
    const template = readFileSync(
      join(__dirname, '../../../src-tauri/src/main_window_init.js'),
      'utf8'
    );

    const generation = 3;
    const payload = JSON.stringify({
      route: '/stream',
      historySearch: null
    });
    const script = template
      .replace('/*__BPP_GEN__*/ 0', String(generation))
      .replace('/*__BPP_STATE__*/ null', payload);
    expect(script).not.toContain('__BPP_GEN__');
    expect(script).not.toContain('__BPP_STATE__');
    const run = (win: Record<string, unknown>) =>
      runInNewContext(script, { window: win });

    // Subframe (iframe): must not touch generation, storage, or restore state.
    const iframeStorage = new Map<string, string>();
    const iframeWindow: Record<string, unknown> = {
      top: {},
      name: '',
      sessionStorage: {
        getItem: (k: string) => iframeStorage.get(k) ?? null,
        setItem: (k: string, v: string) => {
          iframeStorage.set(k, v);
        }
      }
    };
    run(iframeWindow);
    expect(iframeWindow.__BPP_WINDOW_GENERATION__).toBeUndefined();
    expect(iframeWindow.__BPP_RESTORE_STATE__).toBeUndefined();
    expect(iframeStorage.size).toBe(0);

    // Top frame with working sessionStorage: injects once, skips on reload.
    const storage = new Map<string, string>();
    const topWindow: Record<string, unknown> = {
      name: '',
      sessionStorage: {
        getItem: (k: string) => storage.get(k) ?? null,
        setItem: (k: string, v: string) => {
          storage.set(k, v);
        }
      }
    };
    topWindow.top = topWindow;
    run(topWindow);
    expect(topWindow.__BPP_WINDOW_GENERATION__).toBe(3);
    expect(topWindow.__BPP_RESTORE_STATE__).toEqual({
      route: '/stream',
      historySearch: null
    });
    delete topWindow.__BPP_RESTORE_STATE__;
    run(topWindow);
    expect(topWindow.__BPP_WINDOW_GENERATION__).toBe(3);
    expect(topWindow.__BPP_RESTORE_STATE__).toBeUndefined();

    // Top frame with disabled/throwing sessionStorage: window.name fallback prevents reload replay.
    const noStorageWindow: Record<string, unknown> = {
      name: '',
      sessionStorage: {
        getItem: () => {
          throw new Error('SecurityError');
        },
        setItem: () => {
          throw new Error('SecurityError');
        }
      }
    };
    noStorageWindow.top = noStorageWindow;
    run(noStorageWindow);
    expect(noStorageWindow.__BPP_WINDOW_GENERATION__).toBe(3);
    expect(noStorageWindow.__BPP_RESTORE_STATE__).toEqual({
      route: '/stream',
      historySearch: null
    });
    delete noStorageWindow.__BPP_RESTORE_STATE__;
    run(noStorageWindow);
    expect(noStorageWindow.__BPP_WINDOW_GENERATION__).toBe(3);
    expect(noStorageWindow.__BPP_RESTORE_STATE__).toBeUndefined();
  });

  it('acquires leases with Rust document id, retries release IPC on failure, and returns null when registration or lease fails', async () => {
    vi.useFakeTimers();
    vi.mocked(hasTauriRuntime).mockReturnValue(true);
    window.__BPP_WINDOW_GENERATION__ = 5;
    commandApi.beginMainWindowDocument.mockResolvedValueOnce({
      documentId: 17,
      skipStartupUpdateCheck: false,
      installedUpdateVersion: null,
      streamReadOnlyOnMount: false,
      updaterInProgress: false,
      updaterInstallingVersion: null
    });
    commandApi.acquireMainWindowKeepMounted.mockResolvedValueOnce(99);
    commandApi.releaseMainWindowKeepMounted
      .mockRejectedValueOnce(new Error('transient ipc failure'))
      .mockResolvedValueOnce(null);

    const release = await acquireMainWindowKeepMountedLease();
    expect(commandApi.acquireMainWindowKeepMounted).toHaveBeenCalledWith(5, 17);
    expect(release).not.toBeNull();
    release?.();
    release?.();
    expect(commandApi.releaseMainWindowKeepMounted).toHaveBeenCalledTimes(1);
    await Promise.resolve();
    await vi.advanceTimersByTimeAsync(150);
    expect(commandApi.releaseMainWindowKeepMounted).toHaveBeenCalledTimes(2);
    expect(commandApi.releaseMainWindowKeepMounted).toHaveBeenLastCalledWith(
      99
    );

    commandApi.acquireMainWindowKeepMounted.mockRejectedValueOnce(
      new Error('main window is closing or stale')
    );
    await expect(acquireMainWindowKeepMountedLease()).resolves.toBeNull();

    // Failed document registration also rejects lease acquisition cleanly.
    resetMainWindowBootStateForTest();
    commandApi.beginMainWindowDocument.mockRejectedValueOnce(
      new Error('main window is closing')
    );
    await expect(acquireMainWindowKeepMountedLease()).resolves.toBeNull();
  });
});
