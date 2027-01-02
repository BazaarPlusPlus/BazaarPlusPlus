import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { expect, test } from 'vite-plus/test';
import {
  assertShippedPayloadPaths,
  platformInventory,
  readInventory,
  requiredPayloadPaths,
  synchronizePayloadProjection,
  validateInventory
} from './payload-inventory.ts';
import type {
  PayloadHost,
  PayloadOwnership,
  PayloadProducer
} from './payload-inventory.ts';
import { readProductVersion, WORKSPACE_ROOT } from '../product.ts';
import type { BuildPlatform } from '../release-platforms.ts';

interface MsbuildEvaluation {
  Properties: { BppPayloadPlatform: string };
  Items: { BppPayloadFile: { PayloadPath: string }[] };
}

test('inventory distinguishes shipped, runtime, retired, platform and directory ownership', () => {
  expect(() =>
    assertShippedPayloadPaths(
      [
        'BepInEx/core/BepInEx.dll',
        'TheBazaar.app/Contents/Plugins/GfxPluginBppReplayVideoToolbox.bundle/Contents/MacOS/GfxPluginBppReplayVideoToolbox'
      ],
      'macos'
    )
  ).not.toThrow();
  for (const file of [
    'BepInEx/config/BazaarPlusPlus.cfg',
    'BepInEx/plugins/ffmpeg',
    'BepInEx/plugins/Unknown.dll',
    'TheBazaar.app/Contents/Plugins/GfxPluginBppReplayVideoToolbox.bundle-foreign/file'
  ]) {
    expect(() => assertShippedPayloadPaths([file], 'macos')).toThrow(
      /Undeclared or forbidden/
    );
  }
  expect(() =>
    assertShippedPayloadPaths(
      ['BepInEx/plugins/libBppMacAudio.dylib'],
      'windows'
    )
  ).toThrow();
});

test('each platform installs only its own host entries', () => {
  const hosts = (platform: BuildPlatform) =>
    new Set(platformInventory(platform).map((entry) => entry.host));
  expect(hosts('macos')).toEqual(new Set(['bepinex']));
  expect(hosts('windows')).toEqual(new Set(['bepinex']));
  expect(hosts('android')).toEqual(new Set(['melonloader']));
  expect(() =>
    assertShippedPayloadPaths(
      [
        'MelonLoader/Mods/BazaarPlusPlus.Android.dll',
        'MelonLoader/UserLibs/MessagePack.dll',
        'lib/arm64-v8a/libe_sqlite3.so',
        'assets/lemon-runtime.zip.xz'
      ],
      'android'
    )
  ).not.toThrow();
  for (const [file, platform] of [
    ['BepInEx/plugins/BazaarPlusPlus.dll', 'android'],
    ['MelonLoader/Mods/BazaarPlusPlus.Android.dll', 'macos'],
    ['MelonLoader/UserData/BazaarPlusPlus.cfg', 'android'],
    ['MelonLoader/Latest.log', 'android']
  ] as const)
    expect(() => assertShippedPayloadPaths([file], platform)).toThrow(
      /Undeclared or forbidden/
    );
  expect(requiredPayloadPaths('android')).toContain(
    'MelonLoader/Mods/BazaarPlusPlus.history-database.json'
  );
});

test.each([
  '/absolute',
  '../outside',
  'BepInEx/../other',
  'C:\\game',
  'BepInEx',
  'BazaarPlusPlusV7',
  'BazaarPlusPlusV6'
])('inventory rejects unsafe ownership %s', (name) => {
  expect(() =>
    validateInventory({
      schemaVersion: 1,
      files: [
        {
          path: name,
          host: 'bepinex',
          ownership: 'private',
          producer: 'managed',
          kind: 'directory'
        }
      ]
    })
  ).toThrow();
});

test.each([
  'BazaarPlusPlusV7/data',
  'BazaarPlusPlusV6/data',
  'BazaarPlusPlusV4/data',
  'BundleOutbox/queue',
  'Foreign/data'
])(
  'user data and unrelated roots cannot become installer-owned: %s',
  (name) => {
    expect(() =>
      validateInventory({
        schemaVersion: 1,
        files: [
          {
            path: name,
            host: 'bepinex',
            ownership: 'private',
            producer: 'managed'
          }
        ]
      })
    ).toThrow(/approved install roots/);
  }
);

test.each<[string, PayloadHost, string, PayloadOwnership, PayloadProducer]>([
  [
    'a BepInEx path on the MelonLoader host',
    'melonloader',
    'BepInEx/plugins/A.dll',
    'private',
    'managed'
  ],
  [
    'a MelonLoader path on the BepInEx host',
    'bepinex',
    'MelonLoader/Mods/A.dll',
    'private',
    'managed'
  ],
  [
    'an APK path the mod build claims',
    'melonloader',
    'lib/arm64-v8a/libe_sqlite3.so',
    'dependency',
    'managed'
  ],
  [
    'an Android App file outside the APK',
    'melonloader',
    'MelonLoader/Mods/A.dll',
    'private',
    'android-app'
  ],
  [
    'an Android App file on the BepInEx host',
    'bepinex',
    'BepInEx/plugins/A.dll',
    'private',
    'android-app'
  ],
  [
    'a Launch Record the mod build claims',
    'melonloader',
    'MelonLoader/UserData/BazaarPlusPlus.launch.json',
    'private',
    'managed'
  ],
  [
    'a shared Launch Record',
    'melonloader',
    'MelonLoader/UserData/BazaarPlusPlus.launch.json',
    'dependency',
    'android-app'
  ],
  [
    'a foreign MelonLoader user data file',
    'melonloader',
    'MelonLoader/UserData/Other.cfg',
    'private',
    'runtime'
  ],
  [
    'an APK library BPP does not own outright',
    'melonloader',
    'lib/arm64-v8a/libil2cpp.so',
    'private',
    'android-app'
  ]
])(
  '%s is outside the approved install roots',
  (_, host, name, ownership, producer) => {
    expect(() =>
      validateInventory({
        schemaVersion: 1,
        files: [{ path: name, host, ownership, producer }]
      })
    ).toThrow(/approved install roots/);
  }
);

test('optional Android libraries still need an approved install path', () => {
  const inventory = structuredClone(readInventory());
  const library = inventory.files.find(
    (entry) => entry.path === 'lib/arm64-v8a/libBppAttest.so'
  )!;
  library.path = 'lib/arm64-v8a/libil2cpp.so';
  expect(() => validateInventory(inventory)).toThrow(/approved install roots/);
});

test.each([
  ['an unknown host', { host: 'mono' }],
  ['a missing host', { host: undefined }],
  ['a platform of another host', { platforms: ['android'] }],
  ['another schema version', null]
])('inventory rejects %s', (_, change) => {
  const inventory = structuredClone(readInventory());
  if (change) Object.assign(inventory.files[0], change);
  // A schema version the type rules out, as a foreign file could carry.
  else (inventory as { schemaVersion: number }).schemaVersion = 2;
  expect(() => validateInventory(inventory)).toThrow();
});

test.each<[string, string[], BuildPlatform]>([
  ['the BepInEx host by default', [], 'macos'],
  [
    'the MelonLoader host for Android',
    ['-p:BppPayloadHost=melonloader'],
    'android'
  ]
])(
  'MSBuild collects %s from the generated projection',
  (_, properties, platform) => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-payload-host-'));
    try {
      const gate = path.join(root, 'Gate.proj');
      fs.writeFileSync(
        gate,
        `<Project><PropertyGroup><TargetDir>${xml(root)}/</TargetDir><HistoryDatabaseContractFile>history.json</HistoryDatabaseContractFile><FixedMacSqliteNativeFile>mac.dylib</FixedMacSqliteNativeFile><FixedWindowsSqliteNativeFile>win.dll</FixedWindowsSqliteNativeFile><IsMacHost>true</IsMacHost></PropertyGroup><Import Project="${xml(path.join(WORKSPACE_ROOT, 'release/generated/Payload.targets'))}" /></Project>`
      );
      const evaluated = JSON.parse(
        execFileSync(
          'dotnet',
          [
            'msbuild',
            gate,
            '-t:CollectPayloadFiles',
            '-getItem:BppPayloadFile',
            '-getProperty:BppPayloadPlatform',
            '-nologo',
            ...properties
          ],
          { encoding: 'utf8', stdio: 'pipe' }
        )
      ) as MsbuildEvaluation;
      expect(evaluated.Properties.BppPayloadPlatform).toBe(platform);
      const collected = evaluated.Items.BppPayloadFile.map(
        (item) => item.PayloadPath
      ).sort();
      const expected = platformInventory(platform)
        .filter(
          (entry) =>
            !entry.optional &&
            [
              'managed',
              'history-contract',
              'sqlite-macos',
              'sqlite-windows'
            ].includes(entry.producer)
        )
        .map((entry) => entry.path)
        .sort();
      expect(collected).toEqual(expected);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  },
  30000
);

test.each([
  ['BazaarPlusPlus', 'netstandard2.1', 'macos'],
  ['BazaarPlusPlus.Android', 'net10.0', 'android']
])(
  '%s collects the Updater from the staged artifacts directory',
  (project, framework, platform) => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-updater-'));
    try {
      const evaluated = JSON.parse(
        execFileSync(
          'dotnet',
          [
            'msbuild',
            `src/${project}/${project}.csproj`,
            '-p:Configuration=Release',
            `-p:BppReleasePlatform=${platform}`,
            `-p:ArtifactsPath=${root}`,
            '-t:CollectPayloadFiles',
            '-getProperty:BppUpdaterFile',
            '-getItem:BppPayloadFile'
          ],
          {
            cwd: path.join(WORKSPACE_ROOT, 'bazaarplusplus-mod'),
            encoding: 'utf8'
          }
        )
      );
      const expected = path.join(
        root,
        'bin',
        'BazaarPlusPlus.Updater',
        `release_${framework}`,
        'BazaarPlusPlus.Updater.dll'
      );
      expect(evaluated.Properties.BppUpdaterFile).toBe(expected);
      expect(evaluated.Items.BppPayloadFile).toContainEqual(
        expect.objectContaining({ Identity: expected })
      );
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  },
  30000
);

test('directory and descendant ownership cannot overlap', () => {
  const inventory = structuredClone(readInventory());
  inventory.files.push({
    path: 'BepInEx/core/Foreign.dll',
    host: 'bepinex',
    ownership: 'private',
    producer: 'managed'
  });
  expect(() => validateInventory(inventory)).toThrow(/Overlapping/);
});

test('MSBuild evaluates the same product version as the release coordinator', () => {
  const version = execFileSync(
    'dotnet',
    [
      'msbuild',
      'src/BazaarPlusPlus/BazaarPlusPlus.csproj',
      '-getProperty:BppVersion'
    ],
    { cwd: path.join(WORKSPACE_ROOT, 'bazaarplusplus-mod'), encoding: 'utf8' }
  ).trim();
  expect(version).toBe(readProductVersion());
}, 30000);

test('every published product assembly is declared in the shared inventory', () => {
  const assemblies = (host: PayloadHost) =>
    readInventory()
      .files.filter((entry) => entry.assembly && entry.host === host)
      .map((entry) => path.posix.basename(entry.path, '.dll'))
      .sort();
  const projects = fs
    .readdirSync(path.join(WORKSPACE_ROOT, 'bazaarplusplus-mod/src'), {
      withFileTypes: true
    })
    .filter(
      (entry) =>
        entry.isDirectory() &&
        fs.existsSync(
          path.join(
            WORKSPACE_ROOT,
            'bazaarplusplus-mod/src',
            entry.name,
            `${entry.name}.csproj`
          )
        )
    )
    .map((entry) => entry.name)
    .sort();
  // The Updater has its own version, so it must be declared by its producer.
  const updaters = readInventory()
    .files.filter((entry) => entry.producer === 'updater')
    .map((entry) => path.posix.basename(entry.path, '.dll'));
  const declared = new Set([
    ...assemblies('bepinex'),
    ...assemblies('melonloader'),
    ...updaters
  ]);
  expect(projects.filter((project) => !declared.has(project))).toEqual([]);
  expect(
    assemblies('bepinex').filter((name) => !projects.includes(name))
  ).toEqual([]);
  expect(
    assemblies('melonloader').filter((name) => !projects.includes(name))
  ).toEqual([]);
});

const xml = (value: string) =>
  value.replaceAll('&', '&amp;').replaceAll('"', '&quot;');

test('the assembly gate reads compiled metadata and rejects a mixed-version Payload', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-assembly-gate-'));
  const version = readProductVersion();
  try {
    const project = path.join(root, 'Probe.csproj');
    fs.writeFileSync(
      project,
      '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Probe</AssemblyName></PropertyGroup></Project>'
    );
    const compile = (value: string) =>
      execFileSync(
        'dotnet',
        ['build', project, `-p:Version=${value}`, '--nologo', '-v:q'],
        { stdio: 'pipe' }
      );
    compile(version);
    const source = path.join(root, 'bin/Debug/net10.0/Probe.dll');
    const staged = path.join(root, 'payload');
    fs.mkdirSync(staged);
    const assemblies = readInventory().files.filter((entry) => entry.assembly);
    for (const entry of assemblies)
      fs.copyFileSync(
        source,
        path.join(staged, path.posix.basename(entry.path))
      );
    const gate = path.join(root, 'Gate.proj');
    fs.writeFileSync(
      gate,
      `<Project><PropertyGroup><BppVersion>${version}</BppVersion><TargetDir>${xml(staged)}/</TargetDir></PropertyGroup><Import Project="${xml(path.join(WORKSPACE_ROOT, 'release/generated/Payload.targets'))}" /></Project>`
    );
    const check = () => {
      try {
        return execFileSync(
          'dotnet',
          ['msbuild', gate, '-t:ValidatePayloadAssemblyVersions', '-nologo'],
          { encoding: 'utf8', stdio: 'pipe' }
        );
      } catch (error) {
        const failure = error as Error & { stdout?: string };
        throw new Error(failure.stdout || failure.message, { cause: error });
      }
    };
    expect(check).not.toThrow();
    compile('0.0.1');
    fs.copyFileSync(
      source,
      path.join(staged, path.posix.basename(assemblies[0].path))
    );
    expect(check).toThrow(/expected/);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
}, 60000);

test('integrity projection rejects an edited entry and sync restores it', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-integrity-'));
  try {
    fs.mkdirSync(path.join(root, 'release'));
    fs.copyFileSync(
      path.join(WORKSPACE_ROOT, 'release/payload.json'),
      path.join(root, 'release/payload.json')
    );
    synchronizePayloadProjection(root);
    const file = path.join(root, 'release/generated/IntegrityAllowlists.g.cs');
    const original = fs.readFileSync(file, 'utf8');
    expect(original).toContain('"BazaarPlusPlus.Android.dll"');
    fs.writeFileSync(
      file,
      original.replace('"BazaarPlusPlus.Android.dll"', '"Unexpected.dll"')
    );
    expect(() => synchronizePayloadProjection(root, { check: true })).toThrow(
      /IntegrityAllowlists\.g\.cs is stale/
    );
    synchronizePayloadProjection(root);
    expect(fs.readFileSync(file, 'utf8')).toBe(original);
    synchronizePayloadProjection(root, { check: true });
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
