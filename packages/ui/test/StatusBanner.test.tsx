// @vitest-environment jsdom
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vite-plus/test';
import { StatusBanner } from '../src/index';

describe('StatusBanner', () => {
  it('announces errors assertively as alerts', () => {
    const html = renderToStaticMarkup(
      <StatusBanner tone="error" message="Something failed" />
    );

    expect(html).toContain('role="alert"');
    expect(html).toContain('aria-live="assertive"');
    expect(html).toContain('Something failed');
  });
});

it.each(['info', 'warning', 'success'] as const)(
  'announces %s politely without a suppressed icon',
  (tone) => {
    const host = document.createElement('div');
    host.innerHTML = renderToStaticMarkup(
      <StatusBanner tone={tone} message="Saved" icon={null} />
    );
    expect(
      host.querySelector('[role="status"][aria-live="polite"]')?.textContent
    ).toBe('Saved');
    expect(host.querySelector('.bpp-banner-icon')).toBeNull();
  }
);
it('offers diagnostic details alongside actions', () => {
  const host = document.createElement('div');
  host.innerHTML = renderToStaticMarkup(
    <StatusBanner
      message="Offline"
      diagnostic="HTTP 503"
      diagnosticLabel="Details"
      actions={<button>Retry</button>}
    />
  );
  expect(host.querySelector('details > summary')?.textContent).toBe('Details');
  expect(host.querySelector('details > pre')?.textContent).toBe('HTTP 503');
  expect(host.querySelector('.bpp-banner-actions button')?.textContent).toBe(
    'Retry'
  );
  expect(host.querySelector('.bpp-banner-icon')).not.toBeNull();
});
