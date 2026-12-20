import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {
  preparePublishManifest,
  type PackageManifest
} from './publish-manifest';

const uiRoot = path.resolve(import.meta.dirname, '..');
const repoRoot = path.resolve(uiRoot, '../..');
const rootNodeModules = path.join(repoRoot, 'node_modules');

function run(command: string, args: string[], cwd: string): string {
  const result = spawnSync(command, args, {
    cwd,
    encoding: 'utf8',
    env: { ...process.env, CI: 'true' }
  });
  if (result.status !== 0) {
    throw new Error(
      `${command} ${args.join(' ')} failed in ${cwd} (exit ${String(result.status)}):\n${result.stdout}\n${result.stderr}`
    );
  }
  return result.stdout;
}

function linkNodeModule(targetNodeModules: string, name: string) {
  const source = path.join(rootNodeModules, name);
  if (!fs.existsSync(source)) {
    throw new Error(`Missing hoisted workspace dependency: ${source}`);
  }
  const dest = path.join(targetNodeModules, name);
  fs.mkdirSync(path.dirname(dest), { recursive: true });
  fs.symlinkSync(source, dest, 'dir');
}

function setupConsumer(
  baseDir: string,
  name: string,
  tarballPath: string,
  files: Record<string, string>,
  deps: string[]
): string {
  const dir = path.join(baseDir, name);
  const nodeModules = path.join(dir, 'node_modules');
  const pkgDest = path.join(nodeModules, '@bazaarplusplus', 'ui');
  fs.mkdirSync(pkgDest, { recursive: true });
  run('tar', ['-xzf', tarballPath, '--strip-components=1', '-C', pkgDest], dir);
  for (const dep of deps) linkNodeModule(nodeModules, dep);
  const binDir = path.join(rootNodeModules, '.bin');
  if (fs.existsSync(binDir)) {
    fs.symlinkSync(binDir, path.join(nodeModules, '.bin'), 'dir');
  }
  for (const [rel, content] of Object.entries(files)) {
    const filePath = path.join(dir, rel);
    fs.mkdirSync(path.dirname(filePath), { recursive: true });
    fs.writeFileSync(filePath, content);
  }
  return dir;
}

function main() {
  run('bun', ['run', 'build'], uiRoot);

  const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-ui-pack-check-'));
  try {
    const stageDir = path.join(scratch, 'stage');
    fs.mkdirSync(stageDir, { recursive: true });
    const rawManifest = JSON.parse(
      fs.readFileSync(path.join(uiRoot, 'package.json'), 'utf8')
    ) as PackageManifest;
    const publishManifest = preparePublishManifest(rawManifest);
    fs.writeFileSync(
      path.join(stageDir, 'package.json'),
      `${JSON.stringify(publishManifest, null, 2)}\n`
    );
    fs.copyFileSync(
      path.join(uiRoot, 'README.md'),
      path.join(stageDir, 'README.md')
    );
    fs.copyFileSync(
      path.join(repoRoot, 'LICENSE'),
      path.join(stageDir, 'LICENSE')
    );
    fs.cpSync(path.join(uiRoot, 'dist'), path.join(stageDir, 'dist'), {
      recursive: true
    });
    fs.cpSync(path.join(uiRoot, 'styles'), path.join(stageDir, 'styles'), {
      recursive: true
    });

    run('bun', ['pm', 'pack', '--destination', scratch], stageDir);
    const tarballs = fs
      .readdirSync(scratch)
      .filter((entry) => entry.endsWith('.tgz'));
    assert.equal(tarballs.length, 1, 'Expected exactly one .tgz tarball');
    const tarball = path.join(scratch, tarballs[0]);

    const tarEntries = run('tar', ['-tzf', tarball], scratch)
      .trim()
      .split('\n')
      .map((entry) => entry.replace(/^package\//, ''));
    const gameStyles = fs.readFileSync(
      path.join(uiRoot, 'styles/game.css'),
      'utf8'
    );
    const replayIcons = Array.from(
      gameStyles.matchAll(/url\('\.\/(assets\/replay\/[a-z-]+\.webp)'\)/g),
      ([, asset]) => `styles/${asset}`
    );

    for (const required of [
      'package.json',
      'README.md',
      'LICENSE',
      'dist/index.js',
      'dist/index.d.ts',
      'dist/catalog/index.js',
      'dist/catalog/index.d.ts',
      'dist/game/index.js',
      'dist/game/index.d.ts',
      'styles/tokens.css',
      'styles/theme.css',
      'styles/primitives.css',
      'styles/game.css',
      'styles/all.css',
      'styles/fonts/barlow-condensed-600-numeric.woff2',
      'styles/fonts/barlow-condensed-700-numeric.woff2',
      'styles/fonts/OFL.txt',
      ...replayIcons
    ]) {
      assert.ok(
        tarEntries.includes(required),
        `Tarball missing required entry: ${required}`
      );
    }

    for (const font of [
      'styles/fonts/barlow-condensed-600-numeric.woff2',
      'styles/fonts/barlow-condensed-700-numeric.woff2'
    ]) {
      const stat = fs.statSync(path.join(stageDir, font));
      assert.ok(stat.size <= 4096, `${font} should stay a numeric subset`);
    }
    assert.equal(
      /(?:url\s*\(\s*|@import\s+)\s*['"]?(?:https?:)?\/\//i.test(gameStyles),
      false,
      'Badge fonts must be self-hosted'
    );

    const shaderChunks = tarEntries.filter(
      (entry) =>
        entry.startsWith('dist/game/enchantment-fx/programs/') &&
        entry.endsWith('.js')
    );
    assert.ok(
      shaderChunks.length >= 14,
      `Expected >= 14 split shader chunks, got ${shaderChunks.length}`
    );

    for (const forbidden of ['src/', 'test/', 'tools/']) {
      assert.equal(
        tarEntries.some((entry) => entry.startsWith(forbidden)),
        false,
        `Tarball must not include ${forbidden}`
      );
    }

    const packedManifest = JSON.parse(
      run('tar', ['-xOzf', tarball, 'package/package.json'], scratch)
    ) as PackageManifest;
    assert.equal(
      JSON.stringify(packedManifest).includes('@bpp/source'),
      false,
      'Packed manifest must not retain @bpp/source dev condition'
    );
    assert.equal(
      JSON.stringify(packedManifest).includes('workspace:'),
      false,
      'Packed manifest must not retain workspace: protocol'
    );

    const sharedDeps = [
      'react',
      'react-dom',
      '@types/react',
      '@types/react-dom',
      'typescript',
      'vite',
      'vite-plus',
      '@vitejs/plugin-react'
    ];

    const consumerTsconfig = JSON.stringify(
      {
        compilerOptions: {
          target: 'ES2023',
          lib: ['ES2023', 'DOM', 'DOM.Iterable'],
          module: 'ESNext',
          moduleResolution: 'Bundler',
          types: ['vite/client'],
          jsx: 'react-jsx',
          strict: true,
          skipLibCheck: true,
          noEmit: true
        },
        include: ['src']
      },
      null,
      2
    );

    const tailwindConsumer = setupConsumer(
      scratch,
      'consumer-tailwind',
      tarball,
      {
        'package.json': JSON.stringify({
          name: 'consumer-tailwind',
          private: true,
          type: 'module'
        }),
        'tsconfig.json': consumerTsconfig,
        'vite.config.ts': `import { defineConfig } from 'vite-plus';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

export default defineConfig({
  plugins: [tailwindcss(), react()]
});
`,
        'index.html': `<!doctype html>
<html>
  <body>
    <div id="root"></div>
    <script type="module" src="/src/main.tsx"></script>
  </body>
</html>
`,
        'src/app.css': `@import 'tailwindcss';
@import '@bazaarplusplus/ui/tokens.css';
@import '@bazaarplusplus/ui/theme.css';
@import '@bazaarplusplus/ui/styles.css';

:root {
  --accent: #ff00ff;
}
`,
        'src/main.tsx': `import './app.css';
import { createRoot } from 'react-dom/client';
import {
  Badge,
  Button,
  Field,
  FilterPill,
  Input,
  PageHeader,
  Select
} from '@bazaarplusplus/ui';
import {
  CardCatalog,
  CardDetail,
  CardTile,
  HEROES,
  HeroBadge,
  RunOutcomeBadge,
  canonicalHeroKey,
  createCardCatalogClient,
  heroColor,
  heroDisplayKey,
  heroName,
  runOutcomeTier,
  useCardCatalog
} from '@bazaarplusplus/ui/game';

import { catalogVersions, readCatalogIndex } from '@bazaarplusplus/ui/catalog';
const client = createCardCatalogClient();
readCatalogIndex({ version: catalogVersions.index, cards: {} });

function Cards() {
  const { card } = useCardCatalog();
  const sample = card({ templateId: 'demo', tier: 'Gold', enchant: 'Shiny' });
  const hero = heroDisplayKey('Hero8') ?? HEROES[0];
  return (
    <div className="bg-bpp-panel text-bpp-text-1 text-bpp-body rounded-bpp-panel p-4">
      <div className="bg-white text-black bg-blue-500">Tailwind defaults</div>
      <Field label="Search">
        {(id) => <Input id={id} placeholder={heroName(HEROES[0], 'en')} />}
      </Field>
      <Select aria-label="Hero" defaultValue={HEROES[0]}>
        {HEROES.map((hero) => (
          <option key={hero} value={hero}>
            {heroName(hero, 'en')}
          </option>
        ))}
      </Select>
      <HeroBadge name={heroName(hero, 'en')} heroKey={canonicalHeroKey(hero)} color={heroColor(hero)} />
      <RunOutcomeBadge tier={runOutcomeTier(10, 20)} label="Diamond" />
      <FilterPill pressed>Active</FilterPill>
      <CardTile card={sample} />
      <CardDetail
        card={sample}
        tagLabels={{}}
        tierLabels={{}}
        enchantLabels={{
          Deadly: 'Deadly',
          Ethereal: 'Ethereal',
          Fiery: 'Fiery',
          Golden: 'Golden',
          Heavy: 'Heavy',
          Icy: 'Icy',
          Mossy: 'Mossy',
          Mystical: 'Mystical',
          Obsidian: 'Obsidian',
          Radiant: 'Radiant',
          Restorative: 'Restorative',
          Shielded: 'Shielded',
          Shiny: 'Shiny',
          Tiny: 'Tiny',
          Toxic: 'Toxic',
          Turbo: 'Turbo'
        }}
        labels={{
          sizes: {},
          enchantments: 'Enchantments',
          allEnchantments: 'All',
          cooldown: 'CD',
          ammo: 'Ammo',
          seconds: 's',
          unavailable: 'N/A'
        }}
        showAllEnchantments={false}
      />
    </div>
  );
}

createRoot(document.getElementById('root')!).render(
  <main>
    <PageHeader
      title="External Tailwind App"
      meta={<Badge tone="accent">v1</Badge>}
      action={<Button variant="primary">Action</Button>}
    />
    <CardCatalog source={{ base: '/card-art/' }} locale="en" client={client}>
      <Cards />
    </CardCatalog>
  </main>
);
`
      },
      [...sharedDeps, 'tailwindcss', '@tailwindcss/vite']
    );

    run(
      'bun',
      [
        '-e',
        `import { readCatalogIndex } from '@bazaarplusplus/ui/catalog';
const file = '0123456789abcdef0123.webp';
const { cards } = readCatalogIndex({ version: 4, cards: { valid: file, invalid: '../' + file } });
if (cards.valid !== file || cards.invalid) throw new Error('Invalid packed catalog reader');`
      ],
      // No React here: the catalog entry must load without it.
      setupConsumer(
        scratch,
        'consumer-catalog',
        tarball,
        { 'package.json': JSON.stringify({ type: 'module' }) },
        []
      )
    );
    run(
      path.join(rootNodeModules, '.bin', 'tsc'),
      ['--noEmit'],
      tailwindConsumer
    );
    run(path.join(rootNodeModules, '.bin', 'vp'), ['build'], tailwindConsumer);

    const tailwindAssets = fs.readdirSync(
      path.join(tailwindConsumer, 'dist', 'assets')
    );
    const tailwindCssFile = tailwindAssets.find((file) =>
      file.endsWith('.css')
    );
    assert.ok(tailwindCssFile, 'Tailwind consumer should emit a CSS asset');
    const tailwindCss = fs.readFileSync(
      path.join(tailwindConsumer, 'dist', 'assets', tailwindCssFile),
      'utf8'
    );
    assert.ok(
      tailwindCss.includes('--bpp-bg-panel'),
      'Tailwind consumer CSS should include --bpp-* design tokens'
    );
    for (const utility of [
      '.bg-bpp-panel',
      '.text-bpp-text-1',
      '.text-bpp-body',
      '.rounded-bpp-panel'
    ]) {
      assert.ok(
        tailwindCss.includes(utility),
        `Tailwind consumer CSS should emit additive utility ${utility}`
      );
    }
    for (const defaultUtility of ['.bg-white', '.text-black', '.bg-blue-500']) {
      assert.ok(
        tailwindCss.includes(defaultUtility),
        `Tailwind consumer CSS must preserve default utility ${defaultUtility}`
      );
    }
    assert.ok(
      tailwindCss.includes('.bpp-btn'),
      'Tailwind consumer CSS should include primitive classes'
    );
    const primaryBtnRule = tailwindCss.match(/\.bpp-btn-primary\{[^}]+\}/)?.[0];
    assert.ok(primaryBtnRule, 'Expected .bpp-btn-primary rule in emitted CSS');
    assert.ok(
      primaryBtnRule.includes('var(--bpp-accent)'),
      '.bpp-btn-primary must read var(--bpp-accent)'
    );
    assert.equal(
      primaryBtnRule.includes('var(--accent)'),
      false,
      'External --accent must not hijack .bpp-btn-primary'
    );
    assert.ok(
      tailwindCss.includes('.bpp-card'),
      'Tailwind consumer CSS should include game classes'
    );
    const tailwindJsAssets = tailwindAssets.filter((file) =>
      file.endsWith('.js')
    );
    assert.ok(
      tailwindJsAssets.length > 5,
      `Expected split shader chunks in Tailwind consumer build, got ${tailwindJsAssets.length} JS files`
    );

    const plainConsumer = setupConsumer(
      scratch,
      'consumer-plain',
      tarball,
      {
        'package.json': JSON.stringify({
          name: 'consumer-plain',
          private: true,
          type: 'module'
        }),
        'tsconfig.json': consumerTsconfig,
        'vite.config.ts': `import { defineConfig } from 'vite-plus';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()]
});
`,
        'index.html': `<!doctype html>
<html>
  <body>
    <div id="root"></div>
    <script type="module" src="/src/main.tsx"></script>
  </body>
</html>
`,
        'src/app.css': `@import '@bazaarplusplus/ui/tokens.css';
@import '@bazaarplusplus/ui/primitives.css';
`,
        'src/main.tsx': `import './app.css';
import { createRoot } from 'react-dom/client';
import { Badge, Button, StatusBanner } from '@bazaarplusplus/ui';

createRoot(document.getElementById('root')!).render(
  <main>
    <Button variant="primary">Install</Button>
    <Badge tone="ok">OK</Badge>
    <StatusBanner tone="info" title="Ready" message="Installed from tarball" />
  </main>
);
`
      },
      sharedDeps
    );

    run(path.join(rootNodeModules, '.bin', 'tsc'), ['--noEmit'], plainConsumer);
    run(path.join(rootNodeModules, '.bin', 'vp'), ['build'], plainConsumer);

    const plainAssets = fs.readdirSync(
      path.join(plainConsumer, 'dist', 'assets')
    );
    const plainCssFile = plainAssets.find((file) => file.endsWith('.css'));
    assert.ok(plainCssFile, 'Plain CSS consumer should emit a CSS asset');
    const plainCss = fs.readFileSync(
      path.join(plainConsumer, 'dist', 'assets', plainCssFile),
      'utf8'
    );
    assert.ok(
      plainCss.includes('.bpp-btn'),
      'Plain CSS consumer should include primitive classes'
    );
    assert.equal(
      plainCss.includes('.bpp-card-detail'),
      false,
      'Primitives-only consumer should not pull in game CSS'
    );
    const plainJsAssets = plainAssets.filter((file) => file.endsWith('.js'));
    assert.equal(
      plainJsAssets.length,
      1,
      `Primitives-only consumer should not emit game shader chunks (got ${plainJsAssets.join(', ')})`
    );

    console.log(
      `pack-check passed (${tarEntries.length} tarball entries, ${shaderChunks.length} shader chunks, Tailwind 4 + plain CSS consumers verified)`
    );
  } finally {
    fs.rmSync(scratch, { recursive: true, force: true });
  }
}

main();
