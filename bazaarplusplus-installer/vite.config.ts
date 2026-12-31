import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import {
  defaultClientConditions,
  defaultServerConditions,
  defineConfig,
  lazyPlugins,
  searchForWorkspaceRoot
} from 'vite-plus';
import { APP_LINT_RULES, webFmt, webLint } from '../scripts/web/web-vite.ts';

const host = process.env.TAURI_DEV_HOST;
const pkg = JSON.parse(readFileSync('package.json', 'utf-8')) as {
  version: string;
};

export default defineConfig({
  fmt: webFmt([
    'src/types/generated/**',
    'src/__shell_snapshots__/**',
    // Rust tests compare these goldens byte for byte.
    'src-tauri/tests/goldens/**',
    // Icon Composer owns this file.
    'src-tauri/icons/source/**',
    // oxfmt aligns tables by character count, which breaks Chinese tables.
    '**/*.md'
  ]),
  lint: webLint({
    ignorePatterns: [
      'build/**',
      'src-tauri/target/**',
      'src/types/generated/**'
    ],
    rules: {
      ...APP_LINT_RULES,
      'eslint/no-await-in-loop': 'off',
      // This app intentionally uses latest-ref and trigger-dependency patterns and does not use the React Compiler.
      'react/refs': 'off',
      'react/exhaustive-effect-dependencies': 'off',
      'react/set-state-in-effect': 'off',
      'react/memo-dependencies': 'off',
      'react/globals': 'off',
      'react/immutability': 'off',
      // Tauri and Vite inject `__NAME__` globals.
      'eslint/no-underscore-dangle': 'off',
      'import/no-named-as-default': 'off',
      'promise/always-return': 'off'
    },
    overrides: [
      {
        // Release scripts sort string paths; the default code-unit order is the
        // deterministic order the manifests and zips depend on.
        files: ['scripts/**/*.ts'],
        rules: {
          'typescript/require-array-sort-compare': 'off',
          // Bun runs these files as the root tooling, under the same rules
          // (../vite.config.ts).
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
          'typescript/no-non-null-assertion': 'error'
        }
      },
      {
        files: ['**/*.test.{ts,tsx,js}'],
        rules: {
          'vitest/require-mock-type-parameters': 'off',
          'vitest/require-to-throw-message': 'off',
          'vitest/no-conditional-expect': 'off',
          'typescript/no-non-null-assertion': 'off'
        }
      }
    ]
  }),
  plugins: lazyPlugins(() => [tailwindcss(), react()]),
  resolve: {
    conditions: ['@bpp/source', ...defaultClientConditions],
    dedupe: ['react', 'react-dom']
  },
  ssr: {
    resolve: {
      conditions: ['@bpp/source', ...defaultServerConditions]
    }
  },
  define: {
    __FRONTEND_VERSION__: JSON.stringify(pkg.version)
  },
  build: {
    outDir: 'build',
    rollupOptions: {
      input: {
        main: resolve(__dirname, 'index.html'),
        'overlay-v2': resolve(__dirname, 'overlay-v2.html')
      }
    },
    emptyOutDir: true
  },
  clearScreen: false,
  server: {
    port: 14207,
    strictPort: true,
    host: host || '0.0.0.0',
    hmr: host
      ? {
          protocol: 'ws',
          host,
          port: 14208
        }
      : undefined,
    watch: {
      ignored: ['**/src-tauri/**']
    },
    fs: {
      allow: [searchForWorkspaceRoot(process.cwd())]
    }
  }
});
