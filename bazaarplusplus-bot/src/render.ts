import { launch, type Browser } from '@cloudflare/puppeteer';

export const BROWSER_LAUNCH_TIMEOUT_MS = 15_000;
export const BROWSER_CLOSE_TIMEOUT_MS = 5_000;
const PAGE_OPEN_TIMEOUT_MS = 10_000;
const PAGE_OPERATION_TIMEOUT_MS = 20_000;

class BrowserTimeout extends Error {}

async function bounded<T>(
  start: () => Promise<T>,
  timeoutMs: number,
  signal?: AbortSignal
): Promise<T> {
  signal?.throwIfAborted();
  let timer: ReturnType<typeof setTimeout> | undefined;
  let abort: () => void;
  const deadline = new Promise<never>((_, reject) => {
    timer = setTimeout(
      () => reject(new BrowserTimeout('Browser operation timed out')),
      timeoutMs
    );
    abort = () => reject(signal?.reason);
    signal?.addEventListener('abort', abort);
  });
  try {
    const task = start();
    task.catch(() => {});
    return await Promise.race([task, deadline]);
  } finally {
    clearTimeout(timer);
    signal?.removeEventListener('abort', abort!);
  }
}

export async function openBrowser(
  binding: Fetcher,
  timeoutMs = BROWSER_LAUNCH_TIMEOUT_MS
): Promise<Browser> {
  const pending = launch(binding);
  try {
    return await bounded(() => pending, timeoutMs);
  } catch (error) {
    // Launch cannot be cancelled. Release the slot if it arrives after timeout.
    if (error instanceof BrowserTimeout)
      pending.then((browser) => browser.close()).catch(() => {});
    throw error;
  }
}

export async function closeBrowser(
  browser: Promise<Browser>,
  timeoutMs = BROWSER_CLOSE_TIMEOUT_MS
): Promise<void> {
  // Keep cleanup attached even when the caller stops waiting for launch.
  const closing = browser.then((b) => b.close());
  closing.catch(() => {});
  await bounded(() => closing, timeoutMs).catch(() => {});
}

export async function render(
  html: string,
  browser: Promise<Browser>,
  mark: (step: string) => void = () => {},
  signal?: AbortSignal
): Promise<Uint8Array> {
  const run = <T>(
    start: () => Promise<T>,
    timeoutMs = PAGE_OPERATION_TIMEOUT_MS
  ) => bounded(start, timeoutMs, signal);
  const instance = await run(() => browser, BROWSER_LAUNCH_TIMEOUT_MS);
  const page = await run(() => instance.newPage(), PAGE_OPEN_TIMEOUT_MS);
  try {
    page.setDefaultTimeout(PAGE_OPERATION_TIMEOUT_MS);
    await run(() =>
      page.setViewport({ width: 720, height: 100, deviceScaleFactor: 2 })
    );
    await run(() => page.setJavaScriptEnabled(false));
    await run(() =>
      page.setContent(html, {
        waitUntil: 'domcontentloaded',
        timeout: PAGE_OPERATION_TIMEOUT_MS
      })
    );
    const wait = () =>
      page.evaluate(async () => {
        const urls = new Set<string>();
        const images = Array.from(document.images);
        for (const card of Array.from(document.querySelectorAll('.card'))) {
          const url =
            getComputedStyle(card).backgroundImage.match(
              /^url\("(.+)"\)$/
            )?.[1];
          if (url) urls.add(url);
        }
        for (const url of urls) {
          const image = new Image();
          image.src = url;
          images.push(image);
        }
        await Promise.allSettled([
          document.fonts.ready,
          ...images.map((image) => image.decode())
        ]);
      });
    // Chromium can suspend DOM timers when page scripts are disabled.
    try {
      await run(wait, 5000);
    } catch (error) {
      if (!(error instanceof BrowserTimeout)) throw error;
    }
    mark('content');
    const main = await run(() => page.$('main'));
    if (!main) throw new Error('The report has no main element');
    const capture = (quality: number) =>
      run(() => main.screenshot({ type: 'jpeg', quality }));
    const first = await capture(85);
    return new Uint8Array(
      first.length > 4.5 * 1024 * 1024 ? await capture(70) : first
    );
  } finally {
    await bounded(() => page.close(), BROWSER_CLOSE_TIMEOUT_MS).catch(() => {});
  }
}
