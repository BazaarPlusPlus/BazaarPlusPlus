import fs from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';
import { classifyChanges, SCOPES } from '../../.github/scripts/checks-scope.ts';
import rootConfig from '../../vite.config.ts';
import { runGit } from './git-command.ts';
import { webFmt } from '../web/web-vite.ts';
import {
  LOCAL_PROJECTS,
  PROJECTS,
  PRODUCTS,
  SHARED_INPUTS,
  STANDALONE_BUN,
  VITE_PLUS_PROJECTS,
  WEB_PRODUCTS,
  covers,
  isDesignOutput
} from './workspace-topology.ts';
import {
  REVIEW_BADGE_RARITY,
  REVIEW_BADGES,
  REVIEW_TAGS,
  REVIEW_TITLES
} from '../../bazaarplusplus-site/src/features/runs/review-ids.ts';

// bunfig.toml runs the root suite under Bun. Use its YAML and glob support
// without adding a separate parser to the toolchain.
declare const Bun: {
  YAML: { parse(text: string): unknown };
  Glob: new (pattern: string) => { match(file: string): boolean };
};

const root = path.resolve(import.meta.dirname, '../..');
const read = (file: string) => fs.readFileSync(path.join(root, file), 'utf8');
const tracked = runGit(['ls-files', '-z'], { cwd: root })
  .split('\0')
  .filter(Boolean);

test('Just, Bun, Vite+ sync and pre-commit cover the workspace and its declared consumers', () => {
  const modules = PROJECTS.map(({ name, dir }) => `${dir}/${name}.just`).sort();
  const just = read('justfile');
  expect(tracked.filter((file) => file.endsWith('.just')).sort()).toEqual(
    modules
  );
  expect(
    just
      .match(/^just_files := "([^"]+)"/m)![1]
      .split(' ')
      .sort()
  ).toEqual(['justfile', ...modules].sort());
  for (const { name, dir } of PROJECTS) {
    expect(just).toContain(`mod ${name} '${dir}/${name}.just'`);
    if (
      name !== 'governance' &&
      !LOCAL_PROJECTS.some((item) => item.name === name)
    )
      expect(just.match(/^check: .*$/m)![0].split(' ')).toContain(
        `${name}::check`
      );
  }

  const dirs = new Set(tracked.map((file) => file.split('/')[0]));
  expect(
    [...dirs].filter((dir) => dir.startsWith('bazaarplusplus-')).sort()
  ).toEqual([...PRODUCTS, ...LOCAL_PROJECTS].map(({ dir }) => dir).sort());
  const workspace = JSON.parse(read('package.json')).workspaces as string[];
  const members = workspace.map(
    (pattern) => new Bun.Glob(pattern + '/package.json')
  );
  expect(
    tracked.filter((file) => members.some((glob) => glob.match(file))).sort()
  ).toEqual(
    PROJECTS.filter(({ bun }) => bun === 'root')
      .map(({ dir }) => `${dir}/package.json`)
      .sort()
  );
  expect(tracked.filter((file) => file.endsWith('/bun.lock')).sort()).toEqual(
    STANDALONE_BUN.map(({ dir }) => `${dir}/bun.lock`).sort()
  );
  for (const { dir } of WEB_PRODUCTS) {
    const manifest = JSON.parse(read(`${dir}/package.json`));
    for (const name of ['@bazaarplusplus/ui', '@bpp/runs'])
      expect(
        manifest.dependencies[name] ?? manifest.devDependencies?.[name],
        dir
      ).toMatch(/^workspace:/);
  }
  // checks-summary.test.ts already verifies job conditions and summary needs.
  const workflow = read('.github/workflows/checks.yml');
  for (const lane of SCOPES)
    expect(workflow).toContain(`${lane}: \${{ steps.scope.outputs.${lane} }}`);
  const sync = read('.github/workflows/vite-plus-sync.yml');
  const manifests = VITE_PLUS_PROJECTS.map((dir) =>
    path.posix.join(dir, 'package.json')
  ).sort();
  for (const prefix of ['- ', 'head/']) {
    const paths = sync
      .split('\n')
      .map((line) => line.trim())
      .filter(
        (line) => line.startsWith(prefix) && line.endsWith('package.json')
      )
      .map((line) => line.slice(prefix.length));
    expect(paths.sort()).toEqual(manifests);
  }

  const config = Bun.YAML.parse(read('lefthook.yml')) as {
    glob_matcher: string;
    'pre-commit': {
      jobs: { name: string; glob: string | string[]; run: string }[];
    };
  };
  // The default matcher drops nested paths in e.g. {contracts/**,docs/api-reference.md}.
  expect(config.glob_matcher).toBe('doublestar');
  const recipes: Record<string, string[]> = {
    workspace: ['commands-check', 'runs::check', 'release::check'],
    'card-catalog': ['installer::check-card-catalog']
  };
  const globs = new Map(
    config['pre-commit'].jobs.map(({ name, glob, run }) => {
      const commands = run
        .split(' ')
        .map((cmd) => cmd.replace(/::check-fast$/, '::check'));
      for (const recipe of recipes[name] ?? [`${name}::check`])
        expect(commands, name).toContain(recipe);
      return [name, [glob].flat().map((pattern) => new Bun.Glob(pattern))];
    })
  );

  const missing: string[] = [];
  for (const file of tracked) {
    // Compare concrete project and shared inputs. CI also has repository metadata,
    // documentation-only and unknown-diff policies that have no local equivalent.
    if (
      file !== 'justfile' &&
      !file.startsWith('scripts/') &&
      !PROJECTS.some(({ dir }) => file.startsWith(dir + '/'))
    )
      continue;
    if (
      file.endsWith('.md') &&
      !SHARED_INPUTS.some(([input]) => covers(input, file))
    )
      continue;
    const plan = classifyChanges([{ status: 'M', file }]);
    if (file !== 'justfile' && SCOPES.every((lane) => plan[lane].length))
      continue;
    const jobs = new Set<string>();
    if (file.startsWith('design/') || isDesignOutput(file)) jobs.add('design');
    for (const lane of SCOPES) {
      if (!plan[lane].length) continue;
      // Local iOS files use the workspace hook, with Python tests in CI.
      if (lane === 'release' || lane === 'ios') {
        if (!isDesignOutput(file)) jobs.add('workspace');
      } else if (lane.startsWith('installer-')) jobs.add('installer');
      else if (lane.startsWith('mod-')) jobs.add('mod');
      else jobs.add(lane);
    }
    for (const job of jobs)
      if (
        job === 'site' &&
        (file === 'bazaarplusplus-server/src/modules/web-account-api.ts' ||
          file === 'bazaarplusplus-server/src/http/web-schemas.ts' ||
          file === 'bazaarplusplus-server/contracts/web-api.openapi.json')
      )
        continue;
      else if (file.startsWith('governance/domain/') && job !== 'workspace')
        continue;
      else if (!globs.get(job)?.some((glob) => glob.match(file)))
        missing.push(`${job}: ${file}`);
  }
  expect(missing).toEqual([]);
});

test('Bun-running projects pin the root Bun and share the worker tool configs', () => {
  const manifest = (dir: string) => JSON.parse(read(`${dir}/package.json`));
  const { packageManager, engines } = manifest('.');
  expect(packageManager).toBe(`bun@${engines.bun}`);
  for (const dir of [
    'bazaarplusplus-installer',
    'bazaarplusplus-server',
    'bazaarplusplus-bot'
  ]) {
    const pins = manifest(dir);
    expect(pins.packageManager, dir).toBe(packageManager);
    expect(pins.engines.bun, dir).toBe(engines.bun);
  }
  for (const dir of ['bazaarplusplus-site', 'bazaarplusplus-ui-docs']) {
    const pins = manifest(dir);
    expect(pins.packageManager, dir).toBeUndefined();
    expect(pins.engines, dir).toBeUndefined();
  }

  for (const file of ['.oxfmtrc.json', '.oxlintrc.json'])
    expect(read(`bazaarplusplus-bot/${file}`), file).toBe(
      read(`bazaarplusplus-server/${file}`)
    );
  const options = (config: object) =>
    Object.fromEntries(
      Object.entries(config).filter(
        ([key]) => key !== '$schema' && key !== 'ignorePatterns'
      )
    );
  const shared = options(webFmt([]));
  expect(options(rootConfig.fmt ?? {})).toEqual(shared);
  expect(
    options(JSON.parse(read('bazaarplusplus-server/.oxfmtrc.json')))
  ).toEqual(shared);

  const bunfigs = [
    ...STANDALONE_BUN.map(({ dir }) => `${dir}/bunfig.toml`),
    ...PROJECTS.filter(({ bun }) => bun === 'root')
      .map(({ dir }) => `${dir}/bunfig.toml`)
      .filter((file) => tracked.includes(file))
  ];
  for (const file of bunfigs)
    expect(read(file), file).toBe(read('bunfig.toml'));
});

test('domain dictionaries are the shared hero and review contract sources', () => {
  const heroes = JSON.parse(read('governance/domain/heroes.json')) as {
    heroes: { id: string; code: string }[];
  };
  const ids = heroes.heroes.map(({ id }) => id);
  const codes = Object.fromEntries(
    heroes.heroes.map(({ id, code }) => [id, code])
  );
  const uiContract = JSON.parse(
    read('packages/ui/src/catalog/contract.json')
  ) as {
    heroCodes: Record<string, string>;
  };
  expect(Object.keys(uiContract.heroCodes)).toEqual(ids);
  expect(uiContract.heroCodes).toEqual(codes);

  const analyzerSchema = JSON.parse(
    read('bazaarplusplus-analyzer/contracts/v6/heroes.schema.json')
  ) as {
    $defs: {
      row: { properties: { hero: { type?: string; enum?: string[] } } };
    };
  };
  expect(analyzerSchema.$defs.row.properties.hero.type).toBe('string');
  expect(analyzerSchema.$defs.row.properties.hero.enum).toBeUndefined();
  expect(read('bazaarplusplus-bot/src/commands.ts')).not.toContain(
    'heroes.schema.json'
  );
  const modHeroes = [
    ...read(
      'bazaarplusplus-mod/src/BazaarPlusPlus.Core/Cards/CardHero.cs'
    ).matchAll(/^\s+([A-Za-z]+),$/gm)
  ]
    .map(([, id]) => id)
    .filter((id) => id !== 'Common');
  expect(modHeroes).toEqual(expect.arrayContaining(ids));
  expect(modHeroes).toHaveLength(ids.length);

  const catalog = JSON.parse(read('governance/domain/review-catalog.json')) as {
    titles: string[];
    badges: { id: string; rarity: string }[];
    tags: string[];
  };
  expect(REVIEW_TITLES).toEqual(catalog.titles);
  expect(REVIEW_BADGES).toEqual(catalog.badges.map(({ id }) => id));
  expect(REVIEW_TAGS).toEqual(catalog.tags);
  expect(REVIEW_BADGE_RARITY).toEqual(
    Object.fromEntries(catalog.badges.map(({ id, rarity }) => [id, rarity]))
  );
});
