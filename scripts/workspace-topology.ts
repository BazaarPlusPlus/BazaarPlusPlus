// Also loaded by the CI classifier and setup before dependencies are installed.
export const PRODUCTS = (
  [
    { name: 'site', bun: 'root' },
    { name: 'ui-docs', bun: 'root' },
    { name: 'server', bun: 'standalone' },
    { name: 'bot', bun: 'standalone' },
    { name: 'analyzer', bun: 'none' },
    { name: 'installer', bun: 'root' },
    { name: 'mod', bun: 'none' },
    { name: 'android', bun: 'none' }
  ] as const
).map(({ name, bun }) => ({ name, dir: `bazaarplusplus-${name}`, bun }));

const UI = { name: 'ui', dir: 'packages/ui', bun: 'root' } as const;
export const SHARED = [
  { name: 'release', dir: 'release', bun: 'none' },
  { name: 'design', dir: 'design', bun: 'none' },
  { name: 'runs', dir: 'packages/runs', bun: 'root' },
  UI
] as const;

export const PROJECTS = [...PRODUCTS, ...SHARED];
// Design, runs and release run checks from the root. The others check in their own directories.
export const SELF_CHECKED = [...PRODUCTS, UI];

// ADR 0026: the web products consume both UI and runs. Workers install separately.
export const WEB_PRODUCTS = PRODUCTS.filter(({ bun }) => bun === 'root');
export const STANDALONE_BUN = PRODUCTS.filter(
  ({ bun }) => bun === 'standalone'
);
export const VITE_PLUS_PROJECTS = [
  '.',
  UI.dir,
  ...WEB_PRODUCTS.map(({ dir }) => dir)
];

export function productOf(file: string) {
  return PRODUCTS.find(({ dir }) => file.startsWith(dir + '/'))?.name;
}

// Product-owned contracts and the checks that consume them. A trailing slash
// denotes a directory. Platform expansion stays with the CI policy.
export const SHARED_INPUTS: [string, string[]][] = [
  [
    'bazaarplusplus-analyzer/tests/fixtures/run-payload-v6.projection.json',
    ['bot']
  ],
  ['bazaarplusplus-server/contracts/', ['mod', 'analyzer', 'bot']],
  ['bazaarplusplus-server/docs/api-reference.md', ['mod', 'bot']],
  ['bazaarplusplus-analyzer/contracts/', ['site', 'mod', 'installer', 'bot']],
  [
    'bazaarplusplus-analyzer/docs/specs/consumer-data-contract.md',
    ['site', 'mod', 'installer', 'bot']
  ],
  // The release lane runs @bpp/runs against the mod's V6 golden.
  [
    'bazaarplusplus-mod/docs/contracts/',
    ['server', 'analyzer', 'bot', 'release']
  ],
  ['bazaarplusplus-android/contracts/', ['mod']],
  [
    'bazaarplusplus-mod/tests/BundleV6Codec.Tests/fixtures/',
    ['server', 'analyzer', 'bot', 'release']
  ],
  [
    'bazaarplusplus-mod/tests/BundleQueueSqliteStore.Tests/fixtures/',
    ['installer']
  ],
  [
    'bazaarplusplus-mod/tests/BundlePipeline.Tests/fixtures/local-stream-command.json',
    ['installer']
  ],
  [
    'bazaarplusplus-mod/tests/BundlePipeline.Tests/fixtures/battle-snapshots.golden.txt',
    ['installer']
  ],
  [
    'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/history-database-v6.schema.sql',
    ['installer', 'release']
  ],
  ['bazaarplusplus-mod/src/BazaarPlusPlus.Storage/BundleQueue/', ['installer']],
  [
    'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/RunLog/RunLogSchema.cs',
    ['installer', 'release']
  ],
  [
    'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/BazaarPlusPlus.history-database.json',
    ['installer', 'release', 'android']
  ],
  ['bazaarplusplus-mod/build/game-libs.lock.json', ['release', 'site']],
  // Generated snapshots are gitignored. Preserve the Site check if one enters a diff.
  ['bazaarplusplus-mod/game-libs/', ['site']],
  // release/snapshot-lock.test.ts pins GAME_VERSION_PATTERN to the first and
  // release/game-libs-interop.test.ts evaluates the second against a captured
  // lock.
  ['bazaarplusplus-mod/build/ManagedPath.props', ['release']],
  ['bazaarplusplus-mod/build/InteropPath.props', ['release']],
  ['bazaarplusplus-mod/global.json', ['release']],
  // The updater fixture checks the Mod's copy of the manifest endpoints.
  [
    'bazaarplusplus-mod/src/BazaarPlusPlus.Core/Infrastructure/ReleaseManifest/ReleaseManifestEndpoints.cs',
    ['release']
  ],
  ...WEB_PRODUCTS.map(({ dir }): [string, string[]] => [
    `${dir}/package.json`,
    ['release']
  ]),
  // Site browser goldens render the pinned hero portraits from the UI docs.
  ['bazaarplusplus-ui-docs/e2e/fixtures/card-art/', ['site']],
  ...[
    'rust-toolchain.toml',
    'installer.just',
    'src-tauri/.cargo/',
    'src-tauri/clippy.toml'
  ].map((file): [string, string[]] => [
    `bazaarplusplus-installer/${file}`,
    ['card-catalog']
  ]),
  [
    'bazaarplusplus-installer/src-tauri/Cargo.toml',
    ['card-catalog', 'release']
  ],
  [
    'bazaarplusplus-installer/src-tauri/Cargo.lock',
    ['card-catalog', 'release']
  ],
  ['bazaarplusplus-installer/static/support/', ['site']],
  ['bazaarplusplus-installer/src-tauri/resources/', ['mod']],
  ['bazaarplusplus-installer/scripts/headless.ts', ['mod']],
  [
    'bazaarplusplus-installer/src-tauri/history-database-compatibility.json',
    ['mod', 'release']
  ],
  ['bazaarplusplus-installer/src-tauri/tauri.conf.json', ['mod', 'release']],
  ...[
    'bunfig.toml',
    'src-tauri/tauri.macos.conf.json',
    'src-tauri/tauri.windows.conf.json'
  ].map((file): [string, string[]] => [
    `bazaarplusplus-installer/${file}`,
    ['release']
  ]),
  ['bazaarplusplus-installer/src-tauri/icons/source/', ['macos-icon']],
  [
    'bazaarplusplus-installer/scripts/release/compile-macos-icon.ts',
    ['macos-icon']
  ]
];

export function covers(input: string, file: string): boolean {
  return file === input || (input.endsWith('/') && file.startsWith(input));
}

// The release lane runs design::check. Editing a projection on its own must
// select the drift check even when the design source did not change.
const DESIGN_OUTPUTS = [
  'packages/ui/styles/tokens.css',
  'packages/ui/styles/theme.css',
  'packages/ui/src/game/hero-colors.g.ts',
  'bazaarplusplus-mod/src/BazaarPlusPlus.Core/Game/Supporters/BPPSupporterAttribution.Colors.g.cs',
  'bazaarplusplus-mod/src/BazaarPlusPlus/Infrastructure/UiTokens/InGameSizes.g.cs',
  'bazaarplusplus-mod/src/BazaarPlusPlus/Infrastructure/UiTokens/InGameTheme.g.cs',
  'bazaarplusplus-mod/src/BazaarPlusPlus.Mobile/Ui/InGameTheme.g.cs',
  'bazaarplusplus-android/app/src/main/res/values/bpp_tokens.xml',
  'bazaarplusplus-android/app/src/main/res/drawable/bpp_mark.xml',
  'bazaarplusplus-android/app/src/main/res/mipmap-anydpi/ic_launcher.xml',
  'bazaarplusplus-android/app/src/main/res/drawable-nodpi/hero_capsule_2x.jpg',
  'bazaarplusplus-android/app/src/main/res/drawable-nodpi/library_hero.jpg',
  'bazaarplusplus-installer/static/brand/bpp-mark.svg',
  'bazaarplusplus-server/src/modules/email-mark.g.ts',
  'bazaarplusplus-mod/src/BazaarPlusPlus/Resources/DesktopKit/',
  'bazaarplusplus-mod/src/BazaarPlusPlus/Resources/HistoryPanel/'
];

export function isDesignOutput(file: string): boolean {
  return DESIGN_OUTPUTS.some((output) => covers(output, file));
}

// Bare directory literals used as command working directories or to construct
// snapshot and packaging paths. These entries never authorize descendants.
const RELEASE_ROOTS: Record<string, string[]> = {
  'bazaarplusplus-android': ['android-app', 'android-release'],
  'bazaarplusplus-mod': [
    'android-app',
    'android-release',
    'artifact-manifest',
    'card-art',
    'game-assembly-snapshot',
    'game-libs',
    'game-libs-interop.test',
    'game-libs.test',
    'interop-snapshot',
    'payload',
    'payload-inventory.test'
  ],
  'bazaarplusplus-installer': [
    'android-release',
    'artifact-manifest.test',
    'cli',
    'cli.test',
    'history-database',
    'managed-payload',
    'managed-payload-chunks.test',
    'payload',
    'payload-coordinator.test',
    'product-release.test',
    'projections',
    'publish',
    'release-inputs.test'
  ]
};

// Exact non-contract literals. Keys name the only readers of these paths.
const PRODUCT_LITERALS: Record<string, string[]> = {
  // Design builds the token, launcher and kit filenames from these directories.
  'design/build.ts': ['bazaarplusplus-mod/src'],
  'design/brand.ts': ['bazaarplusplus-android/app/src/main/res'],
  'design/launcher-icon.ts': ['bazaarplusplus-android/app/src/main/res'],
  'design/kit-art.ts': [
    'bazaarplusplus-mod/src/BazaarPlusPlus/Resources/DesktopKit'
  ],
  // Runs verifies the Mod's V6 golden and extracts the schema from local snapshots.
  'packages/runs/test/run-payload.test.ts': [
    'bazaarplusplus-mod/tests/BundleV6Codec.Tests/fixtures/run-payload-v6.fixture.b64'
  ],
  'packages/runs/tools/message-schema/generate.ts': [
    'bazaarplusplus-mod/build/game-libs.lock.json',
    'bazaarplusplus-mod/game-libs'
  ],
  'packages/runs/test/message-schema.test.ts': ['bazaarplusplus-mod/game-libs'],
  // The snapshot tests remove and repopulate a temporary local cache.
  'release/game-libs.test.ts': ['bazaarplusplus-mod/game-libs'],
  // Inventory and digest tests enumerate project files and release scripts.
  'release/payload-inventory.test.ts': ['bazaarplusplus-mod/src'],
  'release/release-inputs.test.ts': [
    'bazaarplusplus-installer/scripts/release',
    'bazaarplusplus-mod/scripts'
  ],
  // The CLI names its driver. Recorder provenance pins a GitHub repository.
  'release/game-libs.ts': ['bazaarplusplus-mod/scripts/game.ts'],
  'release/native-recorder-input.ts': ['bazaarplusplus-mod'],
  'release/native-recorder-input.test.ts': ['bazaarplusplus-mod']
};

// An allowed data path is never an allowed import.
export function allowsProductPath(file: string, target: string): boolean {
  if (PRODUCT_LITERALS[file]?.includes(target)) return true;
  if (file.startsWith('design/')) return DESIGN_OUTPUTS.includes(target);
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
      'bazaarplusplus-installer/${file}',
      'bazaarplusplus-installer/src-tauri/target',
      'bazaarplusplus-installer/src-tauri/target/payload.lock',
      'bazaarplusplus-installer/src-tauri/resources',
      'bazaarplusplus-mod/src/Plugin.cs'
    ].includes(target)
  );
}
