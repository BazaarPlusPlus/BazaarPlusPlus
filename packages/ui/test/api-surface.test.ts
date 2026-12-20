import fs from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';
import {
  cssSurfaceFromSources,
  exportedSymbols,
  surfaceDiff,
  type UiSurface
} from '../tools/api-surface-check';

test('the checked-in UI API snapshot covers public entrypoints and CSS', () => {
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
  expect(snapshot.entrypoints['./catalog']).toContain('isCatalogRecord');
  expect(snapshot.css.customProperties).toContain('--bpp-accent');
  expect(snapshot.css.customProperties).toContain('--color-bpp-accent');
  expect(snapshot.css.classes).toContain('bpp-card');
});

test('the surface extractor preserves public aliases and ignores CSS comments', () => {
  expect(exportedSymbols('export { record as isCatalogRecord };')).toEqual([
    'isCatalogRecord'
  ]);
  expect(
    cssSurfaceFromSources([
      '/* .bpp-comment { --bpp-comment: red; } */ .bpp-card { --color-bpp-accent: red; --bpp-live: blue; }'
    ])
  ).toEqual({
    customProperties: ['--bpp-live', '--color-bpp-accent'],
    classes: ['bpp-card']
  });
});

test('surface diffs identify additions and removals', () => {
  const expected: UiSurface = {
    entrypoints: { '.': ['Button'] },
    css: { customProperties: ['--bpp-old'], classes: ['bpp-old'] }
  };
  const actual: UiSurface = {
    entrypoints: { '.': ['Button', 'Dialog'] },
    css: { customProperties: ['--bpp-new'], classes: ['bpp-old'] }
  };
  expect(surfaceDiff(expected, actual)).toEqual([
    'entrypoint .: added=[Dialog] removed=[]',
    'css customProperties: added=[--bpp-new] removed=[--bpp-old]'
  ]);
});
