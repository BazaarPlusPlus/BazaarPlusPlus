import { globSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { expect, it } from 'vite-plus/test';

// Build targets lower syntax, but don't polyfill built-ins in older WebView2.
it.each(['../src', '../../../bazaarplusplus-installer/src'])(
  'keeps %s free of unsupported runtime methods',
  (directory) => {
    const cwd = resolve(import.meta.dirname, directory);
    const files = globSync('**/*.{ts,tsx,js,jsx}', {
      cwd,
      exclude: ['**/*.test.*', '**/*.d.ts']
    });
    expect(files.length).toBeGreaterThan(0);
    const unsupported =
      /\.(?:toSorted|toReversed|toSpliced|with|findLast|findLastIndex|groupBy|withResolvers|union|intersection|difference)\s*\(/;
    expect(
      files.filter((file) =>
        unsupported.test(readFileSync(resolve(cwd, file), 'utf8'))
      )
    ).toEqual([]);
  }
);
