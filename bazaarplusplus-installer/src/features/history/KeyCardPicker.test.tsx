// @vitest-environment jsdom
import { act } from 'react';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vite-plus/test';
import { CardCatalog } from '@bazaarplusplus/ui/game';
import { LocaleProvider } from '../../i18n/LocaleProvider';
import { KeyCardPicker } from './KeyCardPicker';

it('renders decorative art only for options with a catalog image', async () => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  vi.stubGlobal(
    'fetch',
    vi.fn(async () =>
      Response.json({
        version: 4,
        cards: { fish: '0123456789abcdef0123.webp' }
      })
    )
  );
  const host = document.createElement('div');
  const root = createRoot(host);
  try {
    await act(async () =>
      root.render(
        <LocaleProvider>
          <CardCatalog
            source={{ base: 'https://example.test', revision: 'picker' }}
            locale="en"
          >
            <KeyCardPicker
              keyCards={['fish', 'missing'].map((name) => ({
                template_id: name,
                name,
                name_zh: null,
                run_count: 1
              }))}
              value={null}
              onChange={vi.fn()}
            />
          </CardCatalog>
        </LocaleProvider>
      )
    );
    await act(async () => host.querySelector('button')!.click());
    expect(host.querySelectorAll('[role=option]')).toHaveLength(3);
    expect(host.querySelectorAll('[role=option] img')).toHaveLength(1);
    const image = host.querySelector('img')!;
    expect(image.alt).toBe('');
    expect(image.src).toContain('0123456789abcdef0123.webp');
    expect(image.parentElement?.textContent).toContain('fish');
  } finally {
    await act(async () => root.unmount());
    vi.unstubAllGlobals();
  }
});
