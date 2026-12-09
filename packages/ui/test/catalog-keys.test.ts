import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vite-plus/test';
import { CARD_CHROME_KEYS, GAME_ICON_KEYS } from '../src/game/index';

const extractRsPath = resolve(
  import.meta.dirname,
  '../../../bazaarplusplus-installer/src-tauri/card-catalog/src/extract.rs'
);

function parseRustTupleKeys(source: string, constName: string): string[] {
  const start = source.indexOf(`const ${constName}:`);
  if (start < 0) throw new Error(`Missing const ${constName} in extract.rs`);
  const eq = source.indexOf('= [', start);
  const end = source.indexOf('];', eq);
  if (eq < 0 || end < 0) {
    throw new Error(`Unterminated array for const ${constName}`);
  }
  const body = source.slice(eq + 3, end);
  return Array.from(body.matchAll(/\(\s*"([a-z0-9-]+)"\s*,/g), (m) => m[1]);
}

describe('catalog-keys Rust parity', () => {
  const extractRs = readFileSync(extractRsPath, 'utf8');

  it('matches UI_ICONS from extract.rs 1:1', () => {
    const rustIcons = parseRustTupleKeys(extractRs, 'UI_ICONS');
    expect(rustIcons).toHaveLength(48);
    expect([...GAME_ICON_KEYS]).toEqual(rustIcons);
  });

  it('matches CARD_CHROME_SPRITES from extract.rs 1:1', () => {
    const rustChrome = parseRustTupleKeys(extractRs, 'CARD_CHROME_SPRITES');
    expect(rustChrome).toHaveLength(31);
    expect([...CARD_CHROME_KEYS]).toEqual(rustChrome);
  });
});
