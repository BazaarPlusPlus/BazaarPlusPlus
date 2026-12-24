// @vitest-environment jsdom

import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, expect, it, vi } from 'vite-plus/test';
import { commandClient } from '../api/commandClient';
import { defaultCropSettings } from '../api/previewDefaults';
import { LocaleProvider } from '../i18n/LocaleProvider';
import { LOCALE_STORAGE_KEY } from '../i18n/messages';
import { ToastProvider } from '../components/ui/Toast';
import { streamIdle, streamRunning } from '../test-fixtures/shell/fixtures';
import { overlayV2Url } from '../overlay-v2/options';
import Stream from './Stream';

vi.mock('../api/commandClient', () => ({
  commandClient: {
    ensureStreamSession: vi.fn(),
    getOverlaySettings: vi.fn(),
    saveOverlayV2Settings: vi.fn(),
    setAppLocale: vi.fn()
  }
}));
let root: Root;
let container: HTMLDivElement;
const writeText = vi.fn(async (_text: string) => {});
beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  vi.stubGlobal('navigator', { clipboard: { writeText } });
  localStorage.setItem(LOCALE_STORAGE_KEY, 'zh');
  vi.mocked(commandClient.getOverlaySettings).mockResolvedValue(
    defaultCropSettings
  );
  vi.mocked(commandClient.saveOverlayV2Settings).mockImplementation(
    async (v2) => ({
      ...defaultCropSettings,
      v2
    })
  );
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
});
afterEach(async () => {
  await act(async () => root.unmount());
  container.remove();
  localStorage.clear();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  writeText.mockClear();
});

async function render(status: typeof streamRunning) {
  vi.mocked(commandClient.ensureStreamSession).mockResolvedValue(status);
  await act(async () =>
    root.render(
      <LocaleProvider>
        <ToastProvider>
          <Stream />
        </ToastProvider>
      </LocaleProvider>
    )
  );
  return container.querySelector<HTMLElement>('[aria-labelledby="stream-v2"]')!;
}

it('uses one clean v2 URL on the running service origin with optional English locale', () => {
  expect(overlayV2Url('http://localhost:1234/overlay')).toBe(
    'http://localhost:1234/overlay/v2'
  );
  expect(overlayV2Url('http://localhost:1234/overlay', { lang: 'zh' })).toBe(
    'http://localhost:1234/overlay/v2'
  );
  expect(overlayV2Url('http://localhost:1234/overlay', { lang: 'en' })).toBe(
    'http://localhost:1234/overlay/v2?lang=en'
  );
});

it('persists modular v2 switches live without splitting the OBS URL', async () => {
  const open = vi.spyOn(window, 'open').mockReturnValue(null);
  const panel = await render(streamRunning);
  const url = panel.querySelector<HTMLInputElement>('input[readonly]')!;
  expect(url.value).toBe('http://127.0.0.1:17654/overlay/v2');

  const pills = Array.from(
    panel.querySelectorAll<HTMLButtonElement>('.bpp-filter-pill')
  );
  expect(pills).toHaveLength(3);
  await act(async () => pills[1].click());
  expect(commandClient.saveOverlayV2Settings).toHaveBeenLastCalledWith({
    show_stash: true,
    show_days: false,
    show_history: true
  });
  expect(url.value).toBe('http://127.0.0.1:17654/overlay/v2');
  expect(panel.querySelector('input[name="v2Fx"]')).toBeNull();

  await act(async () =>
    panel
      .querySelector<HTMLInputElement>('input[name="lang"][value="en"]')!
      .click()
  );
  expect(url.value).toBe('http://127.0.0.1:17654/overlay/v2?lang=en');

  const actionButtons = Array.from(
    panel.querySelectorAll<HTMLButtonElement>('.bpp-field-row button')
  );
  await act(async () => actionButtons[0].click());
  expect(writeText).toHaveBeenCalledWith(url.value);
  await act(async () => actionButtons[1].click());
  expect(open).toHaveBeenCalledWith(url.value, '_blank', 'noopener,noreferrer');

  await act(async () =>
    container
      .querySelector<HTMLButtonElement>('#stream-obs-url + button')!
      .click()
  );
  expect(writeText).toHaveBeenLastCalledWith(streamRunning.overlay_url);
});

it('disables URL actions when the service has no source', async () => {
  const panel = await render(streamIdle);
  expect(panel.querySelectorAll('.bpp-field-row button:disabled')).toHaveLength(
    2
  );
});
