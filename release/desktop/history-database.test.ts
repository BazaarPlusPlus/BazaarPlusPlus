import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { afterEach, expect, test } from 'vite-plus/test';

import {
  assertDataRootAlignment,
  assertHistoryDatabaseCompatibility,
  assertWorkspaceHistoryDatabaseCompatibility
} from './history-database.ts';
import type {
  HistoryDatabaseContractPaths,
  WorkspaceDataRootPaths
} from './history-database.ts';
import { WORKSPACE_ROOT } from '../product.ts';

const roots: string[] = [];

afterEach(() => {
  for (const root of roots.splice(0))
    fs.rmSync(root, { recursive: true, force: true });
});

interface FixtureOptions {
  userVersion: number;
  supported: number[];
  modDataRoot?: string | undefined;
  installerDataRoot?: string | undefined;
}

function fixture({
  userVersion,
  supported,
  ...dataRoots
}: FixtureOptions): HistoryDatabaseContractPaths {
  const { modDataRoot, installerDataRoot } = {
    modDataRoot: 'BazaarPlusPlusV7',
    installerDataRoot: 'BazaarPlusPlusV7',
    ...dataRoots
  };
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-history-db-'));
  roots.push(root);
  const contractPath = path.join(root, 'history-database.json');
  const compatibilityPath = path.join(root, 'compatibility.json');
  fs.writeFileSync(
    contractPath,
    JSON.stringify({
      formatVersion: 1,
      dataRootDirectoryName: modDataRoot,
      historyDatabaseUserVersion: userVersion
    })
  );
  fs.writeFileSync(
    compatibilityPath,
    JSON.stringify({
      formatVersion: 1,
      dataRootDirectoryName: installerDataRoot,
      supportedUserVersions: supported
    })
  );
  return { contractPath, compatibilityPath };
}

test('accepts a mod schema equal to the newest supported version', () => {
  expect(
    assertHistoryDatabaseCompatibility(
      fixture({ userVersion: 3, supported: [1, 2, 3] })
    )
  ).toBe(3);
});

test('rejects a mod schema the installer cannot read', () => {
  expect(() =>
    assertHistoryDatabaseCompatibility(
      fixture({ userVersion: 4, supported: [1, 2, 3] })
    )
  ).toThrow(/database schema 4[\s\S]*supports 1,2,3/);
});

test('rejects an installer that claims a schema the mod never wrote', () => {
  expect(() =>
    assertHistoryDatabaseCompatibility(
      fixture({ userVersion: 2, supported: [1, 2, 3] })
    )
  ).toThrow(/database schema 2[\s\S]*supports 1,2,3/);
});

test.each([
  [[], 'empty'],
  [[2, 1], 'unsorted'],
  [[1, 1], 'duplicated'],
  [[0, 1], 'non-positive']
])('rejects %j supported versions (%s)', (supported) => {
  expect(() =>
    assertHistoryDatabaseCompatibility(fixture({ userVersion: 1, supported }))
  ).toThrow(/Invalid installer history database compatibility contract/);
});

test('rejects an invalid mod contract', () => {
  expect(() =>
    assertHistoryDatabaseCompatibility(
      fixture({ userVersion: 0, supported: [1] })
    )
  ).toThrow(/Invalid BazaarPlusPlus history database contract/);
});

test('rejects an installer that reads a different Data Root than the mod writes', () => {
  expect(() =>
    assertHistoryDatabaseCompatibility(
      fixture({
        userVersion: 3,
        supported: [1, 2, 3],
        modDataRoot: 'BazaarPlusPlusV7',
        installerDataRoot: 'BazaarPlusPlusV6'
      })
    )
  ).toThrow(
    /Data Root BazaarPlusPlusV7[\s\S]*installer reads BazaarPlusPlusV6/
  );
});

test.each<[string | undefined, string]>([
  [undefined, 'missing'],
  ['', 'empty'],
  ['a/b', 'nested'],
  ['..', 'parent']
])('rejects a mod contract whose Data Root is %j (%s)', (modDataRoot) => {
  expect(() =>
    assertHistoryDatabaseCompatibility(
      fixture({ userVersion: 3, supported: [1, 2, 3], modDataRoot })
    )
  ).toThrow(/Invalid BazaarPlusPlus history database contract/);
});

test.each<[string | undefined, string]>([
  [undefined, 'missing'],
  ['', 'empty'],
  ['a\\b', 'nested'],
  ['.', 'current']
])(
  'rejects an installer compatibility contract whose Data Root is %j (%s)',
  (installerDataRoot) => {
    expect(() =>
      assertHistoryDatabaseCompatibility(
        fixture({ userVersion: 3, supported: [1, 2, 3], installerDataRoot })
      )
    ).toThrow(/Invalid installer history database compatibility contract/);
  }
);

function workspaceDataRootFixture(
  overrides: Partial<{
    contractDataRoot: string;
    pathConstantsSource: string;
    updaterRunSource: string;
    compatibilityDataRoot: string;
    installerConfigSource: string;
    androidAppFilesSource: string;
  }> = {}
): WorkspaceDataRootPaths {
  const {
    contractDataRoot = 'BazaarPlusPlusV7',
    pathConstantsSource = '// url "https://cdn.example/a//b"\npublic static class PathConstants {\n    public const string DataRootDirectoryName = "BazaarPlusPlusV7";\n}\n',
    updaterRunSource = '/* public const string DataRootDirectoryName = "Old"; */\ninternal static class UpdaterRun {\n    public const string DataRootDirectoryName = "BazaarPlusPlusV7";\n}\n',
    compatibilityDataRoot = 'BazaarPlusPlusV7',
    installerConfigSource = '/// PathConstants.DataRootDirectoryName\npub const BAZAAR_DATA_DIRECTORY: &str = "BazaarPlusPlusV7";\n',
    androidAppFilesSource = 'final class AppFiles {\n    static final String DATA_ROOT = "BazaarPlusPlusV7";\n}\n'
  } = overrides;
  const base = fixture({
    userVersion: 1,
    supported: [1],
    modDataRoot: contractDataRoot,
    installerDataRoot: compatibilityDataRoot
  });
  const root = path.dirname(base.contractPath);
  const modPathConstantsPath = path.join(root, 'PathConstants.cs');
  const updaterRunPath = path.join(root, 'UpdaterRun.cs');
  const installerConfigPath = path.join(root, 'config.rs');
  const androidAppFilesPath = path.join(root, 'AppFiles.java');
  fs.writeFileSync(modPathConstantsPath, pathConstantsSource);
  fs.writeFileSync(updaterRunPath, updaterRunSource);
  fs.writeFileSync(installerConfigPath, installerConfigSource);
  fs.writeFileSync(androidAppFilesPath, androidAppFilesSource);
  return {
    ...base,
    modPathConstantsPath,
    updaterRunPath,
    installerConfigPath,
    androidAppFilesPath
  };
}

test('workspace Data Root parity gate accepts aligned declarations and real workspace', () => {
  expect(assertDataRootAlignment(workspaceDataRootFixture())).toBe(1);
  expect(assertWorkspaceHistoryDatabaseCompatibility(WORKSPACE_ROOT)).toBe(1);
});

test.each([
  [
    'PathConstants.cs',
    {
      pathConstantsSource:
        'public static class PathConstants { public const string DataRootDirectoryName = "BazaarPlusPlusV6"; }'
    },
    /mod PathConstants\.DataRootDirectoryName: BazaarPlusPlusV6/
  ],
  [
    'UpdaterRun.cs',
    {
      updaterRunSource:
        'internal static class UpdaterRun { public const string DataRootDirectoryName = "BazaarPlusPlusV6"; }'
    },
    /Updater UpdaterRun\.DataRootDirectoryName: BazaarPlusPlusV6/
  ],
  [
    'config.rs',
    {
      installerConfigSource:
        'pub const BAZAAR_DATA_DIRECTORY: &str = "BazaarPlusPlusV6";'
    },
    /installer config\.BAZAAR_DATA_DIRECTORY: BazaarPlusPlusV6/
  ],
  [
    'AppFiles.java',
    {
      androidAppFilesSource:
        'final class AppFiles { static final String DATA_ROOT = "BazaarPlusPlusV6"; }'
    },
    /Android AppFiles\.DATA_ROOT: BazaarPlusPlusV6/
  ]
])(
  'workspace Data Root parity gate rejects drift in %s',
  (_name, override, pattern) => {
    expect(() =>
      assertDataRootAlignment(workspaceDataRootFixture(override))
    ).toThrow(pattern);
  }
);

test.each([
  [
    'commented-out PathConstants.cs constant',
    {
      pathConstantsSource:
        '// public const string DataRootDirectoryName = "BazaarPlusPlusV7";'
    },
    /Invalid Data Root declaration in mod PathConstants/
  ],
  [
    'duplicate UpdaterRun.cs constant',
    {
      updaterRunSource:
        'public const string DataRootDirectoryName = "BazaarPlusPlusV7";\npublic const string DataRootDirectoryName = "BazaarPlusPlusV7";'
    },
    /Invalid Data Root declaration in Updater UpdaterRun/
  ],
  [
    'nested path in config.rs',
    {
      installerConfigSource: 'pub const BAZAAR_DATA_DIRECTORY: &str = "bad/v7";'
    },
    /Invalid Data Root directory name in installer config/
  ],
  [
    'empty value in AppFiles.java',
    {
      androidAppFilesSource: 'static final String DATA_ROOT = "";'
    },
    /Invalid Data Root directory name in Android AppFiles/
  ]
])(
  'workspace Data Root parity gate rejects malformed declaration (%s)',
  (_name, override, pattern) => {
    expect(() =>
      assertDataRootAlignment(workspaceDataRootFixture(override))
    ).toThrow(pattern);
  }
);
