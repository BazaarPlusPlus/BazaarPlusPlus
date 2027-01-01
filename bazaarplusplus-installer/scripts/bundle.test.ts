import { expect, test } from 'vite-plus/test';
import { createHash } from 'node:crypto';
import { readZipEntries } from '../../release/payload/payload-zip.ts';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {
  assertAdHocReplayRecorderInput,
  assertPinnedBunVersion,
  buildProd,
  cliMain,
  ensureRequiredRustTargets,
  installDependencies,
  loadMacosDeveloperIdEnv,
  loadUpdaterSigningEnv,
  prepareSignedMacosResourceZip,
  runReleasePrechecks
} from './bundle.ts';

function withTempDir(
  files: Record<string, string> | ((dir: string) => Record<string, string>),
  fn: (dir: string) => void
): void {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-bundle-test-'));
  try {
    const resolved = typeof files === 'function' ? files(dir) : files;
    for (const [name, content] of Object.entries(resolved)) {
      const target = path.join(dir, name);
      fs.mkdirSync(path.dirname(target), { recursive: true });
      fs.writeFileSync(target, content);
    }
    fn(dir);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
}

test('macOS production build stops at the first resource-signing failure', () => {
  const events: string[] = [];
  expect(() =>
    buildProd('macos', {
      env: {},
      log: () => {},
      assertFileExists: () => {},
      run: (_cmd, args) => {
        events.push(`run:${args.join(' ')}`);
      },
      prepareSignedMacosZip: () => {
        events.push('resource-signing:start');
        throw new Error('codesign failed');
      },
      prepareSignedMacosBinary: () => {
        events.push('trampoline-signing:started');
      }
    })
  ).toThrow('codesign failed');

  expect(events).toContain('resource-signing:start');
  expect(events).not.toContain('trampoline-signing:started');
  expect(events.some((entry) => entry.includes('tauri bundle'))).toBe(false);
});

test('macOS production build requires the arm64 Rust target', () => {
  expect(() =>
    ensureRequiredRustTargets('macos', {
      env: {},
      capture: () => 'x86_64-apple-darwin\n'
    })
  ).toThrow(
    /Missing Rust target: aarch64-apple-darwin[\s\S]*rustup target add aarch64-apple-darwin/
  );

  expect(() =>
    ensureRequiredRustTargets('macos', {
      env: {},
      capture: () => 'x86_64-apple-darwin\naarch64-apple-darwin\n'
    })
  ).not.toThrow();
});

test('dependency install fails clearly instead of updating an absent lockfile', () => {
  withTempDir({}, (dir) => {
    const nested = path.join(dir, 'installer');
    fs.mkdirSync(nested, { recursive: true });
    expect(() =>
      installDependencies({
        installerRoot: nested,
        env: {},
        log: () => {},
        run: () => {
          throw new Error('should not invoke bun install');
        }
      })
    ).toThrow(/bun\.lock is required/);
  });
});

test('macOS release rejects a replay recorder plugin signed by a local Developer ID', () => {
  withTempDir({}, (dir) => {
    const bundle = path.join(dir, 'GfxPluginBppReplayVideoToolbox.bundle');
    fs.mkdirSync(path.join(bundle, 'Contents'), { recursive: true });
    expect(() =>
      assertAdHocReplayRecorderInput(bundle, {
        env: {},
        run: () => {},
        capture: () => 'Signature size=8995\nTeamIdentifier=WRONGTEAM1\n'
      })
    ).toThrow(
      'Replay recorder plugin input must be ad-hoc signed with no TeamIdentifier.'
    );
  });
});

test('macOS Developer ID env loads from BPP_SIGNING_SECRETS_DIR files', () => {
  withTempDir(
    (dir) => ({
      'apple-api-issuer': 'issuer-from-file\n',
      'apple-api-key': 'KEYFROMFILE\n',
      'apple-api-key-path': `${path.join(dir, 'AuthKey_KEYFROMFILE.p8')}\n`,
      'apple-signing-identity':
        'Developer ID Application: Example Builder (TEAMID1234)\n',
      'AuthKey_KEYFROMFILE.p8': 'private key'
    }),
    (dir) => {
      const env: NodeJS.ProcessEnv = { BPP_SIGNING_SECRETS_DIR: dir };
      const logs: string[] = [];
      loadMacosDeveloperIdEnv({ env, log: (line) => logs.push(line) });

      expect(logs).toContain(
        '==> Loading APPLE_SIGNING_IDENTITY from BPP_SIGNING_SECRETS_DIR'
      );
      expect(logs).toContain(
        '==> Loading APPLE_API_ISSUER from BPP_SIGNING_SECRETS_DIR'
      );
      expect(logs).toContain(
        '==> Loading APPLE_API_KEY from BPP_SIGNING_SECRETS_DIR'
      );
      expect(logs).toContain(
        '==> Loading APPLE_API_KEY_PATH from BPP_SIGNING_SECRETS_DIR'
      );
      expect(env.APPLE_API_ISSUER).toBe('issuer-from-file');
      expect(env.APPLE_API_KEY).toBe('KEYFROMFILE');
      expect(env.APPLE_API_KEY_PATH).toBe(
        path.join(dir, 'AuthKey_KEYFROMFILE.p8')
      );
      expect(env.APPLE_SIGNING_IDENTITY).toBe(
        'Developer ID Application: Example Builder (TEAMID1234)'
      );
    }
  );
});

test('macOS Developer ID env detects identity and infers API key path', () => {
  withTempDir(
    {
      'apple-api-issuer': 'issuer-from-file\n',
      'apple-api-key': 'AUTOKEY\n',
      'AuthKey_AUTOKEY.p8': 'private key'
    },
    (dir) => {
      const env: NodeJS.ProcessEnv = { BPP_SIGNING_SECRETS_DIR: dir };
      const logs: string[] = [];
      loadMacosDeveloperIdEnv({
        env,
        log: (line) => logs.push(line),
        capture: () =>
          [
            '  1) ABC "Apple Development: dev@example.com (TEAMID1234)"',
            '  2) DEF "Developer ID Application: Example Builder (TEAMID1234)"'
          ].join('\n')
      });

      expect(logs).toContain(
        '==> Auto-detected APPLE_SIGNING_IDENTITY from keychain'
      );
      expect(logs).toContain(
        '==> Inferring APPLE_API_KEY_PATH from BPP_SIGNING_SECRETS_DIR'
      );
      expect(env.APPLE_API_KEY_PATH).toBe(path.join(dir, 'AuthKey_AUTOKEY.p8'));
      expect(env.APPLE_SIGNING_IDENTITY).toBe(
        'Developer ID Application: Example Builder (TEAMID1234)'
      );
    }
  );
});

test('release prechecks require the product build lock before verification', () => {
  const order: string[] = [];
  runReleasePrechecks('windows', {
    env: {},
    log: () => {},
    assertOwner: () => {
      order.push('assert-build-owner');
    },
    run: (command, args) => {
      order.push(`${command} ${args.join(' ')}`);
    }
  });
  expect(order).toEqual([
    'assert-build-owner',
    'bun run verify --release-platform windows'
  ]);
});

test('updater signing env requires the key and defaults the password to empty string', () => {
  withTempDir({ 'tauri-updater.key': 'updater-key\n\n' }, (dir) => {
    const env: NodeJS.ProcessEnv = { BPP_SIGNING_SECRETS_DIR: dir };
    const logs: string[] = [];
    loadUpdaterSigningEnv({ env, log: (line) => logs.push(line) });

    expect(logs).toContain(
      '==> Loading TAURI_SIGNING_PRIVATE_KEY from BPP_SIGNING_SECRETS_DIR'
    );
    expect(env.TAURI_SIGNING_PRIVATE_KEY).toBe('updater-key');
    expect(env.TAURI_SIGNING_PRIVATE_KEY_PASSWORD).toBe('');
  });

  withTempDir({}, (dir) => {
    expect(() =>
      loadUpdaterSigningEnv({
        env: { BPP_SIGNING_SECRETS_DIR: dir },
        log: () => {}
      })
    ).toThrow(/Missing TAURI_SIGNING_PRIVATE_KEY/);
  });
});

test('assertPinnedBunVersion enforces package.json engines.bun', () => {
  withTempDir({ 'package.json': '{"engines":{"bun":"1.4.4"}}' }, (dir) => {
    expect(() => assertPinnedBunVersion(dir, '1.4.4')).not.toThrow();
    expect(() => assertPinnedBunVersion(dir, '1.4.3')).toThrow(
      'Bun 1.4.3 is unsupported; package.json requires 1.4.4'
    );
  });
});

test('bundle.ts refuses to run outside the product build lock or with extra arguments', () => {
  const errors: string[] = [];
  expect(cliMain([], { env: {}, errorLog: (line) => errors.push(line) })).toBe(
    1
  );
  expect(errors.at(-1)).toContain('just release::build <platform>');

  expect(
    cliMain(['--extra'], {
      env: { BPP_RELEASE_LOCK_TOKEN: 'tok' },
      errorLog: (line) => errors.push(line)
    })
  ).toBe(2);
  expect(errors.at(-1)).toContain('takes no arguments');
});

const sealed = 'BepInEx/core/sealed.dylib';
const loose = 'BepInEx/core/loose.dylib';
const metadata = 'BepInEx/plugins/BazaarPlusPlus.version';
const sealedDigest =
  '7a83c704ba44489e5182a6e55892711e24dec97dc0f234c2993a7bf8714007d9';
const sealedRow = `file ${sealedDigest} 14 ${sealed}`;
const resourceManifest = `bpp-managed-payload-manifest 1
version 1.2.3
platform macos
history-database-user-version 7
non-managed-payload-digest ${'a'.repeat(64)}
${sealedRow}
file 45447b7afbd5e544f7d0f1df0fccd26014d9850130abd3f020b89ff96b82079f 8 ${metadata}
`;

function signFixture(
  dir: string,
  options: {
    manifest?: string;
    invalidSignature?: boolean;
    team?: string;
    flags?: string;
    onSign?: (file: string) => void;
  } = {}
) {
  const zip = path.join(dir, 'BepInEx.zip');
  fs.writeFileSync(zip, 'original');
  const calls: string[][] = [];
  let root = '';
  prepareSignedMacosResourceZip(zip, {
    env: { APPLE_SIGNING_IDENTITY: 'Developer ID Application: Fixture' },
    log: () => {},
    commandExists: () => true,
    run(command, args) {
      if (command === 'ditto') {
        root = args[3];
        for (const [rel, content] of Object.entries({
          [sealed]: 'sealed-content',
          [loose]: 'unsigned',
          [metadata]: 'metadata',
          'BepInEx/plugins/BazaarPlusPlus.managed-manifest.txt':
            options.manifest ?? resourceManifest
        })) {
          const file = path.join(root, rel);
          fs.mkdirSync(path.dirname(file), { recursive: true });
          fs.writeFileSync(file, content);
        }
        return;
      }
      const file = args.at(-1)!;
      const rel = path.relative(root, file).split(path.sep).join('/');
      calls.push([command, ...args.slice(0, -1), rel]);
      if (args[0] === '--force') {
        fs.writeFileSync(file, 'signed');
        options.onSign?.(path.join(root, metadata));
      }
      if (rel === sealed && options.invalidSignature)
        throw new Error('invalid signature');
    },
    capture(command, args) {
      if (command === 'file')
        return args[0].endsWith('.dylib') ? 'Mach-O' : 'text';
      if (args[1].endsWith('.bundle'))
        return 'Signature=adhoc\nTeamIdentifier=not set';
      expect([command, args[0], args[1]]).toEqual([
        'codesign',
        '-dvvv',
        path.join(root, sealed)
      ]);
      return `CodeDirectory v=20500 size=271 flags=${options.flags ?? '0x10000(runtime)'} hashes=3+7 location=embedded
Authority=Developer ID Application: Fixture
TeamIdentifier=${options.team ?? '9Z44S3N293'}`;
    }
  });
  return { calls, entries: readZipEntries(fs.readFileSync(zip)) };
}

test('verifies a manifest-sealed Mach-O payload binary and signs only loose unsealed code', () => {
  withTempDir({}, (dir) => {
    const { calls, entries } = signFixture(dir);
    expect(calls.filter((call) => call.at(-1) === sealed)).toEqual([
      ['codesign', '--verify', '--strict', '--verbose=2', sealed]
    ]);
    expect(calls.filter((call) => call.includes('--force'))).toEqual([
      [
        'codesign',
        '--force',
        '--options',
        'runtime',
        '--timestamp',
        '--sign',
        'Developer ID Application: Fixture',
        loose
      ]
    ]);
    const bytes = entries.find((entry) => entry.name === sealed)!.data;
    expect(bytes).toEqual(Buffer.from('sealed-content'));
    expect(createHash('sha256').update(bytes).digest('hex')).toBe(sealedDigest);
    expect(entries.find((entry) => entry.name === loose)?.data.toString()).toBe(
      'signed'
    );
  });
});

test.each([
  [{ invalidSignature: true }, 'invalid signature'],
  [{ team: 'OTHERTEAM1' }, 'TeamIdentifier'],
  [{ flags: '0x0(none)' }, 'hardened runtime']
] as const)('rejects invalid sealed code %j', (options, reason) => {
  withTempDir({}, (dir) => {
    expect(() => signFixture(dir, options)).toThrow(
      new RegExp(`${sealed}.*${reason}`)
    );
  });
});

test.each([
  ['SHA-256 mismatch', (file: string) => fs.writeFileSync(file, 'changed!')],
  ['size mismatch', (file: string) => fs.appendFileSync(file, '!')],
  ['Missing managed manifest file', (file: string) => fs.unlinkSync(file)]
] as const)(
  'checks every managed file after signing for %s',
  (reason, onSign) => {
    withTempDir({}, (dir) => {
      expect(() => signFixture(dir, { onSign })).toThrow(
        `${reason}: ${metadata}`
      );
      expect(fs.readFileSync(path.join(dir, 'BepInEx.zip'), 'utf8')).toBe(
        'original'
      );
    });
  }
);

test.each([
  ['file broken', 'Invalid Managed Payload Manifest line'],
  [sealedRow, 'Duplicate managed manifest path']
])('rejects invalid managed manifest row %s', (row, reason) => {
  withTempDir({}, (dir) => {
    expect(() =>
      signFixture(dir, { manifest: resourceManifest + row + '\n' })
    ).toThrow(reason);
  });
});
