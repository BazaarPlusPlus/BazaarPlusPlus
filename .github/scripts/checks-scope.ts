import fs from 'node:fs';
import path from 'node:path';
import { runGit } from '../../scripts/git-command.ts';
import {
  PRODUCTS,
  SHARED_INPUTS,
  WEB_PRODUCTS,
  covers,
  isDesignOutput,
  productOf
} from '../../scripts/workspace-topology.ts';

export type ChecksPlan = Record<string, string[]>;

export interface DiffChange {
  status: string;
  file: string;
}

export interface ManualInputs {
  scope?: string;
  platform?: string;
}

export interface ManualSelection {
  scope: string;
  platform: string;
}

export interface ChecksEvent {
  pull_request?: {
    head?: { sha?: string };
    base?: { sha?: string };
    author_association?: string;
  };
  before?: string;
  after?: string;
  inputs?: ManualInputs;
}

export interface ClassifyOptions {
  rootPackageRuntimeChanged?: boolean;
}

export interface PlanRunOptions {
  eventName?: string;
  event: ChecksEvent;
  cwd?: string;
  runGit?: (args: readonly string[]) => string;
  dependencyProblems?: string[];
}

export interface PlanRunResult {
  plan: ChecksPlan;
  compatibility: boolean;
  performance: boolean;
  local: boolean;
}

// Members verify on their machines. Their release pull request changes
// VERSION and runs every lane. Bot and outside pull requests have no local
// verification, so they keep the classified lanes.
const LOCAL_VERIFIERS = new Set(['OWNER', 'MEMBER', 'COLLABORATOR']);

const PROJECT_SCOPES: Partial<Record<string, string[]>> = {
  installer: ['installer-frontend', 'installer-macos', 'installer-windows'],
  mod: ['mod-macos', 'mod-windows', 'mod-android']
};
export const SCOPES: string[] = [
  'release',
  'ui',
  'card-catalog',
  ...PRODUCTS.flatMap(({ name }) => PROJECT_SCOPES[name] ?? [name]),
  'macos-icon'
];

// Only known frontend inputs may avoid native verification. New build inputs
// default to native; generated bindings must be checked against a real export.
function installerFrontendOnly(file: string): boolean {
  const relative = file.slice('bazaarplusplus-installer/'.length);
  if (relative.startsWith('src/types/generated/')) return false;
  return (
    ['src/', 'static/', 'docs/'].some((prefix) =>
      relative.startsWith(prefix)
    ) ||
    /^[^/]+\.md$/.test(relative) ||
    [
      'index.html',
      'package.json',
      'vite.config.ts',
      'vitest.config.ts',
      'tsconfig.json',
      'LICENSE'
    ].includes(relative)
  );
}

// Daily checks cover one desktop OS and both Mod hosts. Windows-specific
// runtime regressions in shared source may be found only by release validation.
function dailyScopes(project: string): string[] {
  const scopes = PROJECT_SCOPES[project];
  return scopes
    ? scopes.filter((scope) => !scope.endsWith('-windows'))
    : [project];
}

const CATALOG_CRATE = 'bazaarplusplus-installer/src-tauri/card-catalog/';
const WEB_SCOPES = WEB_PRODUCTS.map(({ name }) =>
  name === 'installer' ? 'installer-frontend' : name
);
const UI_CONSUMERS = ['ui', ...WEB_SCOPES];
const ROOT_WORKSPACE_SCOPES = [...UI_CONSUMERS, 'release'];
const CATALOG_CONSUMERS = [...UI_CONSUMERS, 'bot', 'release'];

// The CLI and test data never enter bppinstaller. For embedded Rust, use the
// ordinary desktop source policy only for known portable modules. Keep Windows
// for the crate root, libwebp FFI, Cargo/build inputs and unclassified paths.
function standaloneCatalogInput(file: string): boolean {
  return (
    file === `${CATALOG_CRATE}src/main.rs` ||
    (file.startsWith(`${CATALOG_CRATE}tests/fixtures/`) &&
      file.endsWith('.json'))
  );
}

function catalogLinuxOnlyInput(file: string): boolean {
  return (
    file === `${CATALOG_CRATE}src/premium-card-v1.json` ||
    file.startsWith(`${CATALOG_CRATE}tests/`)
  );
}

const PORTABLE_CATALOG_SOURCES = new Set(
  [
    'addressables.rs',
    'common_strings.rs',
    'encounters.rs',
    'extract.rs',
    'files.rs',
    'json.rs',
    'resample.rs',
    'text.rs',
    'texture.rs',
    'unity.rs'
  ].map((name) => `${CATALOG_CRATE}src/${name}`)
);

function windowsBuildInput(project: string, file: string): boolean {
  if (!['mod', 'installer'].includes(project)) return false;
  const relative = file.slice(`bazaarplusplus-${project}/`.length);
  if (/windows/i.test(relative)) return true;
  if (standaloneCatalogInput(file) || PORTABLE_CATALOG_SOURCES.has(file))
    return false;
  if (project === 'mod') {
    return (
      /\.(csproj|props|targets|slnx)$/.test(relative) ||
      relative.endsWith('packages.lock.json') ||
      relative === 'global.json' ||
      relative.endsWith('.just') ||
      ['build/', 'scripts/', 'native/', '.config/'].some((prefix) =>
        relative.startsWith(prefix)
      )
    );
  }
  return (
    project === 'installer' &&
    !installerFrontendOnly(file) &&
    !['src-tauri/src/', 'src-tauri/tests/'].some((prefix) =>
      relative.startsWith(prefix)
    )
  );
}

export function manualSelection(inputs: ManualInputs = {}): ManualSelection {
  const scope = inputs.scope ?? 'full';
  const platform = inputs.platform ?? 'all';
  if (
    !['full', 'installer', 'card-catalog', 'mod'].includes(scope) ||
    !['all', 'macos', 'windows', 'android'].includes(platform)
  ) {
    throw new Error(`Invalid manual selection: ${scope}/${platform}`);
  }
  return { scope, platform };
}

export function manualScope(inputs?: ManualInputs): ChecksPlan {
  const { scope, platform } = manualSelection(inputs);
  return Object.fromEntries(
    SCOPES.map((lane) => {
      const inScope =
        scope === 'full' ||
        lane === scope ||
        lane.startsWith(`${scope}-`) ||
        (scope === 'installer' &&
          ['macos-icon', 'card-catalog'].includes(lane));
      const native =
        lane === 'macos-icon'
          ? 'macos'
          : lane === 'android'
            ? 'android'
            : ['macos', 'windows', 'android'].find((name) =>
                lane.endsWith(`-${name}`)
              );
      const inPlatform = platform === 'all' || !native || native === platform;
      return [
        lane,
        inScope && inPlatform ? [`Manual selection: ${scope}/${platform}`] : []
      ];
    })
  );
}

const PRODUCT_PATH = new RegExp(
  `(?:${PRODUCTS.map(({ dir }) => dir).join('|')})/[\\w./*-]*`,
  'g'
);

const INFORMATIONAL_REFERENCES: [string, string][] = [
  [
    'bazaarplusplus-server/test/contracts/ghost-summary-contract.test.ts',
    'bazaarplusplus-mod/tests/ModApi.Tests/GhostSummaryContractTests.cs'
  ],
  [
    'bazaarplusplus-analyzer/tests/pipeline_fixtures.py',
    'bazaarplusplus-server/src/modules/bundle-collection.ts'
  ],
  [
    'bazaarplusplus-mod/native/macos/build.sh',
    'bazaarplusplus-installer/scripts/bundle.ts'
  ]
];

export function unregisteredReferences(file: string, source: string): string[] {
  const consumer = productOf(file);
  // Markdown links document ownership. Markdown used as a contract is listed
  // explicitly in SHARED_INPUTS; executable/config references are scanned here.
  if (!consumer || file.endsWith('.md') || source.includes('\0')) return [];
  const references = [...source.replaceAll('\\', '/').matchAll(PRODUCT_PATH)];
  return references.flatMap(([reference]) => {
    const target = path.posix.normalize(reference.replace(/[/.]+$/, ''));
    if (
      target === `bazaarplusplus-${consumer}` ||
      target.startsWith(`bazaarplusplus-${consumer}/`)
    )
      return [];
    if (
      INFORMATIONAL_REFERENCES.some(
        ([from, to]) => file === from && target === to
      )
    )
      return [];
    if (
      SHARED_INPUTS.some(
        ([input, consumers]) =>
          consumers.includes(consumer) &&
          covers(input, target + (reference.endsWith('/') ? '/' : ''))
      )
    )
      return [];
    if (
      SHARED_INPUTS.some(
        ([input, consumers]) =>
          consumers.includes(consumer) && input === `${target}/`
      )
    )
      return [];
    return [`${file} -> ${reference}`];
  });
}

const git = (args: readonly string[], cwd: string) =>
  runGit(args, {
    cwd,
    encoding: 'utf8',
    maxBuffer: 32 * 1024 * 1024
  });

export function scanDependencies(cwd: string = process.cwd()): string[] {
  return git(['ls-files', '-z'], cwd)
    .split('\0')
    .filter((file) => file && fs.existsSync(path.join(cwd, file)))
    .flatMap((file) => {
      if (!productOf(file)) return [];
      return unregisteredReferences(
        file,
        fs.readFileSync(path.join(cwd, file), 'utf8')
      );
    });
}

export function fullScope(reason: string): ChecksPlan {
  return Object.fromEntries(SCOPES.map((scope) => [scope, [reason]]));
}

const DESIGN_ALL_CONSUMERS = [
  ...UI_CONSUMERS,
  'android',
  'bot',
  'server',
  'release'
];

const DOC_LINK_CHECKERS = ['release', 'installer-frontend', 'mod-macos'];

const CONTRACT_BOUNDARY_PREFIXES = [
  'governance/',
  'bazaarplusplus-server/contracts/',
  'bazaarplusplus-server/src/modules/web-account-api.ts',
  'bazaarplusplus-server/src/http/web-schemas.ts',
  'bazaarplusplus-analyzer/contracts/',
  'bazaarplusplus-mod/docs/contracts/',
  'packages/ui/src/catalog/',
  'packages/ui/tools/api-surface-check.ts'
];

function requiresContractVerification(file: string): boolean {
  return CONTRACT_BOUNDARY_PREFIXES.some((prefix) => covers(prefix, file));
}

// Explicit consumer maps for root-owned release/ and scripts/ inputs. Unknown
// files under either directory fall through to fullScope (fail-open); tests
// verify every non-markdown reference from projects (plus transitive TS imports).
const RELEASE_INPUTS: [string, string[]][] = [
  ['release/cf-purge.ts', ['release']],
  ['release/test-support/', ['release']],
  [
    'release/payload.json',
    ['release', 'mod', 'mod-windows', 'installer', 'installer-windows']
  ],
  ['release/generated/Payload.targets', ['release', 'mod', 'mod-windows']],
  [
    'release/downloads.ts',
    ['release', 'bot', 'site', 'installer', 'installer-windows', 'mod']
  ],
  ...[
    'release/manifest.ts',
    'release/manifest-core.ts',
    'release/desktop-manifest.ts',
    'release/android-manifest.ts'
  ].map((file): [string, string[]] => [
    file,
    ['release', 'android', 'installer', 'installer-windows']
  ]),
  ['release/fixtures/latest.json', ['release', 'mod']],
  ['release/fixtures/latest/', ['release', 'android', 'mod', 'site']],
  ['release/fixtures/game-status.json', ['release', 'site']],
  ['release/fixtures/android-game-status.json', ['release', 'site']],
  ['release/fixtures/android-carried-release.json', ['release', 'android']],
  ['release/fixtures/android-interop/', ['release', 'android']],
  [
    'release/fixtures/managed-payload/manifest.txt',
    ['release', 'android', 'installer', 'installer-windows', 'mod']
  ],
  ['release/fixtures/managed-payload/', ['release', 'android', 'mod']],
  ['release/product.ts', ['release', 'mod', 'installer', 'installer-windows']],
  [
    'release/game-assembly-snapshot.ts',
    ['release', 'mod', 'installer', 'installer-windows']
  ],
  [
    'release/snapshot-lock.ts',
    ['release', 'mod', 'installer', 'installer-windows']
  ],
  ['release/r2-store.ts', ['release', 'mod', 'installer', 'installer-windows']],
  [
    'release/snapshot-files.ts',
    ['release', 'mod', 'installer', 'installer-windows']
  ],
  ['release/game-libs.ts', ['release', 'mod']],
  ['release/android-adaptation.ts', ['release', 'mod']],
  ['release/game-status.ts', ['release', 'mod']],
  ['release/android-apk.ts', ['release', 'mod']],
  ['release/interop-snapshot.ts', ['release', 'mod']],
  ['release/official-apk.ts', ['release', 'mod']],
  [
    'release/release-platforms.ts',
    ['release', 'installer', 'installer-windows']
  ],
  ['release/projections.ts', ['release', 'installer', 'installer-windows']],
  ['release/payload.ts', ['release', 'installer', 'installer-windows']],
  ['release/payload-zip.ts', ['release', 'installer', 'installer-windows']],
  [
    'release/history-database.ts',
    ['release', 'installer', 'installer-windows']
  ],
  ['release/version-sync.ts', ['release', 'installer', 'installer-windows']],
  [
    'release/payload-inventory.ts',
    ['release', 'installer', 'installer-windows']
  ],
  [
    'release/native-recorder-input.ts',
    ['release', 'installer', 'installer-windows']
  ],
  [
    'release/artifact-manifest.ts',
    ['release', 'installer', 'installer-windows']
  ],
  ['release/managed-payload.ts', ['release', 'installer', 'installer-windows']],
  [
    'release/managed-payload-chunks.ts',
    ['release', 'installer', 'installer-windows']
  ],
  ['release/android-app.ts', ['release']],
  ['release/android-interop.ts', ['release']],
  ['release/android-release.ts', ['release']],
  ['release/card-art.ts', ['release']],
  ['release/cli.ts', ['release']],
  ['release/github-secrets.json', ['release']],
  ['release/github-secrets.ts', ['release']],
  ['release/mirror.ts', ['release']],
  ['release/mod-data.ts', ['release']],
  ['release/candidate-store.ts', ['release']],
  ['release/android-publish.ts', ['release']],
  ['release/desktop-publish.ts', ['release']],
  ['release/publish.ts', ['release']],
  ['release/release.just', ['release']]
];

const SCRIPT_INPUTS: [string, string[]][] = [
  ['scripts/test-support/', ['release', 'installer', 'installer-windows']],
  ['scripts/mod-validation.ts', ['release', 'mod', 'mod-windows']],
  ['scripts/verify.ts', ['release', 'mod', 'mod-windows']],
  ['scripts/dev/', ['release']],
  ['scripts/qqbot/', ['release']],
  ['scripts/android/', ['release']],
  ['scripts/workspace.ts', ['release']],
  ['scripts/local-config.ts', ['release']],
  ['scripts/secrets.ts', ['release']],
  ['scripts/vite-plus.ts', ['release']],
  ['scripts/install-hooks.ts', ['release']],
  // The installer builds its bundled frontend with this config.
  ['scripts/web-vite.ts', ['ui', 'site', 'ui-docs', 'installer', 'release']],
  ['scripts/card-art-dev.ts', ['site', 'ui-docs', 'release']]
];

const GITHUB_SCRIPT_RELEASE_ONLY = new Set([
  '.github/scripts/analyzer-state.sh',
  '.github/scripts/check-mod-dependency-update.ts',
  '.github/scripts/codeql-scope.ts',
  '.github/scripts/dependabot-auto-merge.ts',
  '.github/scripts/release-secrets.ts',
  '.github/scripts/ops-alert.ts'
]);

function matchInput(
  table: readonly [string, string[]][],
  file: string
): string[] | null {
  for (const [input, consumers] of table) {
    if (covers(input, file)) return consumers;
  }
  return null;
}

export function classifyChanges(
  changes: DiffChange[] | null,
  options: ClassifyOptions = {}
): ChecksPlan {
  if (!Array.isArray(changes) || !changes.length)
    return fullScope('Diff unavailable or empty');
  const plan: ChecksPlan = Object.fromEntries(
    SCOPES.map((scope): [string, string[]] => [scope, []])
  );
  const select = (scope: string, reason: string) => {
    for (const lane of dailyScopes(scope)) {
      if (!plan[lane].includes(reason)) plan[lane].push(reason);
    }
  };
  for (const { status, file } of changes) {
    if (
      typeof file !== 'string' ||
      !/^[AMDT]$/.test(status) ||
      file.startsWith('/') ||
      file.split('/').includes('..')
    )
      return fullScope('Unrecognized diff entry');
    if (isDesignOutput(file))
      select('release', `Generated design asset: ${file}`);
    const project = productOf(file);
    if (project) {
      const sharedConsumers = SHARED_INPUTS.filter(([input]) =>
        covers(input, file)
      ).flatMap(([, consumers]) => consumers);
      if (file.endsWith('.md')) {
        // Root tooling checks every tracked Markdown file
        // (docs-hygiene.test.ts, script-references.test.ts).
        select('release', `Project documentation: ${file}`);
        // Only mod (DocsHygieneTests, TenWinBuildMarkdownTests) and installer
        // (docs:check) also verify their own Markdown.
        if (
          project !== 'mod' &&
          project !== 'installer' &&
          sharedConsumers.length === 0
        )
          continue;
      }
      select(
        project === 'installer' && catalogLinuxOnlyInput(file)
          ? 'card-catalog'
          : project === 'installer' &&
              (installerFrontendOnly(file) || standaloneCatalogInput(file))
            ? 'installer-frontend'
            : project === 'mod' &&
                (file.endsWith('.md') ||
                  (file.startsWith('bazaarplusplus-mod/src/BazaarPlusPlus/') &&
                    file.endsWith('.cs')))
              ? 'mod-macos'
              : project,
        `Project input: ${file}`
      );
      // Consumers depend on the wire contract, not on installer source.
      // Registering this in SHARED_INPUTS would authorize cross-product imports.
      if (file.startsWith(CATALOG_CRATE)) {
        for (const scope of ['card-catalog', ...CATALOG_CONSUMERS])
          select(scope, `Catalog exporter: ${file}`);
      }
      if (!catalogLinuxOnlyInput(file) && windowsBuildInput(project, file))
        select(`${project}-windows`, `Windows build input: ${file}`);
      if (
        file.endsWith('.just') ||
        file.startsWith('bazaarplusplus-mod/scripts/')
      )
        select('release', `Command recipe or tooling: ${file}`);
      for (const consumer of sharedConsumers)
        select(consumer, `Shared input: ${file}`);
    } else if (file.startsWith('governance/')) {
      const sharedConsumers = SHARED_INPUTS.filter(([input]) =>
        covers(input, file)
      ).flatMap(([, consumers]) => consumers);
      select('release', `Governance input: ${file}`);
      for (const consumer of sharedConsumers)
        select(consumer, `Governance input: ${file}`);
    } else if (file.startsWith('packages/ui/')) {
      const apiSurfaceSnapshot =
        file === 'packages/ui/src/catalog/api-surface.snapshot.json';
      const catalog =
        file === 'packages/ui/catalog.ts' ||
        file.startsWith('packages/ui/src/catalog/');
      const consumers = apiSurfaceSnapshot
        ? UI_CONSUMERS
        : catalog
          ? CATALOG_CONSUMERS
          : UI_CONSUMERS;
      for (const consumer of consumers) select(consumer, `UI kit: ${file}`);
      if (file === 'packages/ui/src/catalog/contract.json')
        select('card-catalog', `Exporter contract: ${file}`);
      if (file === 'packages/ui/package.json' || file.endsWith('.just'))
        select('release', `UI kit config: ${file}`);
      if (file.endsWith('.md'))
        select('release', `UI kit documentation: ${file}`);
    } else if (file.startsWith('packages/runs/')) {
      for (const scope of [...WEB_SCOPES, 'release']) select(scope, file);
    } else if (file.startsWith('design/')) {
      if (file.endsWith('.md')) {
        // Removing or replacing design docs can break links and cited paths
        // checked by mod and installer.
        const consumers =
          status === 'D' || status === 'T' ? DOC_LINK_CHECKERS : ['release'];
        for (const consumer of consumers)
          select(consumer, `Design documentation: ${file}`);
      } else if (file === 'design/brand.ts') {
        for (const consumer of [
          'installer-frontend',
          'android',
          'server',
          'release'
        ])
          select(consumer, `Brand assets: ${file}`);
      } else if (
        file.startsWith('design/components/InGameKit/art/') ||
        file === 'design/kit-art.ts'
      ) {
        for (const consumer of ['mod', 'release'])
          select(consumer, `InGameKit design input: ${file}`);
      } else if (
        file === 'design/launcher-icon.ts' ||
        file === 'design/assets/Logos/app-icon.png' ||
        file.startsWith('design/assets/Covers/')
      ) {
        for (const consumer of ['android', 'release'])
          select(consumer, `Android design input: ${file}`);
      } else {
        // The release lane includes design::check, which verifies outputs consumed by the apps.
        for (const consumer of DESIGN_ALL_CONSUMERS)
          select(consumer, `Design system: ${file}`);
      }
    } else if (file.startsWith('release/')) {
      if (file.endsWith('.test.ts')) {
        select('release', `Release test: ${file}`);
      } else {
        const consumers = matchInput(RELEASE_INPUTS, file);
        if (!consumers) return fullScope(`Unknown release input: ${file}`);
        for (const consumer of consumers)
          select(consumer, `Release input: ${file}`);
      }
    } else if (file.startsWith('scripts/')) {
      if (file.endsWith('.test.ts') || file.endsWith('.md')) {
        select('release', `Workspace script test or doc: ${file}`);
      } else {
        const consumers = matchInput(SCRIPT_INPUTS, file);
        if (!consumers) return fullScope(`Shared or unknown script: ${file}`);
        for (const consumer of consumers)
          select(consumer, `Workspace script: ${file}`);
      }
    } else if (file === 'bun.lock') {
      for (const consumer of ROOT_WORKSPACE_SCOPES)
        select(consumer, `Root workspace lockfile: ${file}`);
    } else if (
      file === 'package.json' &&
      status === 'M' &&
      options.rootPackageRuntimeChanged === false
    ) {
      for (const consumer of ROOT_WORKSPACE_SCOPES)
        select(consumer, `Root workspace manifest dependencies: ${file}`);
    } else if (file === 'tsconfig.web.json') {
      for (const consumer of [...UI_CONSUMERS, 'release'])
        select(consumer, `Web TypeScript base: ${file}`);
    } else if (file.startsWith('.agents/') || file.startsWith('.claude/')) {
      select('release', `Agent configuration: ${file}`);
    } else if (file.startsWith('docs/') || /^[^/]+\.md$/.test(file)) {
      // Installer docs:check and mod DocsHygieneTests resolve links and cited
      // paths to root docs. Removing/moving their targets needs those checks
      // too; editing prose only needs root tooling checks.
      if (status === 'D' || status === 'T') {
        for (const consumer of DOC_LINK_CHECKERS)
          select(consumer, `Removed or replaced root documentation: ${file}`);
      } else {
        select('release', `Root documentation: ${file}`);
      }
    } else if (
      ['.gitignore', '.gitattributes', '.github/dependabot.yml'].includes(
        file
      ) ||
      file.startsWith('.github/codeql/') ||
      (file.startsWith('.github/scripts/') &&
        (file.endsWith('.test.ts') || GITHUB_SCRIPT_RELEASE_ONLY.has(file))) ||
      (file.startsWith('.github/workflows/') &&
        !['checks.yml', 'release.yml'].includes(path.posix.basename(file)))
    ) {
      select('release', `Repository configuration: ${file}`);
    } else if (file.startsWith('bazaarplusplus-ios/')) {
      select('release', `Local iOS project: ${file}`);
    } else return fullScope(`Shared or unknown input: ${file}`);
  }
  return plan;
}

function readChangeRange(
  eventName: string | undefined,
  event: ChecksEvent,
  runGit: (args: readonly string[]) => string
): { base: string; head: string } {
  let base: string | undefined;
  let head: string | undefined;
  const sha = (value: string | undefined): value is string =>
    typeof value === 'string' &&
    /^[a-f0-9]{40}$/.test(value) &&
    !/^0+$/.test(value);
  if (eventName === 'pull_request') {
    head = event.pull_request?.head?.sha;
    base = event.pull_request?.base?.sha;
    if (!sha(base) || !sha(head)) throw new Error('PR SHAs unavailable');
    base = runGit(['merge-base', base, head]).trim();
  } else if (eventName === 'push') {
    base = event.before;
    head = event.after;
  } else throw new Error(`Full run: ${eventName}`);
  if (!sha(base) || !sha(head))
    throw new Error('Diff SHAs unavailable (including a zero before SHA)');
  return { base, head };
}

function rootPackageRuntimeChanged(
  base: string,
  head: string,
  runGit: (args: readonly string[]) => string
): boolean {
  try {
    const pick = (ref: string) => {
      const parsed = JSON.parse(
        runGit(['show', `${ref}:package.json`])
      ) as Record<string, unknown>;
      return JSON.stringify({
        packageManager: parsed.packageManager ?? null,
        engines: parsed.engines ?? null,
        workspaces: parsed.workspaces ?? null
      });
    };
    return pick(base) !== pick(head);
  } catch {
    return true;
  }
}

export function readChanges(
  eventName: string | undefined,
  event: ChecksEvent,
  cwd: string = process.cwd(),
  runGit: (args: readonly string[]) => string = (args) => git(args, cwd)
): DiffChange[] {
  const { base, head } = readChangeRange(eventName, event, runGit);
  // --no-renames deliberately represents moves as delete+add: both paths are
  // classified, including moves across projects. NUL preserves unusual names.
  const raw = runGit([
    'diff',
    '--name-status',
    '--no-renames',
    '-z',
    base,
    head,
    '--'
  ]);
  if (!raw.endsWith('\0')) throw new Error('Empty or incomplete diff');
  const fields = raw.slice(0, -1).split('\0');
  if (fields.length % 2) throw new Error('Incomplete diff entry');
  const changes: DiffChange[] = [];
  for (let i = 0; i < fields.length; i += 2)
    changes.push({ status: fields[i], file: fields[i + 1] });
  return changes;
}

export function planRun({
  eventName,
  event,
  cwd,
  runGit,
  dependencyProblems = []
}: PlanRunOptions): PlanRunResult {
  const result = (
    plan: ChecksPlan,
    compatibility = false,
    local = false
  ): PlanRunResult => {
    const desktop = ['mod-macos', 'mod-windows'].some(
      (scope) => plan[scope].length > 0
    );
    return {
      plan,
      compatibility: desktop && compatibility,
      performance: desktop && eventName === 'workflow_dispatch',
      local
    };
  };
  if (dependencyProblems.length) {
    const reason = `Unregistered cross-project reference: ${dependencyProblems.join('; ')}`;
    // A partial manual request must not claim coverage when the dependency
    // boundary could not be verified. Automatic runs conservatively expand.
    if (eventName === 'workflow_dispatch') throw new Error(reason);
    return result(fullScope(reason), true);
  }
  if (eventName === 'workflow_dispatch')
    return result(manualScope(event.inputs), true);
  try {
    const resolvedGit =
      runGit ?? ((args: readonly string[]) => git(args, cwd ?? process.cwd()));
    const changes = readChanges(eventName, event, cwd, resolvedGit);
    if (
      eventName === 'pull_request' &&
      LOCAL_VERIFIERS.has(event.pull_request?.author_association ?? '') &&
      !changes.some(({ file }) => file === 'VERSION')
    ) {
      if (changes.some(({ file }) => requiresContractVerification(file))) {
        return result(
          Object.fromEntries(
            SCOPES.map((scope) => [
              scope,
              scope === 'release'
                ? [
                    'Contract or governance input requires the Ubuntu tooling gate'
                  ]
                : []
            ])
          ),
          false,
          false
        );
      }
      return result(
        Object.fromEntries(SCOPES.map((scope) => [scope, []])),
        false,
        true
      );
    }
    const rootPackageModified = changes.some(
      ({ status, file }) => file === 'package.json' && status === 'M'
    );
    const runtimeChanged = rootPackageModified
      ? (() => {
          const { base, head } = readChangeRange(eventName, event, resolvedGit);
          return rootPackageRuntimeChanged(base, head, resolvedGit);
        })()
      : true;
    return result(
      classifyChanges(changes, { rootPackageRuntimeChanged: runtimeChanged }),
      changes.some(
        ({ file }) => file === 'bazaarplusplus-mod/build/game-libs.lock.json'
      )
    );
  } catch (error) {
    return result(
      fullScope(`Conservative full run: ${(error as Error).message}`),
      true
    );
  }
}

if (import.meta.main) {
  const event = JSON.parse(
    fs.readFileSync(process.env.GITHUB_EVENT_PATH as string, 'utf8')
  ) as ChecksEvent;
  let dependencyProblems: string[];
  try {
    dependencyProblems = scanDependencies();
  } catch (error) {
    dependencyProblems = [
      `Dependency scan unavailable: ${(error as Error).message}`
    ];
  }
  if (process.env.HISTORY_FETCH_OUTCOME !== 'success')
    dependencyProblems.push('History fetch failed');
  const { plan, compatibility, performance, local } = planRun({
    eventName: process.env.GITHUB_EVENT_NAME,
    event,
    dependencyProblems
  });
  // JSON stringifies newlines in filenames before writing line-based outputs.
  const output = Object.entries(plan)
    .map(([scope, reasons]) => `${scope}=${reasons.length > 0}`)
    .join('\n');
  fs.appendFileSync(
    process.env.GITHUB_OUTPUT as string,
    `${output}\ncompatibility=${compatibility}\nperformance=${performance}\nlocal=${local}\nplan=${JSON.stringify(plan)}\n`
  );
  console.log(JSON.stringify(plan, null, 2));
}
