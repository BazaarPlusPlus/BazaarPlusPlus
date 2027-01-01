import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { afterEach, expect, test, vi } from 'vite-plus/test';
import {
  preparePayload,
  payloadPaths,
  promotePayload,
  computePayloadInputs,
  verifyPayloadBuild,
  buildProduct,
  assertBuildOwner
} from './payload.ts';
import type { PreparePayloadOptions } from './payload.ts';
import type { TauriBuildPlatform } from '../release-platforms.ts';
import {
  parseManagedPayloadManifest,
  writeManagedPayloadZip
} from './managed-payload.ts';
import { preparePayloadZip, readZipEntries } from './payload-zip.ts';
import {
  readInventory,
  requiredPayloadPaths,
  synchronizePayloadProjection
} from './payload-inventory.ts';
import { PAYLOAD_BUILD_RECORD_SCHEMA_VERSION } from '../desktop/artifact-manifest.ts';
import type { CreatedArtifactManifest } from '../desktop/artifact-manifest.ts';
import { managedDirectoryDigest } from '../snapshots/game-assembly-snapshot.ts';
import { GAME_LIBS_LOCK_PATH, lockKeys } from '../snapshots/snapshot-lock.ts';

const WINDOWS_ONLINE_VERSION = '1.0.12600-windows-x64-0a1b2c3d';
const roots: string[] = [];
afterEach(() => {
  vi.unstubAllEnvs();
  for (const root of roots.splice(0))
    fs.rmSync(root, { recursive: true, force: true });
});
function write(file: string, bytes: string) {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, bytes);
}
function lockEntry(managedPath: string) {
  return {
    gameVersion: WINDOWS_ONLINE_VERSION,
    sha256: managedDirectoryDigest(managedPath),
    buildid: '25661999',
    steamBranch: 'public',
    capturedAt: '2026-10-01T00:00:00.000Z'
  };
}
function writeLock(
  { workspaceRoot }: { workspaceRoot: string },
  windowsOnline: ReturnType<typeof lockEntry>
) {
  write(
    path.join(workspaceRoot, GAME_LIBS_LOCK_PATH),
    `${JSON.stringify(
      {
        schemaVersion: 1,
        staleAfterDays: 30,
        entries: Object.fromEntries(
          lockKeys().map((key) => [
            key,
            key === 'windows-online' ? windowsOnline : null
          ])
        )
      },
      null,
      2
    )}\n`
  );
}
function fixture() {
  vi.stubEnv('BPP_OPTIONAL_MANAGED_DIR', undefined);
  vi.stubEnv('BPP_OPTIONAL_MANAGED_HOOK', undefined);
  const workspaceRoot = fs.mkdtempSync(
    path.join(os.tmpdir(), 'bpp-payload-flow-')
  );
  roots.push(workspaceRoot);
  const rootDir = path.join(workspaceRoot, 'bazaarplusplus-installer');
  const managedPath = path.join(workspaceRoot, 'game-managed');
  write(path.join(workspaceRoot, 'VERSION'), '5.5.0\n');
  write(
    path.join(workspaceRoot, 'release/payload.json'),
    JSON.stringify(readInventory())
  );
  synchronizePayloadProjection(workspaceRoot);
  write(
    path.join(workspaceRoot, 'bazaarplusplus-mod/src/Plugin.cs'),
    'class Plugin {}'
  );
  write(path.join(managedPath, 'Assembly-CSharp.dll'), 'game references');
  writeLock({ workspaceRoot }, lockEntry(managedPath));
  write(
    path.join(rootDir, 'src-tauri/history-database-compatibility.json'),
    JSON.stringify({
      formatVersion: 1,
      dataRootDirectoryName: 'BazaarPlusPlusV6',
      supportedUserVersions: [2]
    })
  );
  write(
    path.join(rootDir, 'scripts/release/native-recorder-input.lock.json'),
    '{"test":"native receipt"}'
  );
  stage(rootDir, 'windows', 'old');
  write(
    path.join(payloadPaths(rootDir, 'windows').archive, 'old.txt'),
    'old archive'
  );
  write(
    path.join(payloadPaths(rootDir, 'macos').source, 'untouched'),
    'other platform'
  );
  return {
    workspaceRoot,
    rootDir,
    managedPath,
    platform: 'windows' as const,
    resolveManaged: () => managedPath,
    ensureNative: () => {},
    verifyNative: () => {}
  };
}
function stage(
  rootDir: string,
  platform: TauriBuildPlatform,
  contents: string
) {
  const source = payloadPaths(rootDir, platform).source;
  for (const name of requiredPayloadPaths(platform)) {
    write(path.join(source, name), contents);
    if (name.includes('/Contents/MacOS/'))
      fs.chmodSync(path.join(source, name), 0o755);
  }
  write(
    path.join(source, 'BepInEx/plugins/BazaarPlusPlus.version'),
    '5.5.0.prod'
  );
  write(
    path.join(source, 'BepInEx/plugins/BazaarPlusPlus.history-database.json'),
    JSON.stringify({
      formatVersion: 1,
      dataRootDirectoryName: 'BazaarPlusPlusV6',
      historyDatabaseUserVersion: 2
    })
  );
}

function writeOptionalHook(workspaceRoot: string, body: string) {
  const hook = path.join(workspaceRoot, 'optional hook.ts');
  write(
    hook,
    `
    import fs from 'node:fs';
    import path from 'node:path';
    const [source, platform, version, output] = process.argv.slice(2);
    const dll = path.join(source, 'BepInEx/plugins/BazaarPlusPlus.dll');
    ${body}
  `
  );
  return hook;
}

test.each([
  ['macos', 'libBppAttest.dylib', 'BppAttest.dll'],
  ['windows', 'BppAttest.dll', 'libBppAttest.dylib']
] as const)(
  '%s stages only its optional managed plugin when supplied',
  (platform, name, other) => {
    const data = fixture();
    const sourceDir = payloadPaths(data.rootDir, platform).source;
    fs.rmSync(path.join(sourceDir, 'untouched'), { force: true });
    const directory = path.join(data.workspaceRoot, 'optional');
    const plugin = `BepInEx/plugins/${name}`;
    const bytes = `new:${platform}:5.5.0`;
    const build = (input: string | undefined) => {
      vi.stubEnv('BPP_OPTIONAL_MANAGED_DIR', input);
      preparePayload({
        ...data,
        platform,
        produce: ({ rootDir }) => stage(rootDir, platform, 'new')
      });
      const manifest = parseManagedPayloadManifest(
        fs.readFileSync(
          path.join(
            sourceDir,
            'BepInEx/plugins/BazaarPlusPlus.managed-manifest.txt'
          ),
          'utf8'
        )
      );
      const outputPath = path.join(data.workspaceRoot, 'managed.zip');
      writeManagedPayloadZip({
        sourceDir,
        platform,
        outputPath,
        sign: () => 'signature'
      });
      const entries = readZipEntries(fs.readFileSync(outputPath));
      expect(manifest.files.map((file) => file.path)).not.toContain(
        `BepInEx/plugins/${other}`
      );
      expect(entries.map((entry) => entry.name)).not.toContain(
        `files/BepInEx/plugins/${other}`
      );
      expect(
        fs.existsSync(path.join(sourceDir, 'BepInEx/plugins', other))
      ).toBe(false);
      return {
        digest: manifest.nonManagedPayloadDigest,
        record: manifest.files.find((file) => file.path === plugin),
        zipped: entries.find((entry) => entry.name === `files/${plugin}`)?.data
      };
    };

    const baseline = build(undefined);
    expect(fs.existsSync(path.join(sourceDir, plugin))).toBe(false);
    expect(baseline.record).toBeUndefined();
    expect(baseline.zipped).toBeUndefined();

    write(path.join(directory, name), bytes);
    write(path.join(directory, other), 'other platform');
    const supplied = build(directory);
    expect(fs.readFileSync(path.join(sourceDir, plugin), 'utf8')).toBe(bytes);
    expect(supplied.record).toEqual({
      path: plugin,
      size: Buffer.byteLength(bytes),
      sha256: crypto.createHash('sha256').update(bytes).digest('hex')
    });
    expect(supplied.zipped).toEqual(Buffer.from(bytes));
    expect(supplied.digest).toBe(baseline.digest);
    expect(build('')).toEqual(baseline);

    const invocation = path.join(data.workspaceRoot, 'invocation.txt');
    const hook = writeOptionalHook(
      data.workspaceRoot,
      `
      fs.writeFileSync(${JSON.stringify(invocation)}, output, { flag: 'wx' });
      const bytes = [fs.readFileSync(dll, 'utf8'), platform, version].join(':');
      fs.writeFileSync(path.join(output, '${name}'), bytes);
      fs.writeFileSync(path.join(output, '${other}'), 'other platform');
    `
    );
    vi.stubEnv('BPP_OPTIONAL_MANAGED_HOOK', ` ${hook} `);
    expect(build('  ')).toEqual(supplied);
    expect(fs.readFileSync(path.join(sourceDir, plugin), 'utf8')).toBe(bytes);
    const output = fs.readFileSync(invocation, 'utf8');
    expect(fs.existsSync(output)).toBe(false);
    expect(fs.existsSync(path.join(sourceDir, path.basename(output)))).toBe(
      false
    );
  }
);

test.each([
  [
    'conflicting inputs',
    'Set at most one of BPP_OPTIONAL_MANAGED_DIR and BPP_OPTIONAL_MANAGED_HOOK'
  ],
  ['relative path', 'absolute path'],
  ['missing file', 'existing file'],
  ['directory path', 'existing file']
])('rejects optional managed hook with %s', (scenario, message) => {
  const data = fixture();
  let hook = writeOptionalHook(
    data.workspaceRoot,
    "fs.writeFileSync(path.join(output, 'BppAttest.dll'), 'new')"
  );
  if (scenario === 'conflicting inputs')
    vi.stubEnv('BPP_OPTIONAL_MANAGED_DIR', data.workspaceRoot);
  if (scenario === 'relative path') hook = path.relative(process.cwd(), hook);
  if (scenario === 'missing file') fs.unlinkSync(hook);
  if (scenario === 'directory path') hook = data.workspaceRoot;
  vi.stubEnv('BPP_OPTIONAL_MANAGED_HOOK', hook);
  expect(() =>
    preparePayload({
      ...data,
      produce: ({ rootDir, platform }) => stage(rootDir, platform, 'new')
    })
  ).toThrow(message);
});

test.each([
  [
    'exits unsuccessfully',
    "fs.writeFileSync(path.join(output, 'BppAttest.dll'), 'partial'); process.exit(17);",
    /Command failed/
  ],
  [
    'changes staged files',
    "fs.writeFileSync(dll, 'bad'); fs.writeFileSync(path.join(output, 'BppAttest.dll'), 'new');",
    /changed staged files/
  ],
  [
    'produces only other files',
    "fs.writeFileSync(path.join(output, 'libBppAttest.dylib'), 'other');",
    /no matching optional managed files/
  ]
] as const)(
  'retains the previous Payload when the optional managed hook %s',
  (_, body, message) => {
    const data = fixture();
    vi.stubEnv(
      'BPP_OPTIONAL_MANAGED_HOOK',
      writeOptionalHook(data.workspaceRoot, body)
    );
    expect(() =>
      preparePayload({
        ...data,
        produce: ({ rootDir, platform }) => stage(rootDir, platform, 'new')
      })
    ).toThrow(message);
    const { source, archive } = payloadPaths(data.rootDir, data.platform);
    expect(
      fs.readFileSync(
        path.join(source, 'BepInEx/plugins/BazaarPlusPlus.dll'),
        'utf8'
      )
    ).toBe('old');
    expect(fs.readFileSync(path.join(archive, 'old.txt'), 'utf8')).toBe(
      'old archive'
    );
    expect(
      fs
        .readdirSync(path.join(data.rootDir, 'src-tauri/target'))
        .filter((name) => name.startsWith('payload-stage-'))
    ).toEqual([]);
  }
);

test('one preparation publishes a coherent Payload and does not touch another platform', () => {
  const data = fixture();
  const result = preparePayload({
    ...data,
    produce: ({ rootDir, platform }) => stage(rootDir, platform, 'new')
  });
  expect(result.productVersion).toBe('5.5.0');
  expect(
    fs.readFileSync(
      path.join(
        payloadPaths(data.rootDir, 'windows').source,
        'BepInEx/plugins/BazaarPlusPlus.dll'
      ),
      'utf8'
    )
  ).toBe('new');
  expect(
    fs.existsSync(
      path.join(payloadPaths(data.rootDir, 'windows').archive, 'BepInEx.zip')
    )
  ).toBe(true);
  expect(
    fs.readFileSync(
      path.join(payloadPaths(data.rootDir, 'macos').source, 'untouched'),
      'utf8'
    )
  ).toBe('other platform');
});

test.each(['producer', 'validation', 'changed-input', 'native-verification'])(
  'a %s failure retains the previous Payload',
  (failure) => {
    const data = fixture();
    expect(() =>
      preparePayload({
        ...data,
        produce: ({ rootDir, platform }) => {
          stage(rootDir, platform, 'partial');
          if (failure === 'producer') throw new Error('producer failed');
          if (failure === 'changed-input')
            write(
              path.join(data.workspaceRoot, 'bazaarplusplus-mod/src/Plugin.cs'),
              'changed'
            );
        },
        ...(failure === 'validation'
          ? {
              validate: () => {
                throw new Error('validation failed');
              }
            }
          : {}),
        ...(failure === 'native-verification'
          ? {
              verifyNative: () => {
                throw new Error('native invalid');
              }
            }
          : {})
      })
    ).toThrow();
    expect(
      fs.readFileSync(
        path.join(
          payloadPaths(data.rootDir, 'windows').source,
          'BepInEx/plugins/BazaarPlusPlus.dll'
        ),
        'utf8'
      )
    ).toBe('old');
    expect(
      fs.readFileSync(
        path.join(payloadPaths(data.rootDir, 'windows').archive, 'old.txt'),
        'utf8'
      )
    ).toBe('old archive');
  }
);

test('promotion restores all old destinations when a rename fails partway through', () => {
  const data = fixture();
  fs.mkdirSync(path.join(data.rootDir, 'src-tauri/target'), {
    recursive: true
  });
  const stageRoot = fs.mkdtempSync(
    path.join(data.rootDir, 'src-tauri/target/payload-stage-')
  );
  const stagedInstaller = path.join(stageRoot, 'installer');
  stage(stagedInstaller, 'windows', 'new');
  write(
    path.join(payloadPaths(stagedInstaller, 'windows').archive, 'new.txt'),
    'new archive'
  );
  write(
    path.join(
      stagedInstaller,
      'scripts/release/native-recorder-input.lock.json'
    ),
    'new lock'
  );
  let calls = 0;
  expect(() =>
    promotePayload({
      ...data,
      stageRoot,
      stagedInstaller,
      rename: (...args) => {
        if (++calls === 4) throw new Error('rename failed');
        fs.renameSync(...args);
      }
    })
  ).toThrow(/rename failed/);
  expect(
    fs.readFileSync(
      path.join(
        payloadPaths(data.rootDir, 'windows').source,
        'BepInEx/plugins/BazaarPlusPlus.dll'
      ),
      'utf8'
    )
  ).toBe('old');
  expect(
    fs.readFileSync(
      path.join(payloadPaths(data.rootDir, 'windows').archive, 'old.txt'),
      'utf8'
    )
  ).toBe('old archive');
  expect(fs.existsSync(payloadPaths(data.rootDir, 'windows').journal)).toBe(
    false
  );
});

test('caller properties cannot bypass the product or staging owner', () => {
  const data = fixture();
  for (const override of [
    '-p:BppVersion=1.0.0',
    '-p:BppDeployToGame=true',
    '-p:BPPInstallerSourcePath=/tmp',
    '--property:RemoteEmbeddedDataPrepared=true',
    '-p:BuildProjectReferences=false',
    '-p:SkipCompilerExecution=true',
    '-p:DirectoryBuildPropsPath=/tmp/a',
    '-p:DefineConstants=CUSTOM',
    '-p:ManagedPath=/tmp;SkipCompilerExecution=true'
  ]) {
    expect(() =>
      preparePayload({ ...data, produce: () => {}, msbuildArgs: [override] })
    ).toThrow(/Unsupported release build override/);
  }
});

test('a prepared Payload is sealed against same-version replacement and ZIP regeneration', () => {
  const data = fixture();
  preparePayload({
    ...data,
    produce: ({ rootDir, platform }) => stage(rootDir, platform, 'new')
  });
  expect(verifyPayloadBuild(data).schemaVersion).toBe(
    PAYLOAD_BUILD_RECORD_SCHEMA_VERSION
  );
  write(
    path.join(
      payloadPaths(data.rootDir, data.platform).source,
      'BepInEx/plugins/BazaarPlusPlus.dll'
    ),
    'substituted'
  );
  preparePayloadZip({ ...data, productVersion: '5.5.0' });
  expect(() => verifyPayloadBuild(data)).toThrow(/output changed/);
});

test('source changes invalidate a previously prepared Payload', () => {
  const data = fixture();
  preparePayload({
    ...data,
    produce: ({ rootDir, platform }) => stage(rootDir, platform, 'new')
  });
  write(
    path.join(data.workspaceRoot, 'bazaarplusplus-mod/src/Plugin.cs'),
    'changed'
  );
  expect(() => verifyPayloadBuild(data)).toThrow(/inputs changed/);
});

test('the product lock spans prepare, packaging and artifact recording', () => {
  const data = fixture();
  const options: PreparePayloadOptions = {
    ...data,
    produce: ({ rootDir, platform }) => stage(rootDir, platform, 'new')
  };
  let recorded = false;
  buildProduct({
    ...options,
    captureIdentity: () => ({ commit: 'a', dirty: false }),
    sign: () => 'signature',
    bundle: ({ token }) => {
      expect(() => assertBuildOwner(data.rootDir, token)).not.toThrow();
      expect(() => assertBuildOwner(data.rootDir, 'foreign')).toThrow();
      expect(() => preparePayload(options)).toThrow(/already running/);
      expect(() => buildProduct({ ...options, bundle: () => {} })).toThrow(
        /already running/
      );
    },
    // A stub receipt: the test checks only that the lock is still held.
    writeArtifact: () => {
      recorded = true;
      expect(() => preparePayload(options)).toThrow(/already running/);
      return {} as CreatedArtifactManifest;
    }
  });
  expect(recorded).toBe(true);
  expect(
    fs.existsSync(path.join(data.rootDir, 'src-tauri/target/payload.lock'))
  ).toBe(false);
});

test.each(['source', 'git', 'packaging'])(
  'a %s change or failure during packaging cannot produce a release receipt',
  (failure) => {
    const data = fixture();
    let generation = 0;
    let recorded = false;
    expect(() =>
      buildProduct({
        ...data,
        produce: ({ rootDir, platform }) => stage(rootDir, platform, 'new'),
        captureIdentity: () => ({ commit: String(generation), dirty: false }),
        bundle: () => {
          if (failure === 'source')
            write(
              path.join(data.workspaceRoot, 'bazaarplusplus-mod/src/Plugin.cs'),
              'changed'
            );
          if (failure === 'git') generation++;
          if (failure === 'packaging') throw new Error('packaging failed');
        },
        writeArtifact: () => {
          recorded = true;
          return {} as CreatedArtifactManifest;
        }
      })
    ).toThrow();
    expect(recorded).toBe(false);
    expect(
      fs.existsSync(path.join(data.rootDir, 'src-tauri/target/payload.lock'))
    ).toBe(false);
  }
);

test('an interrupted promotion is a packaging gate and is recovered before the next prepare', () => {
  const data = fixture();
  const stageRoot = path.join(
    data.rootDir,
    'src-tauri/target/payload-stage-interrupted'
  );
  fs.mkdirSync(stageRoot, { recursive: true });
  const paths = payloadPaths(data.rootDir, data.platform);
  const destinations = [
    paths.source,
    paths.archive,
    path.join(data.rootDir, 'scripts/release/native-recorder-input.lock.json')
  ];
  const replacements = destinations.map((destination, index) => ({
    destination,
    backup: path.join(stageRoot, `backup-${index}`),
    existed: true
  }));
  fs.renameSync(paths.source, replacements[0].backup);
  stage(data.rootDir, data.platform, 'interrupted');
  write(
    paths.journal,
    JSON.stringify({
      schemaVersion: 1,
      stageRoot,
      platform: data.platform,
      replacements
    })
  );
  expect(() => verifyPayloadBuild(data)).toThrow(/Interrupted/);
  expect(() =>
    preparePayload({
      ...data,
      produce: () => {
        throw new Error('stop after recovery');
      }
    })
  ).toThrow(/stop after recovery/);
  expect(
    fs.readFileSync(
      path.join(paths.source, 'BepInEx/plugins/BazaarPlusPlus.dll'),
      'utf8'
    )
  ).toBe('old');
  expect(fs.existsSync(paths.journal)).toBe(false);
});

test('shared release Git helper changes invalidate the Payload input digest', () => {
  const data = fixture();
  const before = computePayloadInputs(data).digest;
  const helper = path.join(
    data.workspaceRoot,
    'scripts/workspace/git-command.ts'
  );
  write(helper, '// shared Git runner');
  const added = computePayloadInputs(data).digest;
  expect(added).not.toBe(before);
  write(helper, '// changed Git runner');
  expect(computePayloadInputs(data).digest).not.toBe(added);
});

test('the build record names the lock entry the Managed directory hashes to', () => {
  const data = fixture();
  const record = preparePayload({
    ...data,
    produce: ({ rootDir, platform }) => stage(rootDir, platform, 'new')
  });
  expect(record.schemaVersion).toBe(PAYLOAD_BUILD_RECORD_SCHEMA_VERSION);
  expect(record.lockEntry).toEqual({
    key: 'windows-online',
    platform: 'windows',
    channel: 'online',
    gameVersion: WINDOWS_ONLINE_VERSION,
    sha256: managedDirectoryDigest(data.managedPath),
    buildid: '25661999'
  });
  expect(verifyPayloadBuild(data).lockEntry).toEqual(record.lockEntry);
  writeLock(data, { ...lockEntry(data.managedPath), buildid: '25662000' });
  expect(() => verifyPayloadBuild(data)).toThrow(/inputs changed/);
});

test('a Managed directory no lock entry records refuses preparation and keeps the previous Payload', () => {
  const data = fixture();
  write(
    path.join(data.managedPath, 'Assembly-CSharp.dll'),
    'the game updated after the lock was captured'
  );
  let produced = false;
  expect(() =>
    preparePayload({
      ...data,
      produce: () => {
        produced = true;
      }
    })
  ).toThrow(
    /no Snapshot Lock entry records; locked entries: windows-online 1\.0\.12600-windows-x64-0a1b2c3d/
  );
  expect(produced).toBe(false);
  expect(
    fs.readFileSync(
      path.join(
        payloadPaths(data.rootDir, 'windows').source,
        'BepInEx/plugins/BazaarPlusPlus.dll'
      ),
      'utf8'
    )
  ).toBe('old');
  expect(fs.existsSync(payloadPaths(data.rootDir, 'windows').journal)).toBe(
    false
  );
  expect(
    fs
      .readdirSync(path.join(data.rootDir, 'src-tauri/target'))
      .filter((name) => name.startsWith('payload-stage-'))
  ).toEqual([]);
});
