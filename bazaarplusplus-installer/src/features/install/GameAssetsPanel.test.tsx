// @vitest-environment jsdom

import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  it,
  vi
} from 'vite-plus/test';
import { commandClient } from '../../api/commandClient';
import { LocaleProvider } from '../../i18n/LocaleProvider';
import { LOCALE_STORAGE_KEY } from '../../i18n/messages';
import type { CardCatalogStatus } from '../../types/backend';
import { GameAssetsPanel } from './GameAssetsPanel';

vi.mock('../../api/commandClient', () => ({
  commandClient: {
    getCardCatalog: vi.fn(),
    rebuildCardCatalog: vi.fn()
  }
}));

function status(overrides: Partial<CardCatalogStatus> = {}): CardCatalogStatus {
  return {
    revision: null,
    current: false,
    gameFound: true,
    progress: null,
    failed: false,
    lastError: null,
    exportedAtMs: null,
    files: 0,
    bytes: 0,
    ...overrides
  };
}

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  localStorage.setItem(LOCALE_STORAGE_KEY, 'zh');
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
  vi.mocked(commandClient.getCardCatalog).mockReset();
  vi.mocked(commandClient.rebuildCardCatalog).mockReset();
});

afterEach(async () => {
  await act(async () => root.unmount());
  container.remove();
  vi.useRealTimers();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

async function renderPanel(next: CardCatalogStatus) {
  vi.mocked(commandClient.getCardCatalog).mockResolvedValue(next);
  await act(async () => {
    root.render(
      <LocaleProvider>
        <GameAssetsPanel />
      </LocaleProvider>
    );
  });
}

describe('game assets panel', () => {
  it('pauses export polling while hidden and polls once on resume', async () => {
    vi.useFakeTimers();
    const visibility = vi.spyOn(document, 'visibilityState', 'get');
    visibility.mockReturnValue('visible');
    const getCatalog = vi.mocked(commandClient.getCardCatalog);
    await renderPanel(status({ progress: { done: 1, total: 10 } }));
    await act(async () => vi.advanceTimersByTimeAsync(1000));
    expect(getCatalog).toHaveBeenCalledTimes(2);

    visibility.mockReturnValue('hidden');
    document.dispatchEvent(new Event('visibilitychange'));
    await act(async () => vi.advanceTimersByTimeAsync(5000));
    expect(getCatalog).toHaveBeenCalledTimes(2);

    visibility.mockReturnValue('visible');
    await act(async () => {
      document.dispatchEvent(new Event('visibilitychange'));
      window.dispatchEvent(new Event('focus'));
    });
    expect(getCatalog).toHaveBeenCalledTimes(3);
    getCatalog.mockResolvedValue(status({ current: true }));
    await act(async () => vi.advanceTimersByTimeAsync(3000));
    expect(getCatalog).toHaveBeenCalledTimes(4);
  });

  it('renders selectable diagnostic lastError when generation fails', async () => {
    const diagnostic =
      'cannot copy GameData.db from C:\\Users\\test\\GameData.db: sharing violation';
    await renderPanel(
      status({
        failed: true,
        lastError: diagnostic
      })
    );

    const alert = container.querySelector('[role="alert"]');
    expect(alert).not.toBeNull();
    expect(alert?.textContent).toBe(diagnostic);
    expect(alert?.className).toContain('select-text');
  });

  it('hides lastError when generation did not fail', async () => {
    await renderPanel(
      status({
        current: true,
        revision: '0123456789abcdef',
        failed: false,
        lastError: 'stale error should stay hidden'
      })
    );
    expect(container.querySelector('[role="alert"]')).toBeNull();
  });

  it('hides lastError while an export is in progress', async () => {
    vi.useFakeTimers();
    try {
      await renderPanel(
        status({
          failed: true,
          progress: { done: 0, total: 100 },
          lastError: 'previous error while rebuilding'
        })
      );
      expect(container.querySelector('[role="alert"]')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });
});
