import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, test } from 'vite-plus/test';

const siteRoot = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  '..'
);
const srcDir = path.join(siteRoot, 'src');

function collectSourceFiles(dir: string): string[] {
  const out: string[] = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      out.push(...collectSourceFiles(full));
    } else if (/\.(?:ts|tsx)$/.test(entry.name)) {
      out.push(full);
    }
  }
  return out.sort();
}

function stripComments(source: string): string {
  return source
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

describe('site architecture boundaries', () => {
  test('account-api.ts is the sole /api/* client in src/', () => {
    const violations: string[] = [];
    for (const file of collectSourceFiles(srcDir)) {
      const rel = path.relative(srcDir, file).replaceAll('\\', '/');
      if (rel === 'features/account/account-api.ts') continue;
      const code = stripComments(fs.readFileSync(file, 'utf8'));
      if (/['"`]\/api\//.test(code)) {
        violations.push(rel);
      }
    }
    expect(violations).toEqual([]);
  });

  test('Chinese user-facing copy lives in src/content/site-copy.ts', () => {
    const violations: string[] = [];
    for (const file of collectSourceFiles(srcDir)) {
      const rel = path.relative(srcDir, file).replaceAll('\\', '/');
      if (rel === 'content/site-copy.ts') continue;
      let code = stripComments(fs.readFileSync(file, 'utf8'));
      if (rel === 'shared/components/SiteHeader.tsx') {
        code = code.replaceAll("label: '中'", '');
      }
      if (/[\u4e00-\u9fff]/.test(code)) {
        violations.push(rel);
      }
    }
    expect(violations).toEqual([]);
  });
});
