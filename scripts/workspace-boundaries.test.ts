import fs from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';

import { runGit } from './git-command.ts';

const root = path.resolve(import.meta.dirname, '..');
const tracked = runGit(['ls-files', '-z'], { cwd: root })
  .split('\0')
  .filter((file) => file && fs.existsSync(path.join(root, file)));

const SHARED_LAYERS = ['release/', 'design/', 'packages/ui/', 'packages/runs/'];
const WEB_PRODUCTS = [
  'bazaarplusplus-site',
  'bazaarplusplus-installer',
  'bazaarplusplus-ui-docs'
];
const PRODUCT_DIRS = [
  ...WEB_PRODUCTS,
  'bazaarplusplus-mod',
  'bazaarplusplus-server',
  'bazaarplusplus-bot',
  'bazaarplusplus-analyzer',
  'bazaarplusplus-android'
];

const SOURCE_FILE = /\.(?:[cm]?[jt]sx?|css)$/;
const IMPORT_SPECIFIER =
  /(?:\b(?:import|export)\s+(?:[^'"]*?\s+from\s+)?|\bimport\s*\(\s*|@import\s+(?:url\(\s*)?)['"]([^'"]+)['"]/g;

function stripComments(source: string): string {
  return source
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

function findBoundaryViolations(): string[] {
  const violations: string[] = [];
  for (const file of tracked) {
    if (!SOURCE_FILE.test(file)) continue;
    const shared = SHARED_LAYERS.some((prefix) => file.startsWith(prefix));
    const product = WEB_PRODUCTS.find((dir) => file.startsWith(dir + '/'));
    if (!shared && !product) continue;
    const text = stripComments(fs.readFileSync(path.join(root, file), 'utf8'));
    for (const [, specifier] of text.matchAll(IMPORT_SPECIFIER)) {
      const target = specifier.startsWith('.')
        ? path.posix.join(path.posix.dirname(file), specifier)
        : specifier;
      if (
        (shared && PRODUCT_DIRS.some((dir) => specifier.includes(dir))) ||
        (product &&
          target !==
            'bazaarplusplus-installer/static/support/wechat-pay.svg?raw' &&
          WEB_PRODUCTS.some(
            (dir) => dir !== product && target.startsWith(dir + '/')
          )) ||
        (file.startsWith('packages/ui/') &&
          /^(?:@bpp|packages)\/runs(?:\/|$)/.test(target)) ||
        (file.startsWith('packages/runs/') &&
          /^(?:@bazaarplusplus|packages)\/ui(?:\/|$)/.test(target))
      )
        violations.push(`${file} imports ${specifier}`);
    }
  }
  return violations;
}

test('shared layers stay independent of products, web products of each other, and UI of runs', () => {
  expect(findBoundaryViolations()).toEqual([]);
});
