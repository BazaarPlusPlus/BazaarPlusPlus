#!/usr/bin/env node
import fs from 'node:fs';
import path from 'node:path';
import process from 'node:process';
import { brandAssets } from './brand.ts';

type TokenValue = string | Record<string, string>;

interface DesignToken {
  name: string;
  value: TokenValue;
  usage: string;
}

interface DesignTokenGroup {
  tokens: DesignToken[];
}

interface DesignTokens {
  color: DesignTokenGroup & { themes: { id: string }[] };
  type: {
    families: Record<string, string>;
    groups: { styles: { name: string; fontSize: string }[] }[];
  };
  spacing: DesignTokenGroup;
  radius: DesignTokenGroup;
  shadow: DesignTokenGroup;
  size: DesignTokenGroup;
  motion: DesignTokenGroup;
}

type TokenFamily =
  | 'color'
  | 'spacing'
  | 'radius'
  | 'size'
  | 'shadow'
  | 'motion';

const INGAME_PREFIX = 'ingame-';
const CARD_PREFIX = 'card-';
const CSS_VAR_PREFIX = 'bpp-';
const INGAME_SHARED_SIZES = ['control-md', 'control-sm', 'badge-height'];
const FAMILIES: readonly TokenFamily[] = [
  'color',
  'spacing',
  'radius',
  'size',
  'shadow',
  'motion'
];
const FAMILY_TITLES: Record<TokenFamily, string> = {
  color: 'Color',
  spacing: 'Spacing',
  radius: 'Radius',
  size: 'Size',
  shadow: 'Shadow',
  motion: 'Motion'
};

function readTokens(): DesignTokens {
  return JSON.parse(
    fs.readFileSync(path.join(import.meta.dirname, 'tokens.json'), 'utf8')
  ) as DesignTokens;
}

function rawTokenValue(token: DesignToken, theme: string): string {
  return typeof token.value === 'string' ? token.value : token.value[theme];
}

function cssValue(token: DesignToken, theme: string): string {
  const raw = rawTokenValue(token, theme);
  const alias = /^\{([A-Za-z0-9][A-Za-z0-9_.-]*)\}$/.exec(raw);
  return alias ? `var(--${CSS_VAR_PREFIX}${alias[1]})` : raw;
}

export function buildTokensCss(tokens: DesignTokens): string {
  const theme = tokens.color.themes[0].id;
  const lines = [
    '/* BazaarPlusPlus design tokens, generated from design/tokens.json by',
    '   `just design::build`. Do not edit: change design/tokens.json and rebuild. */',
    ':root {'
  ];
  let firstSection = true;
  const pushSection = (title: string): void => {
    if (!firstSection) lines.push('');
    firstSection = false;
    lines.push(`  /* ${title} */`);
  };
  for (const family of FAMILIES) {
    const list = tokens[family].tokens.filter(
      (token) => !token.name.startsWith(INGAME_PREFIX)
    );
    if (list.length === 0) continue;
    pushSection(FAMILY_TITLES[family]);
    for (const token of list) {
      lines.push(
        `  --${CSS_VAR_PREFIX}${token.name}: ${cssValue(token, theme)};`
      );
    }
  }
  pushSection('Type');
  for (const [key, stack] of Object.entries(tokens.type.families)) {
    lines.push(`  --${CSS_VAR_PREFIX}font-${key}: ${stack};`);
  }
  for (const style of typeStyles(tokens)) {
    lines.push(`  --${CSS_VAR_PREFIX}type-${style.name}: ${style.size}px;`);
  }
  pushSection('Interaction');
  lines.push(`  --${CSS_VAR_PREFIX}cursor-interactive: pointer;`);
  lines.push('}', '');
  return lines.join('\n');
}

function tailwindColorName(token: string): string {
  return token.startsWith('bg-') ? token.slice('bg-'.length) : token;
}

export function buildTailwindTheme(tokens: DesignTokens): string {
  const lines = [
    '/* BazaarPlusPlus Tailwind bridge, generated from design/tokens.json by',
    '   `just design::build`. Do not edit: change design/tokens.json and rebuild.',
    '   Additive utilities read :root tokens from tokens.css: bg-bpp-panel,',
    '   text-bpp-text-2, border-bpp-line, rounded-bpp-control, text-bpp-body. */',
    '@theme inline {'
  ];
  for (const token of tokens.color.tokens) {
    if (
      token.name.startsWith(INGAME_PREFIX) ||
      token.name.startsWith(CARD_PREFIX)
    )
      continue;
    lines.push(
      `  --color-${CSS_VAR_PREFIX}${tailwindColorName(token.name)}: var(--${CSS_VAR_PREFIX}${token.name});`
    );
  }
  lines.push('');
  for (const token of tokens.radius.tokens) {
    if (!token.name.startsWith('r-')) {
      throw new Error(`radius token ${token.name} needs the r- prefix`);
    }
    lines.push(
      `  --radius-${CSS_VAR_PREFIX}${token.name.slice('r-'.length)}: var(--${CSS_VAR_PREFIX}${token.name});`
    );
  }
  lines.push(
    '',
    `  --font-${CSS_VAR_PREFIX}sans: var(--${CSS_VAR_PREFIX}font-ui);`,
    `  --font-${CSS_VAR_PREFIX}mono: var(--${CSS_VAR_PREFIX}font-mono);`,
    ''
  );
  for (const style of typeStyles(tokens)) {
    lines.push(
      `  --text-${CSS_VAR_PREFIX}${style.name}: var(--${CSS_VAR_PREFIX}type-${style.name});`
    );
  }
  lines.push('}', '');
  return lines.join('\n');
}

function resolveColor(
  tokens: DesignTokens,
  name: string,
  seen: Set<string> = new Set()
): string | undefined {
  const token = tokens.color.tokens.find((entry) => entry.name === name);
  if (!token || seen.has(name)) return undefined;
  seen.add(name);
  const raw = rawTokenValue(token, tokens.color.themes[0].id);
  const alias = /^\{([A-Za-z0-9][A-Za-z0-9_.-]*)\}$/.exec(raw);
  return alias ? resolveColor(tokens, alias[1], seen) : raw.toLowerCase();
}

function pascalCase(name: string): string {
  return name
    .split('-')
    .map((part) => part.charAt(0).toUpperCase() + part.slice(1))
    .join('');
}

function hexChannels(hex: string | undefined): string[] {
  const match = /^#([0-9a-f]{6})([0-9a-f]{2})?$/.exec(String(hex));
  if (!match)
    throw new Error(`in-game colours must be #rrggbb[aa], got ${hex}`);
  const bytes = [0, 2, 4].map((i) => parseInt(match[1].slice(i, i + 2), 16));
  bytes.push(match[2] ? parseInt(match[2], 16) : 255);
  return bytes.map((byte) =>
    byte === 0 ? '0f' : byte === 255 ? '1f' : `${byte}f / 255f`
  );
}

function androidColor(value: string | undefined): string {
  const hex = /^#([0-9a-f]{6})([0-9a-f]{2})?$/i.exec(String(value));
  if (hex) return `#${(hex[2] ?? 'ff') + hex[1]}`.toUpperCase();
  const rgba = /^rgba\(\s*(\d+),\s*(\d+),\s*(\d+),\s*([0-9.]+)\s*\)$/.exec(
    String(value)
  );
  if (!rgba)
    throw new Error(`Android colours must be hex or rgba(), got ${value}`);
  const byte = (n: number | string): string =>
    Number(n).toString(16).padStart(2, '0');
  const alpha = Math.round(Number(rgba[4]) * 255);
  return `#${byte(alpha)}${byte(rgba[1])}${byte(rgba[2])}${byte(rgba[3])}`.toUpperCase();
}

const androidName = (name: string): string => `bpp_${name.replace(/-/g, '_')}`;

const appColors = (tokens: DesignTokens): DesignToken[] =>
  tokens.color.tokens.filter(
    (token) =>
      !token.name.startsWith(INGAME_PREFIX) &&
      !token.name.startsWith('hero-') &&
      !token.name.startsWith(CARD_PREFIX)
  );

function typeStyles(tokens: DesignTokens) {
  return tokens.type.groups.flatMap((group) =>
    group.styles.map((style) => {
      const size = /^(\d+)px$/.exec(style.fontSize);
      if (!size) throw new Error(`type style ${style.name} needs a px size`);
      return { name: style.name, size: Number(size[1]) };
    })
  );
}

function buildAndroidTokens(tokens: DesignTokens): string {
  const lines = [
    '<?xml version="1.0" encoding="utf-8"?>',
    '<!-- BazaarPlusPlus design tokens, generated from design/tokens.json by',
    '     `just design::build`. Do not edit: change design/tokens.json and rebuild. -->',
    '<resources>'
  ];
  for (const token of appColors(tokens)) {
    lines.push(
      `  <color name="${androidName(token.name)}">${androidColor(resolveColor(tokens, token.name))}</color>`
    );
  }
  for (const family of ['spacing', 'radius', 'size'] as const) {
    for (const token of tokens[family].tokens) {
      if (token.name.startsWith(INGAME_PREFIX)) continue;
      const px = /^(\d+)px$/.exec(cssValue(token, tokens.color.themes[0].id));
      if (!px) continue;
      lines.push(
        `  <dimen name="${androidName(token.name)}">${px[1]}dp</dimen>`
      );
    }
  }
  // Type sizes in sp, so they follow the system font scale.
  for (const style of typeStyles(tokens)) {
    lines.push(
      `  <dimen name="${androidName(`type-${style.name}`)}">${style.size}sp</dimen>`
    );
  }
  lines.push('</resources>', '');
  return lines.join('\n');
}

function buildInGameTheme(tokens: DesignTokens, namespace: string): string {
  const lines = [
    '// <auto-generated>',
    '// BazaarPlusPlus in-game theme, generated from design/tokens.json by',
    '// `just design::build`. Do not edit: change the ingame-* tokens and rebuild.',
    '// </auto-generated>',
    '#nullable enable',
    'using UnityEngine;',
    '',
    `namespace ${namespace};`,
    '',
    '/// <summary>The colours BPP draws in game, shared by the Desktop UI and the Mobile UI.</summary>',
    'internal static class InGameTheme',
    '{'
  ];
  const list = tokens.color.tokens.filter((token) =>
    token.name.startsWith(INGAME_PREFIX)
  );
  list.forEach((token, index) => {
    const hex = resolveColor(tokens, token.name);
    const [r, g, b, a] = hexChannels(hex);
    if (index > 0) lines.push('');
    lines.push(
      `    /// <summary>${token.usage.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')}</summary>`,
      `    public static readonly Color ${pascalCase(token.name.slice(INGAME_PREFIX.length))} = new(${r}, ${g}, ${b}, ${a});`
    );
  });
  lines.push(
    '',
    '    /// <summary>The same colour at another opacity, for rules and tints drawn at a fraction.</summary>',
    '    public static Color WithAlpha(Color color, float alpha) =>',
    '        new(color.r, color.g, color.b, alpha);',
    '}',
    ''
  );
  return lines.join('\n');
}

function buildInGameSizes(tokens: DesignTokens, namespace: string): string {
  const lines = [
    '// <auto-generated>',
    '// BazaarPlusPlus in-game sizes, generated from design/tokens.json by',
    '// `just design::build`. Do not edit: change the tokens and rebuild.',
    '// </auto-generated>',
    '#nullable enable',
    '',
    `namespace ${namespace};`,
    '',
    '/// <summary>The sizes the Desktop UI kit draws with, in canvas units.</summary>',
    'internal static class InGameSizes',
    '{'
  ];
  const theme = tokens.color.themes[0].id;
  const list = [
    ...tokens.size.tokens.filter(
      (token) =>
        INGAME_SHARED_SIZES.includes(token.name) ||
        token.name.startsWith(INGAME_PREFIX)
    ),
    ...tokens.spacing.tokens
  ];
  list.forEach((token, index) => {
    const px = /^(\d+)px$/.exec(cssValue(token, theme));
    if (!px) throw new Error(`${token.name} is not a px size`);
    const name = token.name.startsWith(INGAME_PREFIX)
      ? token.name.slice(INGAME_PREFIX.length)
      : token.name;
    if (index > 0) lines.push('');
    lines.push(
      `    /// <summary>${token.usage.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')}</summary>`,
      `    public const float ${pascalCase(name)} = ${px[1]}f;`
    );
  });
  lines.push('}', '');
  return lines.join('\n');
}

function rgbHex(tokens: DesignTokens, name: string): string {
  const color = resolveColor(tokens, name);
  if (!color || !/^#[0-9a-f]{6}$/.test(color)) {
    throw new Error(`${name} must resolve to #rrggbb, got ${color}`);
  }
  return color;
}

// Core formats the touch label as rich text without a Unity reference.
function buildSupporterColors(tokens: DesignTokens): string {
  const hex = (name: string) =>
    rgbHex(tokens, `ingame-${name}`).slice(1).toUpperCase();
  return `// <auto-generated>
// Generated from design/tokens.json by \`just design::build\`. Do not edit.
// </auto-generated>
#nullable enable

namespace BazaarPlusPlus.Game.Supporters;

public sealed partial class BPPSupporterAttribution
{
    public const string MutedHex = "${hex('ink-muted')}";

    public static string TierHex(int tier) =>
        tier switch
        {
            >= 4 => "${hex('supporter-4')}",
            3 => "${hex('supporter-3')}",
            2 => "${hex('supporter-2')}",
            _ => "${hex('supporter-1')}",
        };
}
`;
}

function buildHeroColors(tokens: DesignTokens): string {
  const entries = tokens.color.tokens
    .filter(({ name }) => name.startsWith('hero-'))
    .map(({ name }) => {
      const id =
        name === 'hero-dragons'
          ? 'TheDragons'
          : pascalCase(name.slice('hero-'.length));
      return `  ${id}: { hex: '${rgbHex(tokens, name)}', css: 'var(--bpp-${name})' }`;
    });
  return [
    '// Generated from design/tokens.json by `just design::build`. Do not edit.',
    'export const heroColors = {',
    entries.join(',\n'),
    '};',
    ''
  ].join('\n');
}

function tokenOutputs(tokens: DesignTokens): Record<string, string> {
  const mod = 'bazaarplusplus-mod/src';
  const desktop = 'BazaarPlusPlus.Infrastructure.UiTokens';
  const uiTokens = `${mod}/BazaarPlusPlus/Infrastructure/UiTokens`;
  return {
    'packages/ui/styles/tokens.css': buildTokensCss(tokens),
    'packages/ui/styles/theme.css': buildTailwindTheme(tokens),
    'packages/ui/src/game/hero-colors.g.ts': buildHeroColors(tokens),
    [`${uiTokens}/InGameTheme.g.cs`]: buildInGameTheme(tokens, desktop),
    [`${uiTokens}/InGameSizes.g.cs`]: buildInGameSizes(tokens, desktop),
    [`${mod}/BazaarPlusPlus.Mobile/Ui/InGameTheme.g.cs`]: buildInGameTheme(
      tokens,
      'BazaarPlusPlus.Mobile.Ui'
    ),
    [`${mod}/BazaarPlusPlus.Core/Game/Supporters/BPPSupporterAttribution.Colors.g.cs`]:
      buildSupporterColors(tokens),
    'bazaarplusplus-android/app/src/main/res/values/bpp_tokens.xml':
      buildAndroidTokens(tokens)
  };
}

if (import.meta.main) {
  const check = process.argv.includes('--check');
  const outputs = { ...tokenOutputs(readTokens()), ...brandAssets() };
  for (const [file, source] of Object.entries(outputs)) {
    const target = path.resolve(import.meta.dirname, '..', file);
    if (
      fs.existsSync(target) &&
      fs.readFileSync(target).equals(Buffer.from(source))
    )
      continue;
    if (check) {
      console.error(`${file} is stale. Run \`just design::build\`.`);
      process.exitCode = 1;
    } else {
      fs.mkdirSync(path.dirname(target), { recursive: true });
      fs.writeFileSync(target, source);
      console.log(`Wrote ${file}`);
    }
  }
}
