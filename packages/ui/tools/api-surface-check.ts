import fs from 'node:fs';
import path from 'node:path';

const uiRoot = path.resolve(import.meta.dirname, '..');
const snapshotPath = path.join(uiRoot, 'src/catalog/api-surface.snapshot.json');

function exportedSymbols(declaration: string): string[] {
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
        .split(/\s+as\s+/)[0];
      if (/^[A-Za-z_$][\w$]*$/.test(symbol)) symbols.add(symbol);
    }
  }
  return [...symbols].toSorted();
}

function cssSurface(): { customProperties: string[]; classes: string[] } {
  const customProperties = new Set<string>();
  const classes = new Set<string>();
  for (const file of fs.readdirSync(path.join(uiRoot, 'styles'))) {
    if (!file.endsWith('.css')) continue;
    const source = fs.readFileSync(path.join(uiRoot, 'styles', file), 'utf8');
    for (const match of source.matchAll(/--bpp-[A-Za-z0-9_-]+/g))
      customProperties.add(match[0]);
    for (const match of source.matchAll(/\.bpp-[A-Za-z0-9_-]+/g))
      classes.add(match[0].slice(1));
  }
  return {
    customProperties: [...customProperties].toSorted(),
    classes: [...classes].toSorted()
  };
}

function currentSurface() {
  const entrypoints = Object.fromEntries(
    (['.', './game'] as const).map((entrypoint) => {
      const file = path.join(
        uiRoot,
        'dist',
        entrypoint === '.' ? 'index.d.ts' : 'game/index.d.ts'
      );
      if (!fs.existsSync(file))
        throw new Error(
          `Missing ${file}. Run the UI build before checking its API surface.`
        );
      return [entrypoint, exportedSymbols(fs.readFileSync(file, 'utf8'))];
    })
  );
  return { entrypoints, css: cssSurface() };
}

const actual = currentSurface();
const update = process.argv.includes('--update');
if (update) {
  fs.writeFileSync(snapshotPath, `${JSON.stringify(actual, null, 2)}\n`);
  console.log(`Updated ${path.relative(process.cwd(), snapshotPath)}`);
} else {
  if (!fs.existsSync(snapshotPath))
    throw new Error(`Missing ${snapshotPath}. Run this tool with --update.`);
  const expected = JSON.parse(fs.readFileSync(snapshotPath, 'utf8'));
  if (JSON.stringify(expected) !== JSON.stringify(actual)) {
    throw new Error(
      'UI public API or CSS surface changed. Review the diff and rerun with --update to accept it.'
    );
  }
  console.log('UI public API and CSS surface match the snapshot.');
}
