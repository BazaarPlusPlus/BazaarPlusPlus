import { expect, test } from 'vitest';

import contract from '../contracts/mod-api-errors.json';

const sourceModules = import.meta.glob<string>('../src/**/*.ts', {
  eager: true,
  import: 'default',
  query: '?raw'
});

test('every literal HttpError code in server source is registered', () => {
  const codes = new Set<string>();
  const apiError = /\bapiError\(\s*['"]([^'"]+)['"]/g;
  const httpError = /\bnew\s+HttpError\(\s*[^,]+,\s*['"]([^'"]+)['"]/g;

  for (const source of Object.values(sourceModules)) {
    for (const match of source.matchAll(apiError)) codes.add(match[1]);
    for (const match of source.matchAll(httpError)) codes.add(match[1]);
  }

  const registered = new Set(contract.codes.map(({ code }) => code));
  expect(codes.size).toBeGreaterThan(0);
  expect([...codes].filter((code) => !registered.has(code))).toEqual([]);
});
