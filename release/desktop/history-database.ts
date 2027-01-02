import fs from 'node:fs';
import path from 'node:path';

export const MOD_HISTORY_DATABASE_CONTRACT_PATH =
  'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/BazaarPlusPlus.history-database.json';
export const MOD_PATH_CONSTANTS_PATH =
  'bazaarplusplus-mod/src/BazaarPlusPlus.Storage/Paths/PathConstants.cs';
export const UPDATER_RUN_PATH =
  'bazaarplusplus-mod/src/BazaarPlusPlus.Updater/UpdaterRun.cs';
export const INSTALLER_HISTORY_DATABASE_COMPATIBILITY_PATH =
  'src-tauri/history-database-compatibility.json';
export const INSTALLER_CONFIG_PATH =
  'bazaarplusplus-installer/src-tauri/src/config.rs';
export const ANDROID_APP_FILES_PATH =
  'bazaarplusplus-android/app/src/main/java/com/bazaarplusplus/android/launch/AppFiles.java';

export interface HistoryDatabaseCompatibility {
  dataRootDirectoryName: string;
  supportedUserVersions: number[];
}

export interface HistoryDatabaseContract {
  dataRootDirectoryName: string;
  historyDatabaseUserVersion: number;
}

export interface HistoryDatabaseContractPaths {
  contractPath: string;
  compatibilityPath: string;
}

export interface WorkspaceDataRootPaths extends HistoryDatabaseContractPaths {
  modPathConstantsPath: string;
  updaterRunPath: string;
  installerConfigPath: string;
  androidAppFilesPath: string;
}

interface HistoryDatabaseCompatibilityFile extends HistoryDatabaseCompatibility {
  formatVersion: number;
}

interface HistoryDatabaseContractFile extends HistoryDatabaseContract {
  formatVersion: number;
}

function readJson(file: string, label: string): unknown {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8'));
  } catch (error) {
    throw new Error(
      `Cannot read ${label} at ${file}: ${error instanceof Error ? error.message : String(error)}`,
      { cause: error }
    );
  }
}

function isPositiveInteger(value: number): boolean {
  return Number.isSafeInteger(value) && value > 0;
}

function isDirectoryName(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    value.length > 0 &&
    value.trim() === value &&
    !/[\\/]/.test(value) &&
    value !== '.' &&
    value !== '..'
  );
}

export function readHistoryDatabaseCompatibility(
  compatibilityPath: string
): HistoryDatabaseCompatibility {
  const compatibility = readJson(
    compatibilityPath,
    'installer history database compatibility contract'
  ) as HistoryDatabaseCompatibilityFile;
  const versions = compatibility.supportedUserVersions;
  if (
    compatibility.formatVersion !== 1 ||
    !isDirectoryName(compatibility.dataRootDirectoryName) ||
    !Array.isArray(versions) ||
    versions.length === 0 ||
    versions.some(
      (version, index) =>
        !isPositiveInteger(version) ||
        (index > 0 && version <= versions[index - 1])
    )
  ) {
    throw new Error(
      `Invalid installer history database compatibility contract: ${compatibilityPath}`
    );
  }
  return {
    dataRootDirectoryName: compatibility.dataRootDirectoryName,
    supportedUserVersions: versions
  };
}

export function readHistoryDatabaseContract(
  contractPath: string
): HistoryDatabaseContract {
  const contract = readJson(
    contractPath,
    'BazaarPlusPlus history database contract'
  ) as HistoryDatabaseContractFile;
  if (
    contract.formatVersion !== 1 ||
    !isDirectoryName(contract.dataRootDirectoryName) ||
    !isPositiveInteger(contract.historyDatabaseUserVersion)
  ) {
    throw new Error(
      `Invalid BazaarPlusPlus history database contract: ${contractPath}`
    );
  }
  return {
    dataRootDirectoryName: contract.dataRootDirectoryName,
    historyDatabaseUserVersion: contract.historyDatabaseUserVersion
  };
}

// Keep support for older databases that the current mod has yet to open.
export function assertHistoryDatabaseCompatibility({
  contractPath,
  compatibilityPath
}: HistoryDatabaseContractPaths): number {
  const contract = readHistoryDatabaseContract(contractPath);
  const compatibility = readHistoryDatabaseCompatibility(compatibilityPath);
  if (compatibility.dataRootDirectoryName !== contract.dataRootDirectoryName) {
    throw new Error(
      `BazaarPlusPlus Data Root ${contract.dataRootDirectoryName} (${contractPath}) must be the Data Root the installer reads; the installer reads ${compatibility.dataRootDirectoryName} (${compatibilityPath}). Change both in one pull request; for a staged Payload, re-run just release::prepare <platform> from this revision.`
    );
  }
  const userVersion = contract.historyDatabaseUserVersion;
  const supported = compatibility.supportedUserVersions;
  if (supported.at(-1) !== userVersion) {
    throw new Error(
      `BazaarPlusPlus database schema ${userVersion} (${contractPath}) must be the newest version the installer supports; the installer supports ${supported.join(',')} (${compatibilityPath}). Change both in one pull request; for a staged Payload, re-run just release::prepare <platform> from this revision.`
    );
  }
  return userVersion;
}

function stripSourceComments(source: string): string {
  let out = '';
  for (let index = 0; index < source.length; index++) {
    const ch = source[index];
    const next = source[index + 1];
    if (ch === '/' && next === '/') {
      index += 2;
      while (index < source.length && source[index] !== '\n') index++;
      out += '\n';
      continue;
    }
    if (ch === '/' && next === '*') {
      index += 2;
      while (
        index < source.length &&
        !(source[index] === '*' && source[index + 1] === '/')
      )
        index++;
      index++;
      out += ' ';
      continue;
    }
    if (ch === '"') {
      out += ch;
      index++;
      while (index < source.length) {
        const strCh = source[index];
        out += strCh;
        if (strCh === '\\' && index + 1 < source.length) {
          index++;
          out += source[index];
        } else if (strCh === '"') {
          break;
        }
        index++;
      }
      continue;
    }
    out += ch;
  }
  return out;
}

function readSourceDataRootConstant(
  filePath: string,
  label: string,
  pattern: RegExp
): string {
  let source: string;
  try {
    source = fs.readFileSync(filePath, 'utf8');
  } catch (error) {
    throw new Error(
      `Cannot read ${label} at ${filePath}: ${error instanceof Error ? error.message : String(error)}`,
      { cause: error }
    );
  }
  const matches = [...stripSourceComments(source).matchAll(pattern)];
  if (matches.length !== 1) {
    throw new Error(
      `Invalid Data Root declaration in ${label} (${filePath}): expected exactly one constant definition, found ${matches.length}`
    );
  }
  const value = matches[0][1];
  if (!isDirectoryName(value)) {
    throw new Error(
      `Invalid Data Root directory name in ${label} (${filePath}): ${JSON.stringify(value)}`
    );
  }
  return value;
}

export function assertDataRootAlignment({
  contractPath,
  compatibilityPath,
  modPathConstantsPath,
  updaterRunPath,
  installerConfigPath,
  androidAppFilesPath
}: WorkspaceDataRootPaths): number {
  const userVersion = assertHistoryDatabaseCompatibility({
    contractPath,
    compatibilityPath
  });
  const contract = readHistoryDatabaseContract(contractPath);
  const compatibility = readHistoryDatabaseCompatibility(compatibilityPath);
  const declarations = [
    {
      label: 'mod history-database contract',
      value: contract.dataRootDirectoryName,
      file: contractPath
    },
    {
      label: 'mod PathConstants.DataRootDirectoryName',
      value: readSourceDataRootConstant(
        modPathConstantsPath,
        'mod PathConstants',
        /\bpublic\s+const\s+string\s+DataRootDirectoryName\s*=\s*"([^"\\]*)"\s*;/g
      ),
      file: modPathConstantsPath
    },
    {
      label: 'Updater UpdaterRun.DataRootDirectoryName',
      value: readSourceDataRootConstant(
        updaterRunPath,
        'Updater UpdaterRun',
        /\bpublic\s+const\s+string\s+DataRootDirectoryName\s*=\s*"([^"\\]*)"\s*;/g
      ),
      file: updaterRunPath
    },
    {
      label: 'installer history-database-compatibility',
      value: compatibility.dataRootDirectoryName,
      file: compatibilityPath
    },
    {
      label: 'installer config.BAZAAR_DATA_DIRECTORY',
      value: readSourceDataRootConstant(
        installerConfigPath,
        'installer config',
        /\bpub\s+const\s+BAZAAR_DATA_DIRECTORY\s*:\s*&str\s*=\s*"([^"\\]*)"\s*;/g
      ),
      file: installerConfigPath
    },
    {
      label: 'Android AppFiles.DATA_ROOT',
      value: readSourceDataRootConstant(
        androidAppFilesPath,
        'Android AppFiles',
        /\bstatic\s+final\s+String\s+DATA_ROOT\s*=\s*"([^"\\]*)"\s*;/g
      ),
      file: androidAppFilesPath
    }
  ];
  const expected = contract.dataRootDirectoryName;
  if (declarations.some((entry) => entry.value !== expected)) {
    const details = declarations
      .map((entry) => `  - ${entry.label}: ${entry.value} (${entry.file})`)
      .join('\n');
    throw new Error(
      `Data Root directory name must agree across mod, Updater, installer, and Android:\n${details}`
    );
  }
  return userVersion;
}

export function assertWorkspaceHistoryDatabaseCompatibility(
  workspaceRoot: string
): number {
  return assertDataRootAlignment({
    contractPath: path.join(workspaceRoot, MOD_HISTORY_DATABASE_CONTRACT_PATH),
    modPathConstantsPath: path.join(workspaceRoot, MOD_PATH_CONSTANTS_PATH),
    updaterRunPath: path.join(workspaceRoot, UPDATER_RUN_PATH),
    compatibilityPath: path.join(
      workspaceRoot,
      'bazaarplusplus-installer',
      INSTALLER_HISTORY_DATABASE_COMPATIBILITY_PATH
    ),
    installerConfigPath: path.join(workspaceRoot, INSTALLER_CONFIG_PATH),
    androidAppFilesPath: path.join(workspaceRoot, ANDROID_APP_FILES_PATH)
  });
}
