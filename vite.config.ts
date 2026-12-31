import { defineConfig } from 'vite-plus';
import { SELF_CHECKED } from './scripts/workspace/workspace-topology.ts';

// Each bazaarplusplus-* project and packages/ui checks itself with its own config;
// bazaarplusplus-mod/scripts/** is TypeScript tooling checked at the root.
const ignorePatterns = [
  ...SELF_CHECKED.filter(({ name }) => name !== 'mod').map(
    ({ dir }) => `${dir}/**`
  ),
  'bazaarplusplus-mod/src/**',
  'bazaarplusplus-mod/tests/**',
  'bazaarplusplus-mod/build/**',
  'bazaarplusplus-mod/tools/**',
  'bazaarplusplus-mod/native/**',
  'bazaarplusplus-mod/artifacts/**',
  'bazaarplusplus-mod/game-libs/**',
  'bazaarplusplus-mod/decompiled*/**',
  // A symlink to .agents/skills, which is checked under its real path.
  '.claude/**',
  // oxfmt aligns tables by character count, which breaks Chinese tables.
  '**/*.md',
  'packages/runs/message-stream/game-message-schema.json'
];

export default defineConfig({
  test: {
    environment: 'node',
    // The tests drive git, just, bash, MSBuild and Bun children; under a full
    // parallel run a cold start exceeds the 5 s default.
    testTimeout: 60_000,
    projects: [
      {
        extends: true,
        test: { name: 'release', include: ['release/**/*.test.ts'] }
      },
      {
        extends: true,
        test: {
          name: 'runs',
          include: ['packages/runs/**/*.test.ts']
        }
      },
      {
        extends: true,
        test: {
          name: 'tooling',
          include: [
            'scripts/**/*.test.ts',
            '.github/scripts/*.test.ts',
            'design/*.test.ts',
            'governance/**/*.test.ts',
            '.agents/skills/*/scripts/*.test.ts',
            'bazaarplusplus-mod/scripts/**/*.test.ts'
          ]
        }
      }
    ]
  },
  fmt: {
    // Preserve byte-for-byte Run Message Stream goldens.
    ignorePatterns: [
      ...ignorePatterns,
      'packages/runs/test/fixtures/run-stream.*.json'
    ],
    singleQuote: true,
    trailingComma: 'none',
    printWidth: 80,
    sortPackageJson: false
  },
  lint: {
    ignorePatterns,
    plugins: ['typescript'],
    categories: {
      correctness: 'off'
    },
    rules: {
      'typescript/no-explicit-any': 'error',
      'typescript/ban-ts-comment': [
        'error',
        {
          'ts-expect-error': true,
          'ts-ignore': true,
          'ts-nocheck': true,
          'ts-check': false
        }
      ],
      'typescript/no-import-type-side-effects': 'error',
      'typescript/no-non-null-assertion': 'error',
      'vite-plus/prefer-vite-plus-imports': 'error'
    },
    overrides: [
      {
        files: ['**/*.test.ts', '**/test-support/**'],
        rules: {
          'typescript/no-non-null-assertion': 'off'
        }
      }
    ],
    options: {
      typeAware: true,
      typeCheck: true
    },
    jsPlugins: [
      {
        name: 'vite-plus',
        specifier: 'vite-plus/oxlint-plugin'
      }
    ]
  }
});
