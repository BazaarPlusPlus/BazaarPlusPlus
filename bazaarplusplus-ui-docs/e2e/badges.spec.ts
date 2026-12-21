import { expect, test } from './card-art';

test('native gems stay half a board slot wide and wrap only after two per slot', async ({
  page
}) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('/board');
  const board = page.locator('.bpp-loadout .bpp-board').first();
  await expect(board.locator('.bpp-card-gems')).toHaveCount(4);

  const slot = await board.locator('.bpp-board-slot').first().boundingBox();
  const expectedWidth = Math.min(46, Math.max(14, slot!.width / 2));
  const cases = await board.locator('.bpp-card-gems').evaluateAll((groups) =>
    groups.flatMap((group) => {
      const size = Number(
        group.closest('.bpp-card')!.getAttribute('data-size')
      );
      const gem = group.firstElementChild!;
      // Vary only the count on each rendered card, through its first overflow row.
      return Array.from({ length: size * 2 + 1 }, (_, index) => {
        const count = index + 1;
        group.setAttribute('data-count', String(count));
        group.replaceChildren(
          ...Array.from({ length: count }, () => gem.cloneNode(true))
        );
        const gems = Array.from(group.children, (child) => {
          const { width, height, top } = child.getBoundingClientRect();
          return { width, height, top };
        });
        return { size, count, gems };
      });
    })
  );
  expect(new Set(cases.map(({ size }) => size))).toEqual(new Set([1, 2, 3]));
  for (const { size, count, gems } of cases) {
    expect(new Set(gems.map((gem) => gem.top)).size).toBe(
      Math.ceil(count / (size * 2))
    );
    for (const gem of gems) {
      expect(gem.width).toBeCloseTo(expectedWidth, 1);
      expect(gem.height).toBeCloseTo((expectedWidth * 64) / 126, 1);
    }
  }
  await expect(board.locator('.bpp-card-gem-value').first()).toHaveCSS(
    'font-weight',
    '800'
  );
});

test('standalone native gems follow their own card width', async ({ page }) => {
  await page.goto('/cards');
  const cards = page.locator('.gallery > .bpp-card:has(.bpp-card-gems)');
  await expect(cards).toHaveCount(3);

  // Keep both sizes below the maximum gem width so a viewport fallback fails.
  const widths = await cards.evaluateAll((tiles) =>
    tiles.map((tile) => {
      const size = Number(tile.getAttribute('data-size'));
      const gem = tile.querySelector('.bpp-card-gem')!;
      return [60, 80].map((unit) => {
        (tile as HTMLElement).style.width = unit * size + 'px';
        return gem.getBoundingClientRect().width;
      });
    })
  );
  for (const pair of widths) expect(pair).toEqual([30, 40]);
});
