import fs from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';

import { runGit } from './git-command.ts';

const root = path.resolve(import.meta.dirname, '..');
const tracked = runGit(['ls-files', '-z'], { cwd: root })
  .split('\0')
  .filter((file) => file && fs.existsSync(path.join(root, file)));

const SHARED_LAYERS = ['release/', 'design/', 'packages/ui/', 'packages/runs/'];
const PRODUCT_DIRS = [
  'bazaarplusplus-mod',
  'bazaarplusplus-installer',
  'bazaarplusplus-site',
  'bazaarplusplus-server',
  'bazaarplusplus-bot',
  'bazaarplusplus-analyzer',
  'bazaarplusplus-android',
  'bazaarplusplus-ui-docs'
];

const SOURCE_FILE = /\.(?:[cm]?[jt]sx?|css)$/;
const IMPORT_SPECIFIER =
  /(?:\b(?:import|export)\s+(?:[^'"]*?\s+from\s+)?|\bimport\s*\(\s*|@import\s+(?:url\(\s*)?)['"]([^'"]+)['"]/g;

function stripComments(source: string): string {
  return source
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

function findReverseImports(): string[] {
  const violations: string[] = [];
  for (const file of tracked) {
    if (!SHARED_LAYERS.some((prefix) => file.startsWith(prefix))) continue;
    if (!SOURCE_FILE.test(file)) continue;
    const text = stripComments(fs.readFileSync(path.join(root, file), 'utf8'));
    for (const [, specifier] of text.matchAll(IMPORT_SPECIFIER)) {
      if (PRODUCT_DIRS.some((product) => specifier.includes(product))) {
        violations.push(`${file} imports ${specifier}`);
      }
    }
  }
  return violations;
}

test('shared layers (release, design, packages/*) never import a product directory', () => {
  expect(findReverseImports()).toEqual([]);
});
