import fs from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';

test('the checked-in UI API snapshot covers both public entrypoints and CSS', () => {
  const snapshot = JSON.parse(
    fs.readFileSync(
      path.resolve(
        import.meta.dirname,
        '../src/catalog/api-surface.snapshot.json'
      ),
      'utf8'
    )
  ) as {
    entrypoints: Record<string, string[]>;
    css: { customProperties: string[]; classes: string[] };
  };
  expect(snapshot.entrypoints['.']).toContain('Button');
  expect(snapshot.entrypoints['./game']).toContain('CardCatalog');
  expect(snapshot.css.customProperties).toContain('--bpp-accent');
  expect(snapshot.css.classes).toContain('bpp-card');
});
