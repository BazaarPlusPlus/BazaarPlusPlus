import fs from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';

import { runGit } from './git-command.ts';
import {
  PRODUCTS,
  SHARED,
  WEB_PRODUCTS,
  allowsProductPath
} from './workspace-topology.ts';

const root = path.resolve(import.meta.dirname, '..');
const tracked = runGit(['ls-files', '-z'], { cwd: root })
  .split('\0')
  .filter((file) => file && fs.existsSync(path.join(root, file)));

// Scan raw text before stripping comments: globs can themselves contain /*.
const PRODUCT_PATH = /bazaarplusplus-[^\s'"`();:]*/g;

const SOURCE_FILE = /\.(?:[cm]?[jt]sx?|css)$/;
const IMPORT_SPECIFIER =
  /(?:\b(?:import|export)\s+(?:[^'"]*?\s+from\s+)?|\b(?:import|require)\s*\(\s*|@import\s+(?:url\(\s*)?)['"`]([^'"`]+)['"`]/g;

function stripComments(source: string): string {
  return source
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

function findBoundaryViolations(): string[] {
  const violations: string[] = [];
  for (const file of tracked) {
    const shared = SHARED.some(({ dir }) => file.startsWith(dir + '/'));
    const product = WEB_PRODUCTS.find(({ dir }) => file.startsWith(dir + '/'));
    if (!shared && (!product || !SOURCE_FILE.test(file))) continue;
    if (file.endsWith('.md')) continue;
    const source = fs.readFileSync(path.join(root, file), 'utf8');
    if (source.includes('\0')) continue;
    if (shared) {
      const text = source
        .replace(/^\s*(?:\/\/.*|# .*|\/\*\* .*\*\/)\s*$/gm, '')
        .replace(/\\+n(?=bazaarplusplus-|\W|$)/g, '\n')
        .replaceAll('\\\\.', '.')
        .replace(/\\+/g, '/')
        // A bare release working directory does not allow a literal child in path.join.
        .replace(/(bazaarplusplus-[\w-]+)['"`]\s*,\s*['"`]/g, '$1/');
      for (const [reference] of text.matchAll(PRODUCT_PATH)) {
        const target = reference.replace(/\/$/, '');
        if (
          target.split('/').includes('..') ||
          !allowsProductPath(file, target)
        )
          violations.push(`${file} references ${reference}`);
      }
    }
    if (!SOURCE_FILE.test(file)) continue;
    for (const [, specifier] of stripComments(source).matchAll(
      IMPORT_SPECIFIER
    )) {
      const target = specifier.startsWith('.')
        ? path.posix.join(path.posix.dirname(file), specifier)
        : specifier;
      if (
        (shared && PRODUCTS.some(({ dir }) => specifier.includes(dir))) ||
        (product &&
          target !==
            'bazaarplusplus-installer/static/support/wechat-pay.svg?raw' &&
          WEB_PRODUCTS.some(
            ({ dir }) => dir !== product.dir && target.startsWith(dir + '/')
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
