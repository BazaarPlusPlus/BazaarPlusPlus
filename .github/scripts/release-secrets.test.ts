import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import type { SpawnSyncReturns } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'vite-plus/test';

import {
  loadGithubSecrets,
  releaseWorkflowNames,
  type GithubSecretsTable
} from '../../release/github-secrets.ts';

const scriptsDir = import.meta.dirname;
const script = path.join(scriptsDir, 'release-secrets.ts');
const workflow = path.join(scriptsDir, '..', 'workflows', 'release.yml');

// Distinct values so a leak is attributable to one name.
const keystoreBytes = Buffer.from([0x30, 0x82, 0x0a, 0x00, 0xff, 0x10, 0x42]);
const values: Record<string, string> = {
  CLOUDFLARE_ACCOUNT_ID: 'value-account-id',
  CLOUDFLARE_API_TOKEN: 'value-operator-token',
  TAURI_SIGNING_PRIVATE_KEY: 'value-updater-key\nline two\n',
  MAINLAND_MIRROR_SSH_KEY: 'value-mirror-key\n',
  APPLE_SIGNING_IDENTITY: 'Developer ID Application: Example (TEAMID)',
  APPLE_API_ISSUER: 'value-issuer',
  APPLE_API_KEY: 'KEYID1234',
  APPLE_API_KEY_P8: '-----BEGIN PRIVATE KEY-----\nvalue-p8\n',
  APPLE_CERTIFICATE: 'value-certificate',
  APPLE_CERTIFICATE_PASSWORD: 'value-certificate-password',
  ANDROID_KEYSTORE: keystoreBytes.toString('base64'),
  ANDROID_KEYSTORE_PASSWORD: 'value-android-keystore-password',
  ANDROID_KEY_ALIAS: 'value-android-alias'
};

function run(args: string[], secrets: Record<string, string> = values) {
  const env: NodeJS.ProcessEnv = { PATH: process.env.PATH, HOME: os.tmpdir() };
  for (const [name, value] of Object.entries(secrets)) env[name] = value;
  return spawnSync(process.execPath, [script, ...args], {
    env,
    encoding: 'utf8'
  });
}

function assertNoValueLeak(result: SpawnSyncReturns<string>) {
  for (const value of Object.values(values)) {
    assert.ok(
      !result.stdout.includes(value) && !result.stderr.includes(value),
      `secret value printed: ${value}`
    );
  }
}

function releaseWorkflowSecrets(table: GithubSecretsTable): string[] {
  return table.items
    .filter((item) => item.release && item.scope.endsWith('-secret'))
    .map((item) => item.name);
}

function releaseWorkflowVariables(table: GithubSecretsTable): string[] {
  return table.items
    .filter((item) => item.release && item.scope.endsWith('-variable'))
    .map((item) => item.name);
}

test('release.yml reads exactly the names the table lists, each at its scope', () => {
  const text = fs.readFileSync(workflow, 'utf8');
  const table = loadGithubSecrets();
  const referenced = (kind: string) =>
    [
      ...new Set(
        [...text.matchAll(new RegExp(`${kind}\\.([A-Z0-9_]+)`, 'g'))].map(
          (m) => m[1]
        )
      )
    ].sort();
  const names = run(['names']);
  assert.equal(names.status, 0, names.stderr);
  assert.deepEqual(
    names.stdout.trim().split('\n').sort(),
    releaseWorkflowNames(table).sort()
  );
  assert.deepEqual(referenced('secrets'), releaseWorkflowSecrets(table).sort());
  assert.deepEqual(referenced('vars'), releaseWorkflowVariables(table).sort());
  assert.deepEqual(
    Object.keys(values).sort(),
    releaseWorkflowNames(table).sort()
  );
});

test('check passes when every name of the stage is present', () => {
  for (const platform of ['macos', 'windows', 'android']) {
    for (const stage of ['prepare', 'release']) {
      const result = run(['check', platform, stage]);
      assert.equal(result.status, 0, result.stdout + result.stderr);
      assert.match(result.stdout, /secrets for the .* stage are present/);
      assertNoValueLeak(result);
    }
  }
});

test('check names each missing name and its local source, then fails', () => {
  const secrets = {
    ...values,
    APPLE_API_KEY_P8: '',
    CLOUDFLARE_ACCOUNT_ID: ''
  };
  const result = run(['check', 'macos', 'release'], secrets);
  assert.equal(result.status, 1);
  assert.match(
    result.stdout,
    /::error title=Missing secret::APPLE_API_KEY_P8 is not set for this run; its value is: contents of keys\/AuthKey_<APPLE_API_KEY>\.p8/
  );
  assert.match(
    result.stdout,
    /::error title=Missing secret::CLOUDFLARE_ACCOUNT_ID is not set for this run; its value is: config\.toml \[cloudflare\] CLOUDFLARE_ACCOUNT_ID/
  );
  assert.match(result.stderr, /2 required secret\(s\) missing/);
  assertNoValueLeak(result);
});

test('a dry run needs only the operator token and the account id', () => {
  const secrets = {
    CLOUDFLARE_ACCOUNT_ID: values.CLOUDFLARE_ACCOUNT_ID,
    CLOUDFLARE_API_TOKEN: values.CLOUDFLARE_API_TOKEN
  };
  for (const platform of ['macos', 'windows', 'android']) {
    assert.equal(run(['check', platform, 'prepare'], secrets).status, 0);
    assert.equal(run(['check', platform, 'release'], secrets).status, 1);
  }
});

test('every platform needs the mainland mirror key only to release', () => {
  const secrets = { ...values, MAINLAND_MIRROR_SSH_KEY: '' };
  for (const platform of ['macos', 'windows', 'android']) {
    assert.equal(run(['check', platform, 'prepare'], secrets).status, 0);
    const result = run(['check', platform, 'release'], secrets);
    assert.equal(result.status, 1);
    assert.match(
      result.stdout,
      /::error title=Missing secret::MAINLAND_MIRROR_SSH_KEY is not set for this run; its value is: contents of keys\/mainland-mirror-ssh-key/
    );
  }
});

test('windows needs no Apple material and no Android keystore', () => {
  const secrets = { ...values };
  for (const name of Object.keys(values))
    if (name.startsWith('APPLE_') || name.startsWith('ANDROID_'))
      secrets[name] = '';
  assert.equal(run(['check', 'windows', 'release'], secrets).status, 0);
  const macos = run(['check', 'macos', 'release'], secrets);
  assert.equal(macos.status, 1);
  assert.match(macos.stderr, /6 required secret\(s\) missing/);
});

test('stage writes the files bundle.ts reads from BPP_SIGNING_SECRETS_DIR', (t) => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-release-secrets-'));
  t.onTestFinished(() => fs.rmSync(root, { recursive: true, force: true }));
  const macos = path.join(root, 'macos');
  let result = run(['stage', 'macos', macos]);
  assert.equal(result.status, 0, result.stdout + result.stderr);
  assertNoValueLeak(result);
  assert.deepEqual(fs.readdirSync(macos).sort(), [
    'AuthKey_KEYID1234.p8',
    'apple-api-issuer',
    'apple-api-key',
    'apple-signing-identity',
    'tauri-updater.key'
  ]);
  assert.equal(
    fs.readFileSync(path.join(macos, 'tauri-updater.key'), 'utf8'),
    values.TAURI_SIGNING_PRIVATE_KEY
  );
  assert.equal(
    fs.readFileSync(path.join(macos, 'AuthKey_KEYID1234.p8'), 'utf8'),
    values.APPLE_API_KEY_P8
  );
  assert.equal(
    fs.readFileSync(path.join(macos, 'apple-signing-identity'), 'utf8'),
    values.APPLE_SIGNING_IDENTITY
  );
  if (process.platform !== 'win32') {
    assert.equal(fs.statSync(macos).mode & 0o777, 0o700);
    for (const file of fs.readdirSync(macos))
      assert.equal(fs.statSync(path.join(macos, file)).mode & 0o777, 0o600);
  }

  const windows = path.join(root, 'windows');
  result = run(['stage', 'windows', windows]);
  assert.equal(result.status, 0, result.stdout + result.stderr);
  assert.deepEqual(fs.readdirSync(windows), ['tauri-updater.key']);
});

test('android needs the updater key and the release keystore, never Apple material', () => {
  const secrets = { ...values };
  for (const name of Object.keys(values))
    if (name.startsWith('APPLE_')) secrets[name] = '';
  assert.equal(run(['check', 'android', 'release'], secrets).status, 0);
  const missing = run(['check', 'android', 'release'], {
    ...secrets,
    ANDROID_KEYSTORE: '',
    TAURI_SIGNING_PRIVATE_KEY: ''
  });
  assert.equal(missing.status, 1);
  assert.match(
    missing.stdout,
    /::error title=Missing secret::ANDROID_KEYSTORE is not set for this run; its value is: base64 of keys\/android-release\.p12/
  );
  assert.match(missing.stderr, /2 required secret\(s\) missing/);
});

test('stage writes the Android keystore decoded, its password and alias beside the updater key', (t) => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-release-secrets-'));
  t.onTestFinished(() => fs.rmSync(root, { recursive: true, force: true }));
  const android = path.join(root, 'android');
  const result = run(['stage', 'android', android]);
  assert.equal(result.status, 0, result.stdout + result.stderr);
  assertNoValueLeak(result);
  assert.deepEqual(fs.readdirSync(android).sort(), [
    'android-key-alias',
    'android-keystore-password',
    'android-release.p12',
    'tauri-updater.key'
  ]);
  assert.deepEqual(
    fs.readFileSync(path.join(android, 'android-release.p12')),
    keystoreBytes
  );
  assert.equal(
    fs.readFileSync(path.join(android, 'android-keystore-password'), 'utf8'),
    values.ANDROID_KEYSTORE_PASSWORD
  );
  assert.equal(
    fs.readFileSync(path.join(android, 'android-key-alias'), 'utf8'),
    values.ANDROID_KEY_ALIAS
  );
  if (process.platform !== 'win32')
    for (const file of fs.readdirSync(android))
      assert.equal(fs.statSync(path.join(android, file)).mode & 0o777, 0o600);
});

test('stage refuses to write a partial directory', (t) => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-release-secrets-'));
  t.onTestFinished(() => fs.rmSync(root, { recursive: true, force: true }));
  const directory = path.join(root, 'macos');
  const result = run(['stage', 'macos', directory], {
    ...values,
    APPLE_API_ISSUER: ''
  });
  assert.equal(result.status, 1);
  assert.match(
    result.stdout,
    /Missing secret::APPLE_API_ISSUER is not set for this run; its value is: config\.toml \[signing\] APPLE_API_ISSUER/
  );
  assert.ok(!fs.existsSync(directory));
});

test('usage errors exit 2', () => {
  assert.equal(run([]).status, 2);
  assert.equal(run(['check', 'linux', 'release']).status, 2);
  assert.equal(run(['check', 'macos', 'ship']).status, 2);
  assert.equal(run(['stage', 'macos']).status, 2);
  assert.equal(run(['optional']).status, 2);
});
