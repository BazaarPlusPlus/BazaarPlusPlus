import { globSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';

// Build targets lower syntax, but don't polyfill built-ins in older WebView2.
export function unsupportedWebViewFiles(cwd: string) {
  const files = globSync('**/*.{ts,tsx,js,jsx}', {
    cwd,
    exclude: ['**/*.test.*', '**/*.d.ts']
  });
  if (!files.length) throw new Error(`No runtime sources found in ${cwd}`);
  const unsupported =
    /\.(?:toSorted|toReversed|toSpliced|with|findLast|findLastIndex|groupBy|withResolvers|union|intersection|difference)\s*\(/;
  return files.filter((file) =>
    unsupported.test(readFileSync(resolve(cwd, file), 'utf8'))
  );
}
