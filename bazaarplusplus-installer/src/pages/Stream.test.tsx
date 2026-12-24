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
import Stream from './Stream';

vi.mock('../api/commandClient', () => ({
  commandClient: {
    ensureStreamSession: vi.fn(),
    getOverlaySettings: vi.fn(),
    saveOverlayVersion: vi.fn(),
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
  vi.mocked(commandClient.saveOverlayVersion).mockImplementation(
    async (overlay_version) => ({ ...defaultCropSettings, overlay_version })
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
}

it('keeps a single OBS URL when switching between modular and classic overlays', async () => {
  await render(streamRunning);
  const url = container.querySelector('#stream-obs-url')!;
  expect(url.textContent).toBe(streamRunning.overlay_url);
  expect(container.textContent?.split(streamRunning.overlay_url!)).toHaveLength(
    2
  );
  expect(
    container.querySelector('input[name="overlayVersion"][value="v2"]:checked')
  ).not.toBeNull();
  expect(container.querySelector('#stream-crop-code')).toBeNull();
  expect(container.textContent).not.toContain('校准叠加层');
  const pills =
    container.querySelectorAll<HTMLButtonElement>('.bpp-filter-pill');
  expect(pills).toHaveLength(3);
  await act(async () => pills[1].click());
  expect(commandClient.saveOverlayV2Settings).toHaveBeenLastCalledWith({
    show_stash: true,
    show_days: false,
    show_history: true
  });
  await act(async () =>
    container
      .querySelector<HTMLInputElement>(
        'input[name="overlayVersion"][value="v1"]'
      )!
      .click()
  );
  expect(commandClient.saveOverlayVersion).toHaveBeenCalledWith('v1');
  expect(container.querySelector('.bpp-filter-pill')).toBeNull();
  expect(container.querySelector('#stream-crop-code')).not.toBeNull();
  expect(container.textContent).toContain('校准叠加层');
  expect(url.textContent).toBe(streamRunning.overlay_url);
  await act(async () =>
    container
      .querySelector<HTMLButtonElement>('#stream-obs-url + button')!
      .click()
  );
  expect(writeText).toHaveBeenCalledWith(streamRunning.overlay_url);
});

it('disables copying when the service has no source', async () => {
  await render(streamIdle);
  expect(
    container.querySelector('#stream-obs-url + button:disabled')
  ).not.toBeNull();
});
