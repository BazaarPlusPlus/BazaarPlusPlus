import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vite-plus/test';

import { buildTailwindTheme, buildTokensCss } from './build.ts';

const designDir = path.dirname(fileURLToPath(import.meta.url));
const tokens = JSON.parse(
  fs.readFileSync(path.join(designDir, 'tokens.json'), 'utf8')
);

describe('generated CSS outputs', () => {
  it('emits --bpp-* tokens without :root color-scheme and with cursor token', () => {
    const css = buildTokensCss(tokens);
    expect(css).not.toContain('color-scheme:');
    expect(css).toContain('--bpp-bg-panel: #1d1c1a;');
    expect(css).toContain('--bpp-hero-unknown: var(--bpp-text-3);');
    expect(css).toContain('--bpp-card-gem-damage: #c72a2a;');
    expect(css).toContain('--bpp-cursor-interactive: pointer;');
    expect(css).not.toContain('--bpp-ingame-');
  });

  it('emits additive Tailwind theme entries without resets or card-* tokens', () => {
    const css = buildTailwindTheme(tokens);
    expect(css).not.toMatch(/:\s*initial\b/);
    expect(css).toContain('--color-bpp-panel: var(--bpp-bg-panel);');
    expect(css).toContain('--radius-bpp-control: var(--bpp-r-control);');
    expect(css).toContain('--font-bpp-sans: var(--bpp-font-ui);');
    expect(css).toContain('--font-bpp-mono: var(--bpp-font-mono);');
    expect(css).toContain('--text-bpp-body: var(--bpp-type-body);');
    expect(css).not.toContain('--color-bpp-card-');
    expect(css).not.toContain('--color-bpp-ingame-');
  });
});
