// @vitest-environment jsdom

import { act } from 'react';
import { createRoot } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vite-plus/test';
import { takeGithubStarOffer } from '../features/install/githubStarPrompt';
import { LocaleProvider, useI18n } from './LocaleProvider';
import { resolveInitialLocale } from './messages';

function denied(): never {
  throw new DOMException('Storage blocked', 'SecurityError');
}

function Switch() {
  const { locale, toggle } = useI18n();
  return (
    <button type="button" onClick={toggle}>
      {locale}
    </button>
  );
}

afterEach(() => {
  document.documentElement.lang = '';
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

it('falls back to the browser language and skips the star prompt when the storage getter throws', async () => {
  vi.spyOn(window, 'localStorage', 'get').mockImplementation(denied);
  vi.spyOn(navigator, 'languages', 'get').mockReturnValue(['zh-CN']);
  expect(resolveInitialLocale()).toBe('zh');
  expect(await takeGithubStarOffer({ countRuns: async () => 100 })).toBe(false);
});

it('keeps the locale switch working when both storage operations fail', async () => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(denied);
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(denied);
  vi.spyOn(navigator, 'languages', 'get').mockReturnValue(['en-US']);
  const container = document.createElement('div');
  const root = createRoot(container);
  await act(async () =>
    root.render(
      <LocaleProvider>
        <Switch />
      </LocaleProvider>
    )
  );
  expect(container.textContent).toBe('en');
  await act(async () => container.querySelector('button')!.click());
  expect(container.textContent).toBe('zh');
  await act(async () => root.unmount());
});
