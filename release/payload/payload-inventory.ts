import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { WORKSPACE_ROOT } from '../product.ts';
// release-platforms.ts imports this module, so the platform table is read
// when a function runs, never while the module graph is still initializing.
import { RELEASE_PLATFORMS } from '../release-platforms.ts';
import type { BuildPlatform } from '../release-platforms.ts';

export type PayloadHost = 'bepinex' | 'melonloader';
export type PayloadProducer =
  | 'managed'
  | 'history-contract'
  | 'managed-manifest'
  | 'updater'
  | 'sqlite-macos'
  | 'sqlite-windows'
  | 'native'
  | 'bootstrap'
  | 'runtime'
  | 'retired'
  | 'android-app';
export type PayloadOwnership = 'private' | 'dependency' | 'bootstrap';
export type PayloadEntryKind = 'file' | 'directory';

export interface PayloadInventoryEntry {
  path: string;
  host: PayloadHost;
  ownership: PayloadOwnership;
  producer: PayloadProducer;
  kind?: PayloadEntryKind;
  platforms?: BuildPlatform[];
  requiredEntries?: string[];
  optional?: boolean;
  assembly?: boolean;
}

export interface PayloadInventory {
  schemaVersion: 1;
  files: PayloadInventoryEntry[];
}

export interface SynchronizePayloadProjectionOptions {
  check?: boolean;
}

interface PayloadHostRoots {
  rootFiles: Set<string>;
  allowedOwnership(entry: PayloadInventoryEntry): boolean;
}

const producers = new Set([
  'managed',
  'history-contract',
  'managed-manifest',
  'updater',
  'sqlite-macos',
  'sqlite-windows',
  'native',
  'bootstrap',
  'runtime',
  'retired',
  'android-app'
]);
const ownerships = new Set(['private', 'dependency', 'bootstrap']);

// MelonLoader install paths are relative to the Android App's external files directory.
// The android-app entries are relative to the APK root.
const hostRoots: Record<PayloadHost, PayloadHostRoots> = {
  bepinex: (() => {
    const rootFiles = new Set([
      'winhttp.dll',
      'doorstop_config.ini',
      'libdoorstop.dylib'
    ]);
    const bootstrapPaths = new Set([
      'BepInEx/core',
      'BepInEx/cache',
      'BepInEx/config/BepInEx.cfg',
      'BepInEx/LogOutput.log',
      'BepInEx/plugins/.gitkeep',
      ...rootFiles
    ]);
    return {
      rootFiles,
      allowedOwnership(entry) {
        if (entry.producer === 'android-app') return false;
        if (entry.ownership === 'bootstrap')
          return bootstrapPaths.has(entry.path);
        if (/^BepInEx\/plugins\/[^/]+$/.test(entry.path)) return true;
        if (entry.ownership !== 'private') return false;
        return (
          entry.path === 'BepInEx/config/BazaarPlusPlus.cfg' ||
          /^BepInEx\/patchers\/[^/]+$/.test(entry.path) ||
          /^TheBazaar\.app\/Contents\/Plugins\/GfxPluginBpp[^/]+\.bundle$/.test(
            entry.path
          ) ||
          /^TheBazaar_Data\/Plugins\/x86_64\/GfxPluginBpp[^/]+\.dll$/.test(
            entry.path
          )
        );
      }
    };
  })(),
  melonloader: (() => {
    const bootstrapPaths = new Set([
      'MelonLoader/Latest.log',
      'lib/arm64-v8a/libmain.so',
      'assets/lemon-runtime.zip.xz'
    ]);
    const launchRecord = 'MelonLoader/UserData/BazaarPlusPlus.launch.json';
    return {
      rootFiles: new Set(),
      allowedOwnership(entry) {
        const appProduced = entry.producer === 'android-app';
        if (entry.path === launchRecord)
          return appProduced && entry.ownership === 'private';
        if (/^(lib|assets)\//.test(entry.path) !== appProduced) return false;
        if (entry.ownership === 'bootstrap')
          return bootstrapPaths.has(entry.path);
        if (/^MelonLoader\/(Mods|UserLibs)\/[^/]+$/.test(entry.path))
          return true;
        if (entry.path === 'lib/arm64-v8a/libBppAttest.so')
          return entry.ownership === 'private' && entry.optional === true;
        if (entry.ownership === 'dependency')
          return /^lib\/arm64-v8a\/[^/]+\.so$/.test(entry.path);
        return (
          entry.path === 'MelonLoader/UserData/BazaarPlusPlus.cfg' ||
          /^MelonLoader\/Plugins\/[^/]+$/.test(entry.path)
        );
      }
    };
  })()
};

function hostPlatforms(host: PayloadHost): BuildPlatform[] {
  return RELEASE_PLATFORMS.filter(
    (platform) => platform.payloadHost === host
  ).map((platform) => platform.buildPlatform);
}

export function assertRelativePayloadPath(value: unknown): string {
  if (
    typeof value !== 'string' ||
    !value ||
    value.includes('\\') ||
    value.includes(':') ||
    value.includes('\0') ||
    value.split('/').some((part) => !part || part === '.' || part === '..')
  ) {
    throw new Error(`Unsafe payload path: ${JSON.stringify(value)}`);
  }
  return value;
}

export function validateInventory(
  inventory: PayloadInventory
): PayloadInventory {
  if (
    inventory?.schemaVersion !== 1 ||
    !Array.isArray(inventory.files) ||
    !inventory.files.length
  )
    throw new Error('Invalid Payload Inventory');
  const seen: PayloadInventoryEntry[] = [];
  for (const entry of inventory.files) {
    const relativePath = assertRelativePayloadPath(entry.path);
    const host = Object.hasOwn(hostRoots, entry.host)
      ? hostRoots[entry.host]
      : null;
    if (
      !host ||
      (!relativePath.includes('/') && !host.rootFiles.has(relativePath)) ||
      !ownerships.has(entry.ownership) ||
      !producers.has(entry.producer) ||
      ![undefined, 'file', 'directory'].includes(entry.kind)
    )
      throw new Error(`Invalid payload entry: ${relativePath}`);
    if (entry.kind === 'directory' && relativePath.split('/').length < 2)
      throw new Error(`Overbroad payload directory: ${relativePath}`);
    if (
      entry.platforms !== undefined &&
      (!Array.isArray(entry.platforms) ||
        !entry.platforms.length ||
        entry.platforms.some(
          (platform) => !hostPlatforms(entry.host).includes(platform)
        ))
    )
      throw new Error(`Invalid payload platforms: ${relativePath}`);
    for (const child of entry.requiredEntries ?? [])
      assertRelativePayloadPath(child);
    for (const previous of seen) {
      const a = previous.path.toLowerCase();
      const b = relativePath.toLowerCase();
      if (a === b || b.startsWith(`${a}/`) || a.startsWith(`${b}/`))
        throw new Error(
          `Overlapping payload paths: ${previous.path}, ${relativePath}`
        );
    }
    if (!host.allowedOwnership(entry))
      throw new Error(
        `Payload ownership is outside the approved install roots: ${relativePath}`
      );
    seen.push(entry);
  }
  return inventory;
}

export function readInventory(
  workspaceRoot: string = WORKSPACE_ROOT
): PayloadInventory {
  return validateInventory(
    JSON.parse(
      fs.readFileSync(path.join(workspaceRoot, 'release/payload.json'), 'utf8')
    ) as PayloadInventory
  );
}

export function platformInventory(
  platform: BuildPlatform,
  inventory: PayloadInventory = readInventory()
): PayloadInventoryEntry[] {
  const definition = RELEASE_PLATFORMS.find(
    (candidate) => candidate.buildPlatform === platform
  );
  if (!definition) throw new Error(`Unsupported payload platform: ${platform}`);
  return inventory.files.filter(
    (entry) =>
      entry.host === definition.payloadHost &&
      (!entry.platforms || entry.platforms.includes(platform))
  );
}

export function payloadEntry(
  relativePath: string,
  entries: readonly PayloadInventoryEntry[]
): PayloadInventoryEntry | undefined {
  assertRelativePayloadPath(relativePath);
  return entries.find(
    (entry) =>
      entry.path === relativePath ||
      (entry.kind === 'directory' && relativePath.startsWith(`${entry.path}/`))
  );
}

export function assertShippedPayloadPaths(
  relativePaths: Iterable<string>,
  platform: BuildPlatform,
  inventory: PayloadInventory = readInventory()
): void {
  const entries = platformInventory(platform, inventory);
  for (const relativePath of relativePaths) {
    const entry = payloadEntry(relativePath, entries);
    if (!entry || ['runtime', 'retired'].includes(entry.producer))
      throw new Error(
        `Undeclared or forbidden ${platform} release payload path: ${relativePath}`
      );
  }
}

export function requiredPayloadPaths(
  platform: BuildPlatform,
  inventory: PayloadInventory = readInventory()
): string[] {
  return platformInventory(platform, inventory)
    .filter(
      (entry) =>
        !entry.optional && !['runtime', 'retired'].includes(entry.producer)
    )
    .flatMap((entry) =>
      entry.kind === 'directory'
        ? (entry.requiredEntries ?? []).map((child) => `${entry.path}/${child}`)
        : [entry.path]
    );
}

function xml(value: string): string {
  return value
    .replaceAll('&', '&amp;')
    .replaceAll('"', '&quot;')
    .replaceAll('<', '&lt;');
}

function renderIntegrityAllowlists(inventory: PayloadInventory): string {
  const active = inventory.files
    .filter(
      ({ producer }) => producer !== 'retired' && producer !== 'bootstrap'
    )
    .map(({ path }) => path);
  const manifest = 'BazaarPlusPlus.managed-manifest.txt';
  function field(name: string, prefix: string): string {
    const names = active
      .filter((file) => file.startsWith(prefix))
      .map((file) => file.slice(prefix.length))
      .flatMap((file) =>
        file === manifest ? [file, file + '.minisig'] : [file]
      );
    return `    internal static readonly string[] ${name} =
    [
${names.map((name) => `        ${JSON.stringify(name)},`).join('\n')}
    ];`;
  }
  return `// <auto-generated /> Generated from release/payload.json by bun release/cli.ts sync.
#if BPP_MELONLOADER
namespace BazaarPlusPlus.Android.Host;

internal static partial class AndroidIntegrity
{
${field('Mods', 'MelonLoader/Mods/')}

${field('Plugins', 'MelonLoader/Plugins/')}
}
#else
namespace BazaarPlusPlus.Host;

internal static partial class MonoIntegrity
{
${field('Plugins', 'BepInEx/plugins/')}

${field('Patchers', 'BepInEx/patchers/')}
}
#endif
`;
}

export function renderManagedPayloadTargets(
  workspaceRoot: string = WORKSPACE_ROOT,
  inventory = readInventory(workspaceRoot),
  allowlists = renderIntegrityAllowlists(inventory)
): string {
  const allowlistsDigest = crypto
    .createHash('sha256')
    .update(allowlists)
    .digest('hex')
    .toUpperCase();
  const digest = crypto
    .createHash('sha256')
    .update(fs.readFileSync(path.join(workspaceRoot, 'release/payload.json')))
    .digest('hex')
    .toUpperCase();
  const item = (entry: PayloadInventoryEntry): string => {
    const source =
      entry.producer === 'managed'
        ? `$(TargetDir)${path.posix.basename(entry.path)}`
        : entry.producer === 'history-contract'
          ? '$(HistoryDatabaseContractFile)'
          : entry.producer === 'updater'
            ? '$(BppUpdaterFile)'
            : entry.producer === 'sqlite-macos'
              ? '$(FixedMacSqliteNativeFile)'
              : '$(FixedWindowsSqliteNativeFile)';
    const conditions: string[] = [];
    if (entry.optional) conditions.push(`Exists('${source}')`);
    if (entry.platforms)
      conditions.push(`'$(BppPayloadPlatform)' == '${entry.platforms[0]}'`);
    return `      <BppPayloadFile Include="${xml(source)}"${conditions.length ? ` Condition="${xml(conditions.join(' and '))}"` : ''}><PayloadPath>${entry.path}</PayloadPath><ProductAssembly>${entry.assembly === true}</ProductAssembly></BppPayloadFile>`;
  };
  const hosts = [
    ...new Set(RELEASE_PLATFORMS.map((platform) => platform.payloadHost))
  ];
  const groups = hosts
    .map((host) => {
      const items = inventory.files
        .filter(
          (entry) =>
            entry.host === host &&
            [
              'managed',
              'history-contract',
              'updater',
              'sqlite-macos',
              'sqlite-windows'
            ].includes(entry.producer)
        )
        .map(item)
        .join('\n');
      return `    <ItemGroup Condition="'$(BppPayloadHost)' == '${host}'">\n${items}\n    </ItemGroup>`;
    })
    .join('\n');
  const singlePlatformDefaults = hosts
    .map((host): [PayloadHost, BuildPlatform[]] => [host, hostPlatforms(host)])
    .filter(([, platforms]) => platforms.length === 1)
    .map(
      ([host, [platform]]) =>
        `      <BppPayloadPlatform Condition="'$(BppPayloadPlatform)' == '' and '$(BppPayloadHost)' == '${host}'">${platform}</BppPayloadPlatform>\n`
    )
    .join('');
  return `<Project>\n  <!-- Generated from release/payload.json by bun release/cli.ts sync. -->\n  <Target Name="ValidatePayloadInventoryProjection" BeforeTargets="PrepareForBuild;CollectPayloadFiles">\n    <GetFileHash Files="$(MSBuildThisFileDirectory)../payload.json" Algorithm="SHA256"><Output TaskParameter="Items" ItemName="_PayloadInventoryHash" /></GetFileHash>\n    <Error Condition="'%(_PayloadInventoryHash.FileHash)' != '${digest}'" Text="Payload Inventory projection is stale. Run bun release/cli.ts sync." />\n    <GetFileHash Files="$(MSBuildThisFileDirectory)IntegrityAllowlists.g.cs" Algorithm="SHA256"><Output TaskParameter="Items" ItemName="_IntegrityAllowlistsHash" /></GetFileHash>\n    <Error Condition="'%(_IntegrityAllowlistsHash.FileHash)' != '${allowlistsDigest}'" Text="IntegrityAllowlists.g.cs is stale. Run bun release/cli.ts sync." />\n  </Target>\n  <Target Name="CollectPayloadFiles" DependsOnTargets="ValidatePayloadInventoryProjection">\n    <PropertyGroup>\n      <BppPayloadHost Condition="'$(BppPayloadHost)' == ''">bepinex</BppPayloadHost>\n      <BppPayloadPlatform Condition="'$(BppReleasePlatform)' != ''">$(BppReleasePlatform)</BppPayloadPlatform>\n${singlePlatformDefaults}      <BppPayloadPlatform Condition="'$(BppPayloadPlatform)' == '' and '$(IsMacHost)' == 'true'">macos</BppPayloadPlatform>\n      <BppPayloadPlatform Condition="'$(BppPayloadPlatform)' == '' and '$(IsWindowsHost)' == 'true'">windows</BppPayloadPlatform>\n    </PropertyGroup>\n${groups}\n  </Target>\n  <Target Name="ValidatePayloadAssemblyVersions" DependsOnTargets="CollectPayloadFiles">\n    <ItemGroup><_ProductAssembly Include="@(BppPayloadFile)" Condition="'%(BppPayloadFile.ProductAssembly)' == 'true'" /></ItemGroup>\n    <GetAssemblyIdentity AssemblyFiles="@(_ProductAssembly)"><Output TaskParameter="Assemblies" ItemName="_ProductAssemblyIdentity" /></GetAssemblyIdentity>\n    <Error Condition="'%(_ProductAssemblyIdentity.Version)' != '$(BppVersion).0'" Text="Payload assembly %(_ProductAssemblyIdentity.Identity) has version %(_ProductAssemblyIdentity.Version); expected $(BppVersion).0." />\n  </Target>\n</Project>\n`;
}

export function synchronizePayloadProjection(
  workspaceRoot: string = WORKSPACE_ROOT,
  { check = false }: SynchronizePayloadProjectionOptions = {}
): void {
  const inventory = readInventory(workspaceRoot);
  const allowlists = renderIntegrityAllowlists(inventory);
  const projections = {
    'Payload.targets': renderManagedPayloadTargets(
      workspaceRoot,
      inventory,
      allowlists
    ),
    'IntegrityAllowlists.g.cs': allowlists
  };
  for (const [file, expected] of Object.entries(projections)) {
    const outputPath = path.join(workspaceRoot, 'release/generated', file);
    if (check) {
      if (
        !fs.existsSync(outputPath) ||
        fs.readFileSync(outputPath, 'utf8') !== expected
      )
        throw new Error(
          `Payload Inventory projection ${file} is stale. Run bun release/cli.ts sync.`
        );
    } else {
      fs.mkdirSync(path.dirname(outputPath), { recursive: true });
      fs.writeFileSync(outputPath, expected);
    }
  }
}
