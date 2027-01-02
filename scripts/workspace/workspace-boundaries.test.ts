import fs from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';

import { runGit } from './git-command.ts';
import {
  DESIGN_OUTPUTS,
  PRODUCTS,
  SHARED,
  SHARED_INPUTS,
  WEB_PRODUCTS,
  covers
} from './workspace-topology.ts';

const root = path.resolve(import.meta.dirname, '../..');
const tracked = runGit(['ls-files', '-z'], { cwd: root })
  .split('\0')
  .filter((file) => file && fs.existsSync(path.join(root, file)));

// Bare directory literals used as command working directories or to construct
// snapshot and packaging paths. These entries never authorize descendants.
const RELEASE_ROOTS: Record<string, string[]> = {
  'bazaarplusplus-android': ['android/android-app', 'android/android-release'],
  'bazaarplusplus-mod': [
    'android/android-app',
    'android/android-release',
    'desktop/artifact-manifest',
    'snapshots/card-art',
    'snapshots/game-assembly-snapshot',
    'snapshots/game-libs',
    'snapshots/game-libs-interop.test',
    'snapshots/game-libs.test',
    'snapshots/interop-snapshot',
    'payload/payload',
    'payload/payload-inventory.test'
  ],
  'bazaarplusplus-installer': [
    'desktop/artifact-manifest',
    'desktop/artifact-manifest.test',
    'cli',
    'cli.test',
    'desktop/history-database',
    'payload/managed-payload',
    'payload/managed-payload-chunks.test',
    'payload/payload',
    'payload/payload-coordinator.test',
    'product-release.test',
    'projections',
    'release-inputs.test'
  ],
  // Permanent 7.1.0 removal guard per #1736 and #1742.
  'bazaarplusplus-v6-migration': ['projections', 'cli.test']
};

// Exact non-contract literals. Keys name the only readers of these paths.
const PRODUCT_LITERALS: Record<string, string[]> = {
  // Design builds the token and launcher filenames from these directories.
  'design/build.ts': ['bazaarplusplus-mod/src'],
  'design/brand.ts': ['bazaarplusplus-android/app/src/main/res'],
  'design/launcher-icon.ts': ['bazaarplusplus-android/app/src/main/res'],
  // Runs verifies the Mod's V6 golden and extracts the schema from local snapshots.
  'packages/runs/test/run-payload.test.ts': [
    'bazaarplusplus-mod/tests/BundleV6Codec.Tests/fixtures/run-payload-v6.fixture.b64'
  ],
  'packages/runs/tools/message-schema/generate.ts': [
    'bazaarplusplus-mod/build/game-libs.lock.json',
    'bazaarplusplus-mod/game-libs'
  ],
  'packages/runs/test/message-schema.test.ts': ['bazaarplusplus-mod/game-libs'],
  // Snapshot tests clear a temporary cache and check the CLI's staging paths.
  'release/snapshots/game-libs.test.ts': [
    'bazaarplusplus-mod/game-libs',
    'bazaarplusplus-mod/game-libs/macos-staging-${STAGING_VERSION}',
    'bazaarplusplus-mod/game-libs/macos-staging-${STAGING_VERSION}/Managed'
  ],
  // Inventory and digest tests enumerate project files and release scripts.
  'release/payload/payload-inventory.test.ts': ['bazaarplusplus-mod/src'],
  'release/release-inputs.test.ts': [
    'bazaarplusplus-installer/scripts/release',
    'bazaarplusplus-mod/scripts'
  ],
  // The CLI names its driver. Recorder provenance pins a GitHub repository.
  'release/snapshots/game-libs.ts': ['bazaarplusplus-mod/scripts/game.ts'],
  'release/desktop/native-recorder-input.ts': ['bazaarplusplus-mod'],
  'release/desktop/native-recorder-input.test.ts': ['bazaarplusplus-mod']
};

// An allowed data path is never an allowed import.
function allowsProductPath(file: string, target: string): boolean {
  if (file.startsWith('governance/')) return true;
  if (PRODUCT_LITERALS[file]?.includes(target)) return true;
  if (file.startsWith('design/'))
    return (
      DESIGN_OUTPUTS.includes(target) || DESIGN_OUTPUTS.includes(target + '/')
    );
  if (!file.startsWith('release/')) return false;
  // R2 bucket names in release URLs share the product directory prefix.
  if (/^bazaarplusplus-(?:game-libs|public)(?:\/|$)/.test(target)) return true;
  if (RELEASE_ROOTS[target]?.some((name) => file === `release/${name}.ts`))
    return true;
  // Registered version, history, snapshot and updater contracts.
  if (
    SHARED_INPUTS.some(
      ([input, consumers]) =>
        consumers.includes('release') && covers(input, target)
    )
  )
    return true;
  // Synthetic checkouts in release tests stage payloads and a dummy plugin.
  return (
    file.endsWith('.test.ts') &&
    [
      'bazaarplusplus-installer/src-tauri/target',
      'bazaarplusplus-installer/src-tauri/target/payload.lock',
      'bazaarplusplus-installer/src-tauri/resources',
      'bazaarplusplus-mod/src/Plugin.cs'
    ].includes(target)
  );
}

// Scan raw text before stripping comments: globs can themselves contain /*.
const PRODUCT_PATH = /bazaarplusplus-[^\s'"`();:]*/g;

// Paths computed entirely at runtime are outside this static check.
function* productPaths(text: string) {
  // Consume adjacent literal arguments up to the next independent product path.
  const next = /['"`]\s*,\s*['"`](?!\/?bazaarplusplus-)([^'"`]*)/y;
  for (const match of text.matchAll(PRODUCT_PATH)) {
    const parts = [match[0]];
    next.lastIndex = match.index + match[0].length;
    let part;
    while ((part = next.exec(text))) parts.push(part[1]);
    // Keep '..' visible for the traversal check.
    yield parts.join('/').replace(/\/+/g, '/').replace(/\/$/, '');
  }
}

const SOURCE_FILE = /\.(?:[cm]?[jt]sx?|css)$/;
const IMPORT_SPECIFIER =
  /(?:\b(?:import|export)\s+(?:[^'"]*?\s+from\s+)?|\b(?:import|require)\s*\(\s*|@import\s+(?:url\(\s*)?)['"`]([^'"`]+)['"`]/g;

function stripComments(source: string): string {
  return source
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

function findBoundaryViolations(): string[] {
  const violations: string[] = [];
  for (const file of tracked) {
    const shared =
      file.startsWith('governance/') ||
      SHARED.some(({ dir }) => file.startsWith(dir + '/'));
    const product = WEB_PRODUCTS.find(({ dir }) => file.startsWith(dir + '/'));
    if (!shared && (!product || !SOURCE_FILE.test(file))) continue;
    if (file.endsWith('.md')) continue;
    const source = fs.readFileSync(path.join(root, file), 'utf8');
    if (source.includes('\0')) continue;
    if (shared) {
      const text = source
        .replace(/^\s*(?:\/\/.*|# .*|\/\*\* .*\*\/)\s*$/gm, '')
        .replace(/\\+n(?=bazaarplusplus-|\W|$)/g, '\n')
        .replaceAll('\\\\.', '.')
        .replace(/\\+/g, '/');
      for (const target of productPaths(text)) {
        if (
          target.split('/').includes('..') ||
          !allowsProductPath(file, target)
        )
          violations.push(`${file} references ${target}`);
      }
    }
    if (!SOURCE_FILE.test(file)) continue;
    for (const [, specifier] of stripComments(source).matchAll(
      IMPORT_SPECIFIER
    )) {
      const target = specifier.startsWith('.')
        ? path.posix.join(path.posix.dirname(file), specifier)
        : specifier;
      if (
        (shared && PRODUCTS.some(({ dir }) => specifier.includes(dir))) ||
        (product &&
          target !==
            'bazaarplusplus-installer/static/support/wechat-pay.svg?raw' &&
          WEB_PRODUCTS.some(
            ({ dir }) => dir !== product.dir && target.startsWith(dir + '/')
          )) ||
        (file.startsWith('packages/ui/') &&
          /^(?:@bpp|packages)\/runs(?:\/|$)/.test(target)) ||
        (file.startsWith('packages/runs/') &&
          /^(?:@bazaarplusplus|packages)\/ui(?:\/|$)/.test(target))
      )
        violations.push(`${file} imports ${specifier}`);
    }
  }
  return violations;
}

test('shared layers stay independent of products, web products of each other, and UI of runs', () => {
  expect(findBoundaryViolations()).toEqual([]);
});
