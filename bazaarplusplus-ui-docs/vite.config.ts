import { join } from 'node:path';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';
import {
  defaultClientConditions,
  defaultServerConditions,
  defineConfig,
  lazyPlugins,
  searchForWorkspaceRoot
} from 'vite-plus';
import { cardArtDev } from '../scripts/web/card-art-dev.ts';
import { APP_LINT_RULES, webFmt, webLint } from '../scripts/web/web-vite.ts';

export default defineConfig({
  test: { include: ['test/**/*.test.ts'] },
  fmt: webFmt([
    'dist/**',
    '.wrangler/**',
    '**/*.md',
    'e2e/__snapshots__/**',
    'test-results/**',
    'playwright-report/**',

    // Goldens and fixtures the tests compare byte for byte.
    'e2e/fixtures/card-art/**',
    'src/demo-data/*.json'
  ]),
  lint: webLint({
    ignorePatterns: [
      'dist/**',
      '.wrangler/**',
      'test-results/**',
      'playwright-report/**'
    ],
    rules: APP_LINT_RULES,
    overrides: [
      {
        files: ['test/**/*.{ts,tsx}'],
        rules: {
          'vitest/require-mock-type-parameters': 'off'
        }
      }
    ]
  }),
  plugins: lazyPlugins(() => [
    react(),
    tailwindcss(),
    cardArtDev(join(import.meta.dirname, 'e2e/fixtures/card-art'))
  ]),
  resolve: {
    conditions: ['@bpp/source', ...defaultClientConditions],
    dedupe: ['react', 'react-dom']
  },
  ssr: {
    resolve: {
      conditions: ['@bpp/source', ...defaultServerConditions]
    }
  },
  server: {
    fs: {
      allow: [searchForWorkspaceRoot(process.cwd())]
    }
  }
});
