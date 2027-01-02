import fs from 'node:fs';
import path from 'node:path';
import { describe, expect, test } from 'vite-plus/test';

import { runGit } from './git-command.ts';

const root = path.resolve(import.meta.dirname, '../..');
const tracked = runGit(['ls-files', '-z'], { cwd: root })
  .split('\0')
  .filter((file) => file && fs.existsSync(path.join(root, file)));

const markdownFiles = tracked.filter((file) => file.endsWith('.md'));

const MARKDOWN_LINK = /\[[^\]]*\]\(([^)]+)\)/g;
const LINE_NUMBER_CITATION =
  /`([A-Za-z0-9_.-]+(?:\/[A-Za-z0-9_.-]+)+\.[A-Za-z0-9]+):(\d+(?:-\d+)?)`/g;

function headingLevels(file: string): number[] {
  const text = fs.readFileSync(path.join(root, file), 'utf8');
  const levels: number[] = [];
  let inFence = false;
  for (const line of text.split('\n')) {
    if (/^`{3,}/.test(line)) {
      inFence = !inFence;
      continue;
    }
    if (inFence) continue;
    const match = /^(#{1,6})\s+\S/.exec(line);
    if (match) levels.push(match[1].length);
  }
  return levels;
}

function slugifyHeading(text: string): string {
  return text
    .trim()
    .toLowerCase()
    .replace(/\[([^\]]+)\]\([^)]+\)/g, '$1')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/[*_~]/g, '')
    .replace(/[^\p{L}\p{N}\s-]/gu, '')
    .replace(/\s+/g, '-');
}

function headingAnchors(filePath: string): Set<string> {
  const text = fs.readFileSync(filePath, 'utf8');
  const counts = new Map<string, number>();
  const anchors = new Set<string>();
  let inFence = false;
  for (const line of text.split('\n')) {
    if (/^`{3,}/.test(line)) {
      inFence = !inFence;
      continue;
    }
    if (inFence) continue;
    const match = /^#{1,6}\s+(.+?)\s*#*$/.exec(line);
    if (!match) continue;
    const base = slugifyHeading(match[1]);
    const seen = counts.get(base) ?? 0;
    counts.set(base, seen + 1);
    anchors.add(seen === 0 ? base : `${base}-${seen}`);
  }
  return anchors;
}

describe('repo-wide documentation hygiene', () => {
  test('generated artifacts and decompiled trees stay untracked', () => {
    expect(
      tracked.filter((file) =>
        /(^|\/)(?:artifacts|decompiled(?:-v[^/]*)?)\//.test(file)
      )
    ).toEqual([]);
  });

  test('the iOS Mono patch series is ordered, tracked and documented', () => {
    const dir = 'bazaarplusplus-ios/runtime/mono/patches';
    const read = (name: string) =>
      fs.readFileSync(path.join(root, dir, name), 'utf8');
    const series = read('series').split(/\r?\n/).filter(Boolean);
    const rows = new Set(
      Array.from(
        read('README.md').matchAll(/^\| (\d{4}) \|/gm),
        (row) => row[1]
      )
    );
    let previous = -1;
    for (const patch of series) {
      expect(patch).toMatch(/^\d{4}-[a-z0-9-]+\.patch$/);
      const number = patch.slice(0, 4);
      expect(Number(number), patch).toBeGreaterThan(previous);
      expect(
        rows.has(number),
        `Missing Mono patch README row | ${number} |`
      ).toBe(true);
      previous = Number(number);
    }
    const patches = tracked
      .filter(
        (file) => path.posix.dirname(file) === dir && file.endsWith('.patch')
      )
      .map((file) => path.posix.basename(file));
    expect(series).toEqual(patches.sort());
  });

  test('every relative markdown link resolves to a tracked or existing path', () => {
    const broken: string[] = [];
    for (const file of markdownFiles) {
      const text = fs.readFileSync(path.join(root, file), 'utf8');
      const dir = path.dirname(path.join(root, file));
      const lines = text.split('\n');
      for (let i = 0; i < lines.length; i += 1) {
        for (const [, rawTarget] of lines[i].matchAll(MARKDOWN_LINK)) {
          const target = rawTarget.trim().split('#')[0].split(/\s+/)[0];
          if (
            !target ||
            /^[a-z][a-z0-9+.-]*:/i.test(target) ||
            target.includes('decompiled/') ||
            target.includes('decompiled-v')
          ) {
            continue;
          }
          const resolved = path.resolve(dir, target);
          if (!fs.existsSync(resolved)) {
            broken.push(`${file}:${i + 1} -> ${target}`);
          }
        }
      }
    }
    expect(broken).toEqual([]);
  });

  test('every markdown heading anchor resolves inside its target document', () => {
    const cache = new Map<string, Set<string>>();
    const broken: string[] = [];
    for (const file of markdownFiles) {
      const absFile = path.join(root, file);
      const dir = path.dirname(absFile);
      const lines = fs.readFileSync(absFile, 'utf8').split('\n');
      let inFence = false;
      for (let i = 0; i < lines.length; i += 1) {
        if (/^`{3,}/.test(lines[i])) {
          inFence = !inFence;
          continue;
        }
        if (inFence) continue;
        for (const [, rawTarget] of lines[i].matchAll(MARKDOWN_LINK)) {
          const cleaned = rawTarget.trim().split(/\s+/)[0];
          if (
            /^[a-z][a-z0-9+.-]*:/i.test(cleaned) ||
            cleaned.includes('decompiled/') ||
            cleaned.includes('decompiled-v')
          ) {
            continue;
          }
          const hashIndex = cleaned.indexOf('#');
          if (hashIndex === -1) continue;
          const targetPart = cleaned.slice(0, hashIndex);
          const rawAnchor = cleaned.slice(hashIndex + 1);
          if (!rawAnchor) continue;
          let anchor: string;
          try {
            anchor = decodeURIComponent(rawAnchor).toLowerCase();
          } catch {
            anchor = rawAnchor.toLowerCase();
          }
          const resolved = targetPart ? path.resolve(dir, targetPart) : absFile;
          if (!fs.existsSync(resolved) || !resolved.endsWith('.md')) continue;
          let anchors = cache.get(resolved);
          if (!anchors) {
            anchors = headingAnchors(resolved);
            cache.set(resolved, anchors);
          }
          if (!anchors.has(anchor)) {
            broken.push(`${file}:${i + 1} -> ${cleaned}`);
          }
        }
      }
    }
    expect(broken).toEqual([]);
  });

  test('committed markdown cites code by path and symbol, never line numbers', () => {
    const violations: string[] = [];
    for (const file of markdownFiles) {
      const lines = fs.readFileSync(path.join(root, file), 'utf8').split('\n');
      for (let i = 0; i < lines.length; i += 1) {
        for (const [citation] of lines[i].matchAll(LINE_NUMBER_CITATION)) {
          violations.push(`${file}:${i + 1} -> ${citation}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  test('ADRs follow NNNN-slug.md naming with unique numbers and valid superseded-by pointers', () => {
    const adrDirs = new Set(
      markdownFiles
        .filter((file) => /(^|\/)docs\/adr\/[^/]+\.md$/.test(file))
        .map((file) => path.posix.dirname(file))
    );
    expect(adrDirs.size).toBeGreaterThan(0);

    const issues: string[] = [];
    for (const dir of [...adrDirs].sort()) {
      const files = markdownFiles
        .filter((file) => path.posix.dirname(file) === dir)
        .sort();
      const seen = new Map<string, string>();
      for (const file of files) {
        const base = path.posix.basename(file);
        const match = /^(\d{4})-[a-z0-9-]+\.md$/.exec(base);
        if (!match) {
          issues.push(`${file}: invalid ADR filename (expected NNNN-slug.md)`);
          continue;
        }
        const num = match[1];
        const prev = seen.get(num);
        if (prev) {
          issues.push(`${file}: duplicate ADR number ${num} (also ${prev})`);
        } else {
          seen.set(num, file);
        }
        const content = fs.readFileSync(path.join(root, file), 'utf8');
        const superseded = /^superseded-by:\s*(.+)$/m.exec(content);
        if (superseded) {
          const target = superseded[1].trim();
          const resolved = path.resolve(path.join(root, dir), target);
          if (!fs.existsSync(resolved)) {
            issues.push(
              `${file}: superseded-by target does not exist (${target})`
            );
          }
        }
      }
    }
    expect(issues).toEqual([]);
  });

  test('README_en.md mirrors README.md section for section', () => {
    expect(headingLevels('README_en.md')).toEqual(headingLevels('README.md'));
  });

  test('root AGENTS.md stays within a strict 1024-byte always-loaded budget', () => {
    const bytes = fs.statSync(path.join(root, 'AGENTS.md')).size;
    expect(bytes).toBeLessThanOrEqual(1024);
  });

  test('every workspace skill disables implicit model auto-invocation', () => {
    const skillFiles = tracked.filter((file) =>
      /^\.agents\/skills\/[^/]+\/SKILL\.md$/.test(file)
    );
    const autoLoaded = skillFiles.filter((file) => {
      const text = fs.readFileSync(path.join(root, file), 'utf8');
      return !/^disable-model-invocation:\s*true$/m.test(text);
    });
    expect(autoLoaded).toEqual([]);
  });
});
