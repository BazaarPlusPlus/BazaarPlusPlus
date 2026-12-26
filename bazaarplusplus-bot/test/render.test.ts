import type { Browser } from '@cloudflare/puppeteer';
import { expect, test, vi } from 'vitest';
import { render } from '../src/render';

test('capture retries large JPEGs once and closes pages even on failure', async () => {
  const screenshot = vi
    .fn()
    .mockResolvedValueOnce(new Uint8Array(4.5 * 1024 * 1024 + 1))
    .mockResolvedValueOnce(new Uint8Array([1]))
    .mockRejectedValueOnce(new Error('capture failed'));
  const page = {
    setDefaultTimeout: vi.fn(),
    setViewport: vi.fn(),
    setJavaScriptEnabled: vi.fn(),
    setContent: vi.fn(),
    evaluate: vi.fn(),
    $: vi.fn().mockResolvedValue({ screenshot }),
    close: vi.fn()
  };
  const browser = Promise.resolve({
    newPage: async () => page
  } as unknown as Browser);
  expect(await render('html', browser)).toEqual(new Uint8Array([1]));
  expect(page.setContent).toHaveBeenCalledWith(
    'html',
    expect.objectContaining({ waitUntil: 'domcontentloaded' })
  );
  expect(screenshot.mock.calls).toEqual([
    [{ type: 'jpeg', quality: 85 }],
    [{ type: 'jpeg', quality: 70 }]
  ]);
  await expect(render('html', browser)).rejects.toThrow('capture failed');
  expect(page.close).toHaveBeenCalledTimes(2);
});
