import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vite-plus/test';

import {
  buildTailwindTheme,
  buildTokensCss,
  colorLiterals,
  findUndefinedStyleVars,
  pxFontSizes,
  themeInitialResets,
  tokenNames,
  unprefixedClasses
} from './build.ts';

const designDir = path.dirname(fileURLToPath(import.meta.url));
const tokens = JSON.parse(
  fs.readFileSync(path.join(designDir, 'tokens.json'), 'utf8')
);

describe('pxFontSizes', () => {
  it('rejects a px font size and names its line', () => {
    const css =
      '.bpp-a {\n  color: var(--bpp-text-1);\n  font-size: 14px;\n}\n';
    expect(pxFontSizes(css)).toEqual([
      'packages/ui/styles/primitives.css:3 sets font-size: 14px; use a --bpp-type-* token'
    ]);
  });

  it('accepts a --bpp-type-* token', () => {
    expect(
      pxFontSizes('.bpp-a { font-size: var(--bpp-type-caption); }')
    ).toEqual([]);
  });

  it('accepts a relative em size', () => {
    expect(pxFontSizes('.bpp-mono { font-size: 0.94em; }')).toEqual([]);
  });

  it('ignores a px size inside a comment', () => {
    expect(pxFontSizes('/* font-size: 15px */\n.bpp-a {}')).toEqual([]);
  });
});

describe('findUndefinedStyleVars', () => {
  const known = tokenNames(tokens);

  it('accepts known --bpp-* tokens and locally declared --bpp-* vars', () => {
    const css = `
      .bpp-a {
        --bpp-local: var(--bpp-accent);
        color: var(--bpp-local);
        cursor: var(--bpp-cursor-interactive);
      }
    `;
    expect(findUndefinedStyleVars(css, known)).toEqual([]);
  });

  it('rejects unprefixed vars even when declared locally', () => {
    const css = `
      .bpp-a {
        --local: var(--text-1);
        color: var(--local);
      }
    `;
    expect(findUndefinedStyleVars(css, known)).toEqual(['local', 'text-1']);
  });

  it('rejects unknown --bpp-* tokens', () => {
    expect(
      findUndefinedStyleVars('.bpp-a { color: var(--bpp-missing); }', known)
    ).toEqual(['bpp-missing']);
  });
});

describe('colorLiterals', () => {
  it('rejects hex, rgb/rgba, hsl, and oklch literals', () => {
    const css = [
      '.bpp-a {',
      '  color: #fff;',
      '  background: rgba(0, 0, 0, 0.5);',
      '  border-color: hsl(20 50% 50%);',
      '  outline-color: oklch(0.7 0.1 50);',
      '}'
    ].join('\n');
    expect(colorLiterals(css, 'test.css')).toEqual([
      'test.css:2 uses hardcoded color literal #fff; use a --bpp-* token or color-mix()',
      'test.css:3 uses hardcoded color literal rgba(; use a --bpp-* token or color-mix()',
      'test.css:4 uses hardcoded color literal hsl(; use a --bpp-* token or color-mix()',
      'test.css:5 uses hardcoded color literal oklch(; use a --bpp-* token or color-mix()'
    ]);
  });

  it('accepts tokens, color-mix(), and comments', () => {
    const css = [
      '/* #ffffff rgba(0, 0, 0, 0.5) */',
      '.bpp-a {',
      '  color: var(--bpp-text-1);',
      '  background: color-mix(in srgb, var(--bpp-bg-canvas) 80%, transparent);',
      '}'
    ].join('\n');
    expect(colorLiterals(css, 'test.css')).toEqual([]);
  });
});

describe('unprefixedClasses', () => {
  it('rejects standalone unprefixed class selectors', () => {
    const css = [
      '@layer components {',
      '  .mono { font-family: var(--bpp-font-mono); }',
      '  .is-warning > .bpp-banner-icon { color: var(--bpp-warning); }',
      '  .bpp-parent .child { color: var(--bpp-text-1); }',
      '  button.plain { color: var(--bpp-text-1); }',
      '}'
    ].join('\n');
    expect(unprefixedClasses(css, 'test.css')).toEqual([
      'test.css:2 defines unprefixed class .mono; prefix with .bpp- or compound onto a .bpp-* selector',
      'test.css:3 defines unprefixed class .is-warning; prefix with .bpp- or compound onto a .bpp-* selector',
      'test.css:4 defines unprefixed class .child; prefix with .bpp- or compound onto a .bpp-* selector',
      'test.css:5 defines unprefixed class .plain; prefix with .bpp- or compound onto a .bpp-* selector'
    ]);
  });

  it('accepts .bpp-* selectors and compound modifiers anchored to .bpp-*', () => {
    const css = [
      '@layer components {',
      '  .bpp-mono { font-size: 0.94em; }',
      '  .bpp-badge.no-dot::before { display: none; }',
      '  .bpp-banner.is-warning > .bpp-banner-icon { color: var(--bpp-warning); }',
      "  .bpp-card[data-url='a.b'].is-sm { background: url('./icon.webp'); }",
      '  @keyframes bpp-pulse { 50% { opacity: 0.3; } }',
      '}'
    ].join('\n');
    expect(unprefixedClasses(css, 'test.css')).toEqual([]);
  });
});

describe('themeInitialResets', () => {
  it('rejects : initial namespace resets', () => {
    expect(
      themeInitialResets('@theme inline {\n  --color-*: initial;\n}\n')
    ).toHaveLength(1);
    expect(
      themeInitialResets(
        '@theme inline {\n  --color-bpp-panel: var(--bpp-bg-panel);\n}\n'
      )
    ).toEqual([]);
  });
});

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
    expect(themeInitialResets(css)).toEqual([]);
    expect(css).toContain('--color-bpp-panel: var(--bpp-bg-panel);');
    expect(css).toContain('--radius-bpp-control: var(--bpp-r-control);');
    expect(css).toContain('--font-bpp-sans: var(--bpp-font-ui);');
    expect(css).toContain('--font-bpp-mono: var(--bpp-font-mono);');
    expect(css).toContain('--text-bpp-body: var(--bpp-type-body);');
    expect(css).not.toContain('--color-bpp-card-');
    expect(css).not.toContain('--color-bpp-ingame-');
  });
});
