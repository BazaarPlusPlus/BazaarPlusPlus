import { launch, type Browser } from '@cloudflare/puppeteer';

export const openBrowser = (binding: Fetcher): Promise<Browser> =>
  launch(binding);

export async function render(
  html: string,
  browser: Promise<Browser>,
  mark: (step: string) => void = () => {}
): Promise<Uint8Array> {
  const page = await (await browser).newPage();
  try {
    page.setDefaultTimeout(20_000);
    await page.setViewport({ width: 720, height: 100, deviceScaleFactor: 2 });
    await page.setJavaScriptEnabled(false);
    await page.setContent(html, {
      waitUntil: 'domcontentloaded',
      timeout: 20_000
    });
    const wait = page.evaluate(async () => {
      const urls = new Set<string>();
      const images = Array.from(document.images);
      for (const card of Array.from(document.querySelectorAll('.card'))) {
        const url =
          getComputedStyle(card).backgroundImage.match(/^url\("(.+)"\)$/)?.[1];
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
    wait.catch(() => {});
    let timer: ReturnType<typeof setTimeout> | undefined;
    try {
      await Promise.race([
        wait,
        new Promise<void>((resolve) => {
          timer = setTimeout(resolve, 5000);
        })
      ]);
    } finally {
      clearTimeout(timer);
    }
    mark('content');
    const main = await page.$('main');
    if (!main) throw new Error('The report has no main element');
    const capture = (quality: number) =>
      main.screenshot({ type: 'jpeg', quality });
    const first = await capture(85);
    return new Uint8Array(
      first.length > 4.5 * 1024 * 1024 ? await capture(70) : first
    );
  } finally {
    await page.close().catch(() => {});
  }
}
