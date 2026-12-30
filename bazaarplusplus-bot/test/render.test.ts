import type { Browser } from '@cloudflare/puppeteer';
import { afterEach, expect, test, vi } from 'vitest';
import { render } from '../src/render';

vi.mock('@cloudflare/puppeteer', () => ({ launch: vi.fn() }));

afterEach(() => {
  vi.restoreAllMocks();
  document.body.replaceChildren();
  Reflect.deleteProperty(document, 'fonts');
  Reflect.deleteProperty(HTMLImageElement.prototype, 'decode');
});

function capture() {
  const screenshot = vi.fn().mockResolvedValue(new Uint8Array([1]));
  const page = {
    setDefaultTimeout: vi.fn(),
    setViewport: vi.fn(),
    setJavaScriptEnabled: vi.fn(),
    setContent: vi.fn(),
    evaluate: vi.fn().mockResolvedValue(undefined),
    $: vi.fn().mockResolvedValue({ screenshot }),
    close: vi.fn().mockRejectedValue(new Error('close failed'))
  };
  const browser = Promise.resolve({
    newPage: async () => page
  } as unknown as Browser);
  return { screenshot, page, browser };
}
const limit = 4.5 * 1024 * 1024;
test('captures exactly 4.5 MiB once at quality 85', async () => {
  const { browser, screenshot, page } = capture();
  screenshot.mockResolvedValueOnce(new Uint8Array(limit));
  expect((await render('html', browser)).length).toBe(limit);
  expect(screenshot.mock.calls).toEqual([[{ type: 'jpeg', quality: 85 }]]);
  expect(page.close).toHaveBeenCalledOnce();
});
test('a missing main closes the page without capturing', async () => {
  const { browser, screenshot, page } = capture();
  page.$.mockResolvedValueOnce(null);
  await expect(render('html', browser)).rejects.toThrow(
    'The report has no main element'
  );
  expect(page.$).toHaveBeenCalledWith('main');
  expect(screenshot).not.toHaveBeenCalled();
  expect(page.close).toHaveBeenCalledOnce();
});
test('decodes inline images and each distinct card background before capture', async () => {
  const { browser, page, screenshot } = capture();
  document.body.innerHTML =
    '<img src="/logo.png"><div class="card"></div><div class="card"></div><div class="card"></div>';
  document.querySelectorAll<HTMLElement>('.card').forEach((card, i) => {
    card.style.backgroundImage =
      i === 2 ? 'url("/other.webp")' : 'url("/art.webp")';
  });
  Object.defineProperty(document, 'fonts', {
    configurable: true,
    value: { ready: Promise.resolve() }
  });
  const decoded: string[] = [];
  let finish!: () => void;
  const pending = new Promise<void>((resolve) => {
    finish = resolve;
  });
  Object.defineProperty(HTMLImageElement.prototype, 'decode', {
    configurable: true,
    value: function (this: HTMLImageElement) {
      decoded.push(new URL(this.src).pathname);
      return pending;
    }
  });
  page.evaluate.mockImplementation((callback: () => Promise<void>) =>
    callback()
  );
  const result = render('html', browser);
  await vi.waitFor(() =>
    expect(decoded).toEqual(['/logo.png', '/art.webp', '/other.webp'])
  );
  expect(screenshot).not.toHaveBeenCalled();
  finish();
  await result;
  expect(screenshot).toHaveBeenCalledOnce();
});
test('retries one byte over the limit and closes pages even on failure', async () => {
  const { browser, page, screenshot } = capture();
  screenshot
    .mockResolvedValueOnce(new Uint8Array(limit + 1))
    .mockResolvedValueOnce(new Uint8Array([1]))
    .mockRejectedValueOnce(new Error('capture failed'));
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

test('the Worker can capture after five seconds even if the page never finishes decoding', async () => {
  vi.useFakeTimers();
  try {
    const { browser, page } = capture();
    page.evaluate.mockReturnValue(new Promise(() => {}));
    const pending = render('html', browser);
    await vi.advanceTimersByTimeAsync(4999);
    expect(page.$).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(await pending).toEqual(new Uint8Array([1]));
    expect(page.close).toHaveBeenCalledOnce();
  } finally {
    vi.useRealTimers();
  }
});
