import { existsSync } from 'node:fs';
import { resolve } from 'node:path';
import { test as base } from '@playwright/test';
import { publishedCardSource } from '../../packages/ui/src/game/catalog';

export const cardArtDirectory = resolve('e2e/fixtures/card-art');

/** Serves the pinned set in place of the published one, so no spec reads the CDN. */
export const test = base.extend<{ pinnedCardArt: void }>({
  pinnedCardArt: [
    async ({ page }, use) => {
      await page.route(publishedCardSource.base + '**', (route) => {
        const file = resolve(
          cardArtDirectory,
          route.request().url().slice(publishedCardSource.base.length)
        );
        return existsSync(file)
          ? route.fulfill({
              path: file,
              headers: { 'Access-Control-Allow-Origin': '*' }
            })
          : route.fulfill({ status: 404 });
      });
      await use();
    },
    { auto: true }
  ]
});
export { expect } from '@playwright/test';
