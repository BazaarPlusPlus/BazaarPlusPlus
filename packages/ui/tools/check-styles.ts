import fs from 'node:fs';
import path from 'node:path';

const CSS_VAR_PREFIX = 'bpp-';
const TAILWIND_THEME = 'packages/ui/styles/theme.css';
const styles = path.resolve(import.meta.dirname, '../styles');

function stripCommentsPreserveLines(css: string): string {
  return css.replace(/\/\*[\s\S]*?\*\//g, (comment) =>
    comment.replace(/[^\n]/g, ' ')
  );
}

function declaredVars(css: string): Set<string> {
  return new Set(
    [...css.matchAll(/(?:^|[;{\s])--(bpp-[\w-]+)\s*:/g)].map(
      (match) => match[1]
    )
  );
}

export function findUndefinedStyleVars(
  css: string,
  known: ReadonlySet<string>
): string[] {
  const text = stripCommentsPreserveLines(css);
  const declared = declaredVars(text);
  return [...new Set([...text.matchAll(/var\(--([\w-]+)/g)].map((m) => m[1]))]
    .filter(
      (name) =>
        !name.startsWith(CSS_VAR_PREFIX) ||
        (!known.has(name) && !declared.has(name))
    )
    .toSorted();
}

export function colorLiterals(
  css: string,
  file = 'packages/ui/styles/game.css'
): string[] {
  const problems: string[] = [];
  const text = stripCommentsPreserveLines(css);
  const pattern =
    /#(?:[0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{4}|[0-9a-fA-F]{3})\b|\b(?:rgba?|hsla?|oklch|oklab|lab|lch|hwb)\s*\(/g;
  text.split('\n').forEach((line, index) => {
    const scrubbed = line.replace(/url\([^)]*\)/g, 'url()');
    for (const match of scrubbed.matchAll(pattern)) {
      problems.push(
        `${file}:${index + 1} uses hardcoded color literal ${match[0]}; use a --bpp-* token or color-mix()`
      );
    }
  });
  return problems;
}

export function unprefixedClasses(
  css: string,
  file = 'packages/ui/styles/primitives.css'
): string[] {
  const problems: string[] = [];
  const text = stripCommentsPreserveLines(css);
  const stack: ('keyframes' | 'other')[] = [];
  let headerStart = 0;
  let quote: string | null = null;

  for (let i = 0; i < text.length; i += 1) {
    const ch = text[i];
    if (quote) {
      if (ch === '\\') {
        i += 1;
      } else if (ch === quote) {
        quote = null;
      }
      continue;
    }
    if (ch === "'" || ch === '"') {
      quote = ch;
      continue;
    }
    if (ch === ';') {
      headerStart = i + 1;
      continue;
    }
    if (ch === '}') {
      stack.pop();
      headerStart = i + 1;
      continue;
    }
    if (ch === '{') {
      const rawHeader = text.slice(headerStart, i);
      const trimmed = rawHeader.trim();
      const inKeyframes = stack.includes('keyframes');
      if (trimmed.startsWith('@')) {
        stack.push(
          /^@(?:-webkit-)?keyframes\b/i.test(trimmed) ? 'keyframes' : 'other'
        );
      } else {
        stack.push('other');
        if (!inKeyframes && trimmed.length > 0) {
          const masked = rawHeader.replace(/\[[^\]]*\]/g, (attr) =>
            attr.replace(/[^\n]/g, '_')
          );
          const leadingOffset = headerStart;
          for (const chunkMatch of masked.matchAll(/[^\s>+~,()]+/g)) {
            const chunk = chunkMatch[0];
            const classes = [...chunk.matchAll(/\.(-?[_a-zA-Z][\w-]*)/g)].map(
              (m) => ({
                name: m[1],
                offset: leadingOffset + chunkMatch.index + m.index
              })
            );
            if (classes.length === 0) continue;
            if (!classes.some((c) => c.name.startsWith(CSS_VAR_PREFIX))) {
              for (const cls of classes) {
                const line = text.slice(0, cls.offset).split('\n').length;
                problems.push(
                  `${file}:${line} defines unprefixed class .${cls.name}; prefix with .bpp- or compound onto a .bpp-* selector`
                );
              }
            }
          }
        }
      }
      headerStart = i + 1;
    }
  }
  return problems;
}

export function themeInitialResets(
  css: string,
  file = TAILWIND_THEME
): string[] {
  const text = stripCommentsPreserveLines(css);
  if (/:\s*initial\b/.test(text)) {
    return [`${file} must not reset Tailwind namespaces with ': initial'`];
  }
  return [];
}

export function pxFontSizes(
  css: string,
  file = 'packages/ui/styles/primitives.css'
): string[] {
  const problems: string[] = [];
  const text = stripCommentsPreserveLines(css);
  text.split('\n').forEach((line, index) => {
    const value = /(?:^|[;{\s])font-size\s*:\s*([^;}]*)/.exec(line)?.[1];
    if (value && /\d(?:\.\d+)?px\b/.test(value)) {
      problems.push(
        `${file}:${index + 1} sets font-size: ${value.trim()}; use a --bpp-type-* token`
      );
    }
  });
  return problems;
}

function read(name: string): string {
  return fs.readFileSync(path.join(styles, name), 'utf8');
}

export function checkStyles(): string[] {
  const known = declaredVars(stripCommentsPreserveLines(read('tokens.css')));
  const problems = themeInitialResets(read('theme.css'));
  for (const name of ['primitives.css', 'game.css']) {
    const file = `packages/ui/styles/${name}`;
    const css = read(name);
    const missing = findUndefinedStyleVars(css, known);
    if (missing.length > 0) {
      problems.push(`${file} reads undefined tokens: ${missing.join(', ')}`);
    }
    problems.push(
      ...pxFontSizes(css, file),
      ...colorLiterals(css, file),
      ...unprefixedClasses(css, file)
    );
  }
  return problems;
}

if (import.meta.main) {
  for (const problem of checkStyles()) {
    console.error(problem);
    process.exitCode = 1;
  }
}
