import { launch, type Browser } from '@cloudflare/puppeteer';
import { afterEach, expect, test, vi } from 'vitest';
import { closeBrowser, openBrowser, render } from '../src/render';

vi.mock('@cloudflare/puppeteer', () => ({ launch: vi.fn() }));

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  document.body.replaceChildren();
  Reflect.deleteProperty(document, 'fonts');
  Reflect.deleteProperty(HTMLImageElement.prototype, 'decode');
});

function capture() {
  const screenshot = vi.fn().mockResolvedValue(new Uint8Array([1]));
  const page = {
    setDefaultTimeout: vi.fn(),
    setViewport: vi.fn().mockResolvedValue(undefined),
    setJavaScriptEnabled: vi.fn().mockResolvedValue(undefined),
    setContent: vi.fn().mockResolvedValue(undefined),
    evaluate: vi.fn().mockResolvedValue(undefined),
    $: vi.fn().mockResolvedValue({ screenshot }),
    close: vi.fn().mockRejectedValue(new Error('close failed'))
  };
  const newPage = vi.fn().mockResolvedValue(page);
  const browser = Promise.resolve({ newPage } as unknown as Browser);
  return { screenshot, page, browser, newPage };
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

test('launch times out after 15 seconds and releases a late browser slot', async () => {
  vi.useFakeTimers();
  let finish!: (browser: Browser) => void;
  vi.mocked(launch).mockReturnValueOnce(
    new Promise<Browser>((resolve) => {
      finish = resolve;
    })
  );
  const close = vi.fn().mockRejectedValue(new Error('already closed'));
  const failed = vi.fn();
  const result = openBrowser({} as Fetcher).catch(failed);
  await vi.advanceTimersByTimeAsync(14_999);
  expect(failed).not.toHaveBeenCalled();
  await vi.advanceTimersByTimeAsync(1);
  expect(failed).toHaveBeenCalledWith(
    expect.objectContaining({ message: 'Browser operation timed out' })
  );
  await result;
  finish({ close } as unknown as Browser);
  await vi.advanceTimersByTimeAsync(0);
  expect(close).toHaveBeenCalledOnce();
  expect(vi.getTimerCount()).toBe(0);
});

test.each(['launch', 'close'])(
  'cleanup stops waiting after 5 seconds during a hung %s',
  async (phase) => {
    vi.useFakeTimers();
    const close = vi.fn().mockReturnValue(new Promise(() => {}));
    const browser =
      phase === 'launch'
        ? new Promise<Browser>(() => {})
        : Promise.resolve({ close } as unknown as Browser);
    const finished = vi.fn();
    const pending = closeBrowser(browser).then(finished);
    await vi.advanceTimersByTimeAsync(4999);
    expect(close).toHaveBeenCalledTimes(phase === 'close' ? 1 : 0);
    expect(finished).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(finished).toHaveBeenCalledOnce();
    await pending;
    expect(vi.getTimerCount()).toBe(0);
  }
);

test('cleanup closes a browser that arrives after the deadline and handles late rejection', async () => {
  vi.useFakeTimers();
  let launchDone!: (browser: Browser) => void;
  const browser = new Promise<Browser>((resolve) => {
    launchDone = resolve;
  });
  const close = vi.fn().mockRejectedValue(new Error('late close failed'));
  const cleanup = closeBrowser(browser);
  await vi.advanceTimersByTimeAsync(5000);
  await cleanup;
  expect(close).not.toHaveBeenCalled();
  launchDone({ close } as unknown as Browser);
  await vi.advanceTimersByTimeAsync(1);
  expect(close).toHaveBeenCalledOnce();
  expect(vi.getTimerCount()).toBe(0);
});

test('a hung newPage rejects at 10 seconds', async () => {
  vi.useFakeTimers();
  const { browser, newPage } = capture();
  newPage.mockReturnValue(new Promise(() => {}));
  const failed = vi.fn();
  const pending = render('html', browser).catch(failed);
  await vi.advanceTimersByTimeAsync(9999);
  expect(failed).not.toHaveBeenCalled();
  await vi.advanceTimersByTimeAsync(1);
  expect(failed).toHaveBeenCalledWith(
    expect.objectContaining({ message: 'Browser operation timed out' })
  );
  await pending;
  expect(vi.getTimerCount()).toBe(0);
});

test('a hung page close returns the captured image after 5 seconds', async () => {
  vi.useFakeTimers();
  const { browser, page } = capture();
  page.close.mockReturnValue(new Promise(() => {}));
  const finished = vi.fn();
  const pending = render('html', browser).then(finished);
  await vi.advanceTimersByTimeAsync(4999);
  expect(page.close).toHaveBeenCalledOnce();
  expect(finished).not.toHaveBeenCalled();
  await vi.advanceTimersByTimeAsync(1);
  expect(finished).toHaveBeenCalledWith(new Uint8Array([1]));
  await pending;
  expect(vi.getTimerCount()).toBe(0);
});

test('an aborted render never opens a page and an in-flight abort closes it', async () => {
  vi.useFakeTimers();
  const { browser, newPage, page, screenshot } = capture();
  const reason = new Error('job expired');
  await expect(
    render('html', browser, undefined, AbortSignal.abort(reason))
  ).rejects.toBe(reason);
  expect(newPage).not.toHaveBeenCalled();
  const controller = new AbortController();
  screenshot.mockReturnValue(new Promise(() => {}));
  const pending = render('html', browser, undefined, controller.signal);
  await vi.advanceTimersByTimeAsync(0);
  expect(screenshot).toHaveBeenCalledOnce();
  controller.abort(reason);
  await expect(pending).rejects.toBe(reason);
  expect(page.close).toHaveBeenCalledOnce();
  expect(vi.getTimerCount()).toBe(0);
});
