import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vite-plus/test';

const uiRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const srcDir = path.join(uiRoot, 'src');
const ALLOWED_CJK_FILES = new Set(['game/terms.ts', 'game/hero-identity.ts']);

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
  return out.toSorted();
}

function stripComments(source: string): string {
  return source
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

describe('UI kit copy boundary', () => {
  it('keeps built-in Chinese strings restricted to game/terms.ts and game/hero-identity.ts', () => {
    const violations: string[] = [];
    for (const file of collectSourceFiles(srcDir)) {
      const rel = path.relative(srcDir, file).replaceAll('\\', '/');
      if (ALLOWED_CJK_FILES.has(rel)) continue;
      const code = stripComments(fs.readFileSync(file, 'utf8'));
      if (/[\u4e00-\u9fff]/.test(code)) {
        violations.push(rel);
      }
    }
    expect(violations).toEqual([]);
  });
});
