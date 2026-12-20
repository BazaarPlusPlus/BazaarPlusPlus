import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const uiRoot = path.resolve(import.meta.dirname, '..');
const snapshotPath = path.join(uiRoot, 'src/catalog/api-surface.snapshot.json');

export type UiSurface = {
  entrypoints: Record<string, string[]>;
  css: { customProperties: string[]; classes: string[] };
};

export function exportedSymbols(declaration: string): string[] {
  const symbols = new Set<string>();
  for (const match of declaration.matchAll(
    /export\s+(?:declare\s+)?(?:type\s+)?(?:const|let|var|function|class|interface|type|enum)\s+([A-Za-z_$][\w$]*)/g
  ))
    symbols.add(match[1]);
  for (const match of declaration.matchAll(
    /export\s+(?:type\s+)?\{([\s\S]*?)\}(?:\s+from\s+[^;]+)?;/g
  )) {
    for (const item of match[1].split(',')) {
      const symbol = item
        .trim()
        .replace(/^type\s+/, '')
        .split(/\s+as\s+/)
        .at(-1);
      if (symbol && /^[A-Za-z_$][\w$]*$/.test(symbol)) symbols.add(symbol);
    }
  }
  return [...symbols].toSorted();
}

export function cssSurfaceFromSources(
  sources: readonly string[]
): UiSurface['css'] {
  const customProperties = new Set<string>();
  const classes = new Set<string>();
  for (const source of sources) {
    const css = source.replace(/\/\*[\s\S]*?\*\//g, '');
    for (const match of css.matchAll(/--[A-Za-z0-9_-]*bpp-[A-Za-z0-9_-]+/gi))
      customProperties.add(match[0]);
    for (const match of css.matchAll(/\.bpp-[A-Za-z0-9_-]+/g))
      classes.add(match[0].slice(1));
  }
  return {
    customProperties: [...customProperties].toSorted(),
    classes: [...classes].toSorted()
  };
}

function cssSurface(): UiSurface['css'] {
  const styleRoot = path.join(uiRoot, 'styles');
  const sources = fs
    .readdirSync(styleRoot)
    .filter((file) => file.endsWith('.css'))
    .map((file) => fs.readFileSync(path.join(styleRoot, file), 'utf8'));
  return cssSurfaceFromSources(sources);
}

export function currentSurface(): UiSurface {
  const entrypointFiles = {
    '.': 'index.d.ts',
    './game': 'game/index.d.ts',
    './catalog': 'catalog/index.d.ts'
  } as const;
  const entrypoints = Object.fromEntries(
    Object.entries(entrypointFiles).map(([entrypoint, relativeFile]) => {
      const file = path.join(uiRoot, 'dist', relativeFile);
      if (!fs.existsSync(file))
        throw new Error(
          `Missing ${file}. Run the UI build before checking its API surface.`
        );
      return [entrypoint, exportedSymbols(fs.readFileSync(file, 'utf8'))];
    })
  );
  return { entrypoints, css: cssSurface() };
}

function addedOrRemoved(expected: string[], actual: string[]): string {
  const expectedSet = new Set(expected);
  const actualSet = new Set(actual);
  const added = actual.filter((value) => !expectedSet.has(value));
  const removed = expected.filter((value) => !actualSet.has(value));
  return `added=[${added.join(', ')}] removed=[${removed.join(', ')}]`;
}

export function surfaceDiff(expected: UiSurface, actual: UiSurface): string[] {
  const differences: string[] = [];
  for (const entrypoint of new Set([
    ...Object.keys(expected.entrypoints),
    ...Object.keys(actual.entrypoints)
  ])) {
    const before = expected.entrypoints[entrypoint] ?? [];
    const after = actual.entrypoints[entrypoint] ?? [];
    if (JSON.stringify(before) !== JSON.stringify(after))
      differences.push(
        `entrypoint ${entrypoint}: ${addedOrRemoved(before, after)}`
      );
  }
  for (const key of ['customProperties', 'classes'] as const) {
    if (JSON.stringify(expected.css[key]) !== JSON.stringify(actual.css[key]))
      differences.push(
        `css ${key}: ${addedOrRemoved(expected.css[key], actual.css[key])}`
      );
  }
  return differences;
}

export function main(argv = process.argv): void {
  const actual = currentSurface();
  const update = argv.includes('--update');
  if (update) {
    fs.writeFileSync(snapshotPath, `${JSON.stringify(actual, null, 2)}\n`);
    console.log(`Updated ${path.relative(process.cwd(), snapshotPath)}`);
    return;
  }
  if (!fs.existsSync(snapshotPath))
    throw new Error(`Missing ${snapshotPath}. Run this tool with --update.`);
  const expected = JSON.parse(
    fs.readFileSync(snapshotPath, 'utf8')
  ) as UiSurface;
  const differences = surfaceDiff(expected, actual);
  if (differences.length) {
    throw new Error(
      `UI public API or CSS surface changed. ${differences.join('; ')}`
    );
  }
  console.log('UI public API and CSS surface match the snapshot.');
}

if (path.resolve(process.argv[1] ?? '') === fileURLToPath(import.meta.url))
  main();
