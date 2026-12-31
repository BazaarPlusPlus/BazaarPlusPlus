// @vitest-environment jsdom

import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Event as TauriEvent } from '@tauri-apps/api/event';
import { afterEach, describe, expect, it, vi } from 'vite-plus/test';
import { hasTauriRuntime } from '../../api/runtime';
import {
  MAIN_WINDOW_HIDDEN_EVENT,
  observeWindowHidden,
  observeWindowResume,
  restoreTrayRoute
} from './windowActivity';

const windowApi = vi.hoisted(() => ({ onFocusChanged: vi.fn() }));
vi.mock('@tauri-apps/api/window', () => ({
  getCurrentWindow: () => windowApi
}));
const eventApi = vi.hoisted(() => ({ listen: vi.fn() }));
vi.mock('@tauri-apps/api/event', () => eventApi);
vi.mock('../../api/runtime', () => ({ hasTauriRuntime: vi.fn(() => false) }));
afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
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

describe('tray route restoration', () => {
  afterEach(() => {
    delete window.__BPP_RESTORE_ROUTE__;
    window.history.replaceState(null, '', '/');
  });

  it('applies and consumes a valid relative route injected for tray recreation', () => {
    window.__BPP_RESTORE_ROUTE__ = '/history/run-42?tab=battles#summary';
    expect(restoreTrayRoute()).toBe(true);
    expect(window.location.pathname).toBe('/history/run-42');
    expect(window.location.search).toBe('?tab=battles');
    expect(window.location.hash).toBe('#summary');
    expect(window.__BPP_RESTORE_ROUTE__).toBeUndefined();
    expect(restoreTrayRoute()).toBe(false);
  });

  it.each(['', 'stream', '//evil.example/x', 'https://evil.example/x'])(
    'ignores unsafe or non-relative route %j',
    (route) => {
      window.history.replaceState(null, '', '/');
      window.__BPP_RESTORE_ROUTE__ = route;
      expect(restoreTrayRoute()).toBe(false);
      expect(window.location.pathname).toBe('/');
      expect(window.__BPP_RESTORE_ROUTE__).toBeUndefined();
    }
  );
});
