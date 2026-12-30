import { readFileSync } from 'node:fs';
import fs from 'node:fs/promises';
import path from 'node:path';
import { chromium } from 'playwright';

const {
  pages,
  art,
  cardArt
}: {
  pages: Record<string, string>;
  art?: string;
  cardArt: string;
} = JSON.parse(readFileSync(0, 'utf8'));

const directory = path.resolve(import.meta.dirname, '../../artifacts/qqbot');
await fs.mkdir(directory, { recursive: true });
const browser = await chromium.launch({ headless: true });
try {
  const page = await browser.newPage({
    viewport: { width: 720, height: 100 },
    deviceScaleFactor: 2,
    javaScriptEnabled: false
  });
  if (art) {
    await page.route(`${cardArt}/**`, (route) =>
      route.fulfill({
        path: path.join(
          art,
          path.basename(new URL(route.request().url()).pathname)
        )
      })
    );
  }
  for (const [name, html] of Object.entries(pages)) {
    await page.setContent(html, { waitUntil: 'load' });
    const file = path.join(directory, `${name}.png`);
    await page.locator('main').screenshot({ path: file });
    const jpeg = await page
      .locator('main')
      .screenshot({ type: 'jpeg', quality: 85 });
    const overflow = await page.evaluate(
      'document.documentElement.scrollWidth > 720'
    );
    if (overflow) throw new Error(`${name} overflows`);
    const bytes = (await fs.stat(file)).size;
    const box = await page.locator('main').boundingBox();
    const size = `${box?.width}×${box?.height}`;
    console.log(
      `${name}: ${file} (${(bytes / 1048576).toFixed(2)} MB PNG, ${(jpeg.length / 1048576).toFixed(2)} MB JPEG, ${size} px)`
    );
  }
} finally {
  await browser.close();
}
