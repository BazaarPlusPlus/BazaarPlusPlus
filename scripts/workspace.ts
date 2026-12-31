import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import type { SpawnSyncReturns } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import {
  root,
  configHome,
  assertExternal,
  initializeConfig,
  readConfig,
  sections,
  profiles,
  sectionKeys,
  resolveValues,
  missingValues,
  resolveSigning,
  refreshProjections,
  projectionChanges,
  withProfileEnvironment
} from './workspace/local-config.ts';
import { STANDALONE_BUN } from './workspace/workspace-topology.ts';
import { formatInventory, inventory, push } from './workspace/secrets.ts';

export interface DoctorRow {
  scope: string;
  ok: boolean;
  detail: string;
}

interface ExitError extends Error {
  exitCode?: number;
}

interface ExecuteOptions {
  cwd?: string;
  env?: NodeJS.ProcessEnv;
}

function sectionHelp(): string {
  return Object.entries(sections)
    .map(([name, spec]) => {
      const keys = sectionKeys(spec);
      const optional = spec.optional === true ? keys : spec.optional || [];
      const list = [
        keys.filter((key) => !optional.includes(key)).join(', '),
        optional.length ? `optional ${optional.join(', ')}` : ''
      ]
        .filter(Boolean)
        .join(', ');
      const projected = (spec.projected || [])
        .map(({ from, key, as = key }) => `${as} from [${from}] ${key}`)
        .join(', ');
      const what = spec.projection
        ? `projects to ${spec.projection}${projected ? `, appending ${projected}` : ''}`
        : spec.stage
          ? `${list}; staged as files except APPLE_CERTIFICATE_PASSWORD`
          : list;
      const profile =
        spec.profile === name ? '' : ` (profile: ${spec.profile})`;
      const words = `${what}${profile}`.split(' ');
      const lines = [`    ${`[${name}]`.padEnd(15)}`];
      for (const word of words) {
        if (lines[lines.length - 1].length + word.length > 80)
          lines.push(' '.repeat(19));
        lines[lines.length - 1] +=
          `${lines[lines.length - 1].endsWith(' ') ? '' : ' '}${word}`;
      }
      return lines.map((line) => line.trimEnd()).join('\n');
    })
    .join('\n');
}

const help = `Workspace setup (Bun; setup installs its TOML parser before loading configuration)

  bun scripts/workspace.ts setup [--skip-deps]
  bun scripts/workspace.ts doctor
  bun scripts/workspace.ts run PROFILE[,PROFILE...] -- COMMAND [ARG...]
  bun scripts/workspace.ts secrets check [--dependabot]
  bun scripts/workspace.ts secrets push [--dependabot]

just setup, just doctor, just secrets-check and just secrets-sync are equivalent
shortcuts. just with-config PROFILE COMMAND [ARG...] runs a command from the
repository root with scoped configuration.

Configuration: BPP_CONFIG_HOME or ~/.config/bazaarplusplus (outside checkouts).
  config.toml     every value, one section per purpose:
${sectionHelp()}
  keys/          tauri-updater.key, tauri-updater.key.pub, AuthKey_<APPLE_API_KEY>.p8,
                 developer-id.p12, android-release.p12, mainland-mirror-ssh-key
A relative APPLE_API_KEY_PATH resolves against the configuration directory.
Any other file in the directory is yours; tooling neither reads nor writes it.

Profiles: ${profiles.join(', ')}.
Exported variables take precedence. config.toml is parsed as data, never sourced.
Each section is a TOML table ([server], [signing], etc.) with KEY = "value" entries.
All values must be single-line strings.
Quote every value, including numeric identifiers, booleans and empty strings.
Duplicate keys, unknown sections and nested values are rejected without echoing
credential values. The analyzer section is optional; only state location and
resource overrides belong there. Fixed source and publication settings live in code.
server/analyzer profiles refresh managed projections before running the command.
release exports [cloudflare] CLOUDFLARE_API_TOKEN and CLOUDFLARE_ACCOUNT_ID, and
MAINLAND_MIRROR_SSH_KEY from its keys/ file in release/github-secrets.json; the R2
S3 pair every store needs is derived from the token (release/storage/r2-store.ts).
signing stages [signing] and keys/ into a private temporary BPP_SIGNING_SECRETS_DIR
removed after the command; an exported BPP_SIGNING_SECRETS_DIR is used as given.
Edit config.toml, then rerun setup --skip-deps. Local projection edits conflict.

secrets check lists, by name only, what each GitHub scope holds and what config.toml
and keys/ hold, following release/github-secrets.json; secrets push copies every
item with a local value through gh (values over stdin, never printed). --dependabot
also checks or sets any item marked dependabot in release/github-secrets.json
(CLOUDFLARE_API_TOKEN is excluded; Dependabot uses read-only CLOUDFLARE_CI_READ_TOKEN).
The writable token is an Account API Token (Account > Manage API tokens) with Object
Read & Write on every bucket plus Workers Scripts Edit.

setup installs each JS/TS project's locked dependencies, the analyzer environment,
the mod's local .NET tools and Git hooks. Install language/platform tools first.
It never runs analysis, signs packages, deploys, publishes, or exports Keychain keys.
doctor checks local prerequisites only; presence is not proof of remote permission.
POSIX files use mode 600 and config directories 700; Windows ACLs remain user-managed.
`;

function execute(
  command: string,
  args: string[],
  { cwd = root, env = process.env }: ExecuteOptions = {}
): void {
  const result = spawnSync(command, args, { cwd, env, stdio: 'inherit' });
  if (result.error)
    throw new Error(
      `Cannot start ${command}; check the toolchain installation`
    );
  if (result.status !== 0) {
    const error: ExitError = new Error(
      `${command} failed${result.signal ? ` (${result.signal})` : ''}`
    );
    error.exitCode = result.status || 1;
    throw error;
  }
}

function probe(
  command: string,
  args: string[],
  cwd = root
): SpawnSyncReturns<string> {
  return spawnSync(command, args, {
    cwd,
    encoding: 'utf8',
    timeout: 15_000
  });
}

export function pinnedToolVersions(
  repository: string
): Partial<Record<'bun' | 'uv', string>> {
  const read = (file: string): string => {
    try {
      return fs.readFileSync(path.join(repository, file), 'utf8');
    } catch {
      return '';
    }
  };
  const pins: Partial<Record<'bun' | 'uv', string>> = {};
  try {
    const bun = JSON.parse(read('package.json') || '{}').engines?.bun;
    if (typeof bun === 'string') pins.bun = bun;
  } catch {}
  const uv = /^required-version\s*=\s*"==([^"]+)"/m.exec(
    read('bazaarplusplus-analyzer/pyproject.toml')
  );
  if (uv) pins.uv = uv[1];
  return pins;
}

const escapeRegExp = (text: string): string =>
  text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

function workspaceMemberDirectories(
  directory: string,
  patterns: unknown
): string[] {
  if (!Array.isArray(patterns)) return [];
  const directories: string[] = [];
  for (const pattern of patterns) {
    if (typeof pattern !== 'string') continue;
    if (pattern.endsWith('/*')) {
      const parent = path.join(directory, pattern.slice(0, -2));
      if (!fs.existsSync(parent)) continue;
      for (const entry of fs.readdirSync(parent, { withFileTypes: true })) {
        if (!entry.isDirectory()) continue;
        const member = path.join(parent, entry.name);
        if (fs.existsSync(path.join(member, 'package.json')))
          directories.push(member);
      }
      continue;
    }
    const member = path.join(directory, pattern);
    if (fs.existsSync(path.join(member, 'package.json')))
      directories.push(member);
  }
  return directories;
}

export function staleDependencies(directory: string): string[] {
  let manifest: {
    workspaces?: unknown;
    dependencies?: Record<string, string>;
    devDependencies?: Record<string, string>;
  };
  let lock: string;
  try {
    manifest = JSON.parse(
      fs.readFileSync(path.join(directory, 'package.json'), 'utf8')
    );
    lock = fs.readFileSync(path.join(directory, 'bun.lock'), 'utf8');
  } catch {
    return [];
  }
  const sources = [
    { dir: directory, manifest },
    ...workspaceMemberDirectories(directory, manifest.workspaces).map(
      (dir) => ({
        dir,
        manifest: JSON.parse(
          fs.readFileSync(path.join(dir, 'package.json'), 'utf8')
        ) as {
          dependencies?: Record<string, string>;
          devDependencies?: Record<string, string>;
        }
      })
    )
  ];
  const stale = new Set<string>();
  for (const source of sources) {
    const entries = Object.entries({
      ...source.manifest.dependencies,
      ...source.manifest.devDependencies
    });
    for (const [name, spec] of entries) {
      if (typeof spec === 'string' && spec.startsWith('workspace:')) continue;
      const quoted = escapeRegExp(name);
      const locked = new RegExp(
        `^ {4}"${quoted}": \\["${quoted}@([^"]+)"`,
        'm'
      ).exec(lock)?.[1];
      if (locked === undefined) continue;
      const candidates =
        source.dir === directory
          ? [path.join(directory, 'node_modules', name, 'package.json')]
          : [
              path.join(source.dir, 'node_modules', name, 'package.json'),
              path.join(directory, 'node_modules', name, 'package.json')
            ];
      let installed: string | undefined;
      for (const candidate of candidates) {
        try {
          installed = JSON.parse(fs.readFileSync(candidate, 'utf8')).version;
          break;
        } catch {}
      }
      if (installed !== locked) stale.add(name);
    }
  }
  return [...stale];
}

export function doctor(
  home = configHome(),
  repository = root,
  env: NodeJS.ProcessEnv = process.env
): DoctorRow[] {
  assertExternal(home, [repository]);
  const rows: DoctorRow[] = [];
  const add = (scope: string, ok: boolean, detail: string) =>
    rows.push({ scope, ok, detail });
  const pins = pinnedToolVersions(repository);
  for (const [command, args] of [
    ['bun', ['--version']],
    ['just', ['--version']],
    ['dotnet', ['--version']],
    ['rustup', ['--version']],
    ['uv', ['--version']]
  ] satisfies [string, string[]][]) {
    const result = probe(command, args, repository);
    const version =
      result.status === 0
        ? result.stdout.trim().split('\n')[0]
        : 'missing or unavailable';
    const pin = pins[command as keyof typeof pins];
    const matches = pin === undefined || version.split(/\s+/).includes(pin);
    add(
      'tools',
      result.status === 0 && matches,
      matches
        ? `${command}: ${version}`
        : `${command}: ${version}; the checkout pins ${pin}`
    );
  }
  for (const project of [
    '',
    ...STANDALONE_BUN.map(({ name }) => name),
    'analyzer'
  ]) {
    const directory = project
      ? path.join(repository, `bazaarplusplus-${project}`)
      : repository;
    const installed = fs.existsSync(
      path.join(directory, project === 'analyzer' ? '.venv' : 'node_modules')
    );
    const stale =
      installed && project !== 'analyzer' ? staleDependencies(directory) : [];
    add(
      'dependencies',
      installed && stale.length === 0,
      `${project || 'root'}: ${
        !installed
          ? 'run just setup'
          : stale.length
            ? `differs from bun.lock (${stale.join(', ')}); run just setup`
            : project === 'analyzer'
              ? 'installed (not validated)'
              : 'direct dependencies match bun.lock'
      }`
    );
  }
  let config;
  try {
    config = readConfig(home);
  } catch (error) {
    add('config', false, (error as Error).message);
    return rows;
  }
  add(
    'config',
    config.sections.size > 0,
    config.sections.size > 0
      ? `config.toml sections: ${[...config.sections.keys()].join(', ')}`
      : 'config.toml missing; run just setup'
  );
  try {
    for (const change of projectionChanges(home, repository)) {
      add(
        'projections',
        !change.changed,
        `${change.relative}: ${change.changed ? 'run just setup --skip-deps' : 'matches central config'}`
      );
    }
  } catch (error) {
    add('projections', false, (error as Error).message);
  }
  for (const { scope, missing } of missingValues(config, env)) {
    add(
      scope,
      missing.length === 0,
      missing.length
        ? `missing: ${missing.join(', ')}`
        : 'fields present; remote permissions unverified'
    );
  }
  const data = config.sections.get('analyzer')?.values.BPP_DATA_ROOT;
  if (data && path.isAbsolute(data)) {
    add(
      'analyzer data',
      fs.existsSync(data),
      fs.existsSync(data)
        ? 'configured state path exists; integrity unverified'
        : 'configured state path is missing; no empty replacement was created'
    );
  }
  const signing = resolveSigning(home, env);
  add(
    'updater signing',
    Boolean(
      env.TAURI_SIGNING_PRIVATE_KEY ||
      (fs.existsSync(signing.updaterKey) &&
        fs.statSync(signing.updaterKey).size > 0)
    ),
    'private key presence only; signature not validated'
  );
  if (process.platform === 'darwin') {
    const result = probe('security', [
      'find-identity',
      '-v',
      '-p',
      'codesigning'
    ]);
    const identities = (result.stdout || '')
      .split('\n')
      .filter((line) => line.includes('Developer ID Application:'));
    add(
      'Apple Keychain',
      result.status === 0 && identities.length > 0,
      `${identities.length} Developer ID Application identities available`
    );
    const available = Boolean(
      signing.values.APPLE_API_ISSUER &&
      signing.values.APPLE_API_KEY &&
      signing.appleKeyPath &&
      fs.existsSync(signing.appleKeyPath)
    );
    add(
      'Apple notarization',
      available,
      available
        ? 'fields and key file present; remote authorization unverified'
        : 'issuer, key id or referenced .p8 missing'
    );
  }
  const managed = resolveValues(config, 'machine', env).BPP_MANAGED_PATH;
  if (managed) {
    add(
      'game assemblies',
      fs.existsSync(path.join(managed, 'Assembly-CSharp.dll')),
      'configured Managed path'
    );
  } else {
    const detected = probe(
      'dotnet',
      [
        'msbuild',
        'build/ManagedPath.props',
        '-nologo',
        '-getProperty:ManagedPath'
      ],
      path.join(repository, 'bazaarplusplus-mod')
    );
    const directory = (detected.stdout || '').trim();
    add(
      'game assemblies',
      detected.status === 0 &&
        fs.existsSync(path.join(directory, 'Assembly-CSharp.dll')),
      'project-owned Steam discovery'
    );
  }
  return rows;
}

function printDoctor(home: string): void {
  console.log(`Configuration: ${home}`);
  for (const row of doctor(home))
    console.log(`${row.ok ? 'OK' : 'MISSING'} [${row.scope}] ${row.detail}`);
  console.log(
    'Local inventory only; no remote permissions, builds or runtime health were verified.'
  );
}

export function main(args: string[] = process.argv.slice(2)): void {
  const [command, ...rest] = args;
  if (!command || command === '--help' || command === 'help') {
    console.log(help);
    return;
  }
  const home = configHome();
  assertExternal(home);
  if (command === 'doctor' && rest.length === 0) {
    printDoctor(home);
    return;
  }
  if (command === 'setup') {
    let skipDeps = false;
    for (const arg of rest) {
      if (arg === '--skip-deps') skipDeps = true;
      else throw new Error('Usage: setup [--skip-deps]');
    }
    if (!skipDeps)
      execute('bun', ['install', '--frozen-lockfile'], { cwd: root });
    initializeConfig(home);
    refreshProjections(home);
    if (!skipDeps) {
      for (const { dir } of STANDALONE_BUN) {
        execute('bun', ['install', '--frozen-lockfile'], {
          cwd: path.join(root, dir)
        });
      }
      execute('uv', ['sync', '--locked'], {
        cwd: path.join(root, 'bazaarplusplus-analyzer')
      });
      execute('dotnet', ['tool', 'restore'], {
        cwd: path.join(root, 'bazaarplusplus-mod')
      });
      execute(process.execPath, ['scripts/install-hooks.ts']);
    }
    printDoctor(home);
    return;
  }
  if (command === 'run' && rest[1] === '--' && rest[2]) {
    withProfileEnvironment(rest[0], home, (env) =>
      execute(rest[2], rest.slice(3), { cwd: process.cwd(), env })
    );
    return;
  }
  if (command === 'secrets' && ['check', 'push'].includes(rest[0])) {
    const flags = rest.slice(1);
    for (const flag of flags)
      if (flag !== '--dependabot')
        throw new Error(
          `Usage: secrets check [--dependabot] | secrets push [--dependabot]`
        );
    const dependabot = flags.includes('--dependabot');
    const gh = process.env.BPP_GH_BIN || 'gh';
    if (rest[0] === 'check') {
      console.log(
        formatInventory(inventory({ home, gh, dependabot }), { dependabot })
      );
      return;
    }
    const result = push({ home, gh, dependabot });
    console.log(
      `Set ${result.set} GitHub names; ${result.skipped} without a local value.`
    );
    if (result.skipped) process.exitCode = 1;
    return;
  }
  throw new Error('Unknown command or arguments; use --help');
}

if (
  process.argv[1] &&
  path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)
) {
  try {
    main();
  } catch (error) {
    console.error((error as ExitError).message);
    process.exitCode = (error as ExitError).exitCode || 1;
  }
}
