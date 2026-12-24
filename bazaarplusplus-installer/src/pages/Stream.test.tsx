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

it('uses the running service origin for the v2 URL', () => {
  expect(
    overlayV2Url('http://localhost:1234/overlay', {
      view: 'days',
      lang: 'en',
      fx: '0'
    })
  ).toBe('http://localhost:1234/overlay/v2?view=days&lang=en&fx=0');
});

it('copies and opens the selected modules, language and FX independently from the v1 URL', async () => {
  const open = vi.spyOn(window, 'open').mockReturnValue(null);
  const panel = await render(streamRunning);
  const url = panel.querySelector<HTMLInputElement>('input[readonly]')!;
  expect(url.value).toBe(
    'http://127.0.0.1:17654/overlay/v2?view=all&lang=zh&fx=1'
  );
  for (const value of ['stash', 'en', '0']) {
    await act(async () =>
      panel.querySelector<HTMLInputElement>(`input[value="${value}"]`)!.click()
    );
  }
  expect(url.value).toBe(
    'http://127.0.0.1:17654/overlay/v2?view=stash&lang=en&fx=0'
  );
  const [copy, preview] = panel.querySelectorAll('button');
  await act(async () => copy.click());
  expect(writeText).toHaveBeenCalledWith(url.value);
  await act(async () => preview.click());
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
  expect(panel.querySelectorAll('button:disabled')).toHaveLength(2);
});
