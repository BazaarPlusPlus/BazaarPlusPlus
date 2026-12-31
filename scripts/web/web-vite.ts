import type { OxfmtConfig } from 'vite-plus/fmt';
import type { OxlintConfig } from 'vite-plus/lint';

// Vite+ settings shared by packages/ui and the web products. Each project
// keeps its own ignores, extra rules, overrides and build settings.

export function webFmt(ignorePatterns: string[]): OxfmtConfig {
  return {
    singleQuote: true,
    trailingComma: 'none',
    printWidth: 80,
    sortPackageJson: false,
    ignorePatterns
  };
}

export function webLint({
  ignorePatterns,
  rules,
  overrides
}: Pick<OxlintConfig, 'ignorePatterns' | 'rules' | 'overrides'>): OxlintConfig {
  return {
    plugins: [
      'typescript',
      'oxc',
      'unicorn',
      'react',
      'jsx-a11y',
      'import',
      'promise',
      'vitest'
    ],
    categories: {
      correctness: 'error',
      suspicious: 'error',
      perf: 'error'
    },
    ignorePatterns,
    rules: {
      'react/react-in-jsx-scope': 'off',
      'jsx-a11y/prefer-tag-over-role': 'off',
      'jsx-a11y/control-has-associated-label': 'off',
      'import/no-unassigned-import': 'off',
      'typescript/no-unsafe-type-assertion': 'off',
      'typescript/consistent-return': 'off',
      'vite-plus/prefer-vite-plus-imports': 'error',
      ...rules
    },
    overrides,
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
  };
}

// The site, UI docs and installer apps also allow these.
export const APP_LINT_RULES: OxlintConfig['rules'] = {
  'unicorn/no-array-sort': 'off',
  'unicorn/no-array-reverse': 'off',
  'react/no-array-index-key': 'off',
  'typescript/unbound-method': 'off'
};
