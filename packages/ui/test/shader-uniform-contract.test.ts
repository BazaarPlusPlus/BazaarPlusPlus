import fs from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';

import catalogContract from '../src/catalog/contract.json';

const shaderDirectory = path.resolve(
  import.meta.dirname,
  '../src/game/enchantment-fx'
);

function shaderFiles(): string[] {
  return [
    ...fs
      .readdirSync(path.join(shaderDirectory, 'programs'))
      .filter((file) => file.endsWith('.ts'))
      .map((file) => path.join(shaderDirectory, 'programs', file)),
    path.join(shaderDirectory, 'program.ts')
  ];
}

test('all WebGL2 enchantment uniforms are in the premium-card-v1 catalog whitelist', () => {
  const found = new Set<string>();
  const stBases = new Set<string>();
  const declaration = /uniform\s+\w+\s+([^;]+);/g;
  for (const file of shaderFiles()) {
    const source = fs.readFileSync(file, 'utf8');
    for (const match of source.matchAll(declaration)) {
      for (const raw of match[1].split(',')) {
        const name = raw.trim().split('=')[0].trim();
        if (
          name &&
          name !== 'seconds' &&
          name !== 'aspect' &&
          !name.endsWith('_ST') &&
          !name.endsWith('_MipBias')
        )
          found.add(name);
        if (name.endsWith('_ST')) stBases.add(name.slice(0, -3));
      }
    }
  }

  const whitelist = new Set(catalogContract.shaderUniforms);
  expect([...found].filter((name) => !whitelist.has(name))).toEqual([]);
  expect([...whitelist].toSorted()).toEqual([...found].toSorted());
  expect([...stBases].every((name) => whitelist.has(name))).toBe(true);
  expect(found.size).toBeGreaterThan(0);
});
