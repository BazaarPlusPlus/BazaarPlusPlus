import { expect, test } from 'vite-plus/test';
import {
  cssSurfaceFromSources,
  exportedSymbols,
  surfaceDiff,
  type UiSurface
} from '../tools/api-surface-check';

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
