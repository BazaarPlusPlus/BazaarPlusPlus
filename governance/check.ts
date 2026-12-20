import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { registeredCdnPolicies, resolveCdnPolicy } from './cdn-policy.ts';

const root = path.resolve(import.meta.dirname, '..');
const readJson = <T>(file: string): T =>
  JSON.parse(fs.readFileSync(path.join(root, file), 'utf8')) as T;

interface ContractsRegistry {
  contracts: Contract[];
}
interface Contract {
  id: string;
  tier: string;
  producer: string;
  consumers: string[];
  schemaPaths: string[];
  fixturePaths: string[];
}
interface OpsRegistry {
  workflows: Workflow[];
  workers: Worker[];
  credentials: Credential[];
}
interface Workflow {
  path: string;
  tier: string;
}
interface Worker {
  configPath: string;
  envPath: string | null;
  tier: string;
  cron: string[];
}
interface Credential {
  name: string;
  kind: string;
}

const tiers = new Set(['T1', 'T2', 'T3a', 'T3b', 'T4', 'T5']);
const contractTiers = new Set(['C0', 'C1', 'C2', 'C3']);
const opsTiers = new Set(['O0', 'O1', 'O2', 'O3']);

function trackedFiles(): string[] {
  return execFileSync('git', ['ls-files', '-z'], {
    cwd: root,
    encoding: 'utf8'
  })
    .split('\0')
    .filter(Boolean);
}

function assert(condition: unknown, message: string): asserts condition {
  if (!condition) throw new Error(message);
}

function assertUnique(values: string[], label: string): void {
  assert(
    new Set(values).size === values.length,
    `${label} contains duplicates`
  );
}

function assertRepositoryPath(file: string, context: string): void {
  assert(file && !path.isAbsolute(file), `${context} must be a relative path`);
  assert(
    fs.existsSync(path.join(root, file)),
    `${context} does not exist: ${file}`
  );
}

function checkCdn(): void {
  const registry = readJson<{
    entries: ReturnType<typeof registeredCdnPolicies>;
  }>('governance/cdn.json');
  assert(
    Array.isArray(registry.entries) && registry.entries.length > 0,
    'cdn registry is empty'
  );
  assertUnique(
    registry.entries.map((entry) => entry.id),
    'cdn ids'
  );
  assertUnique(
    registry.entries.map((entry) => `${entry.bucket}:${entry.pattern}`),
    'cdn bucket/pattern pairs'
  );
  for (const entry of registry.entries) {
    assert(tiers.has(entry.tier), `invalid CDN tier ${entry.tier}`);
    for (const field of [
      'bucket',
      'pattern',
      'accessModel',
      'cacheControl',
      'edgeRule',
      'purgePolicy',
      'retention',
      'owner'
    ])
      assert(
        typeof entry[field as keyof typeof entry] === 'string',
        `cdn ${entry.id} lacks ${field}`
      );
    assert(
      entry.producers.length > 0 && entry.consumers.length > 0,
      `cdn ${entry.id} lacks participants`
    );
  }
  assert(
    new Set(registry.entries.map((entry) => entry.tier)).size === 6,
    'cdn registry must cover T1-T5 and T3a/T3b'
  );
  assert(
    registeredCdnPolicies().length === registry.entries.length,
    'cdn policy loader disagrees with registry'
  );
}

function checkContracts(): void {
  const registry = readJson<ContractsRegistry>('governance/contracts.json');
  assert(
    registry.contracts.length === 22,
    `expected 22 contracts, found ${registry.contracts.length}`
  );
  assertUnique(
    registry.contracts.map((contract) => contract.id),
    'contract ids'
  );
  for (const contract of registry.contracts) {
    assert(
      contractTiers.has(contract.tier),
      `invalid contract tier ${contract.tier}`
    );
    assertRepositoryPath(contract.producer, `contract ${contract.id} producer`);
    assert(
      contract.consumers.length > 0,
      `contract ${contract.id} lacks consumers`
    );
    for (const file of [...contract.schemaPaths, ...contract.fixturePaths])
      assertRepositoryPath(file, `contract ${contract.id} reference`);
  }
}

function workflowText(file: string): string {
  return fs.readFileSync(path.join(root, file), 'utf8');
}

function hasReusableConcurrency(text: string): boolean {
  return (
    /uses:\s*\.\/\.github\/workflows\/[^\s]+/.test(text) &&
    /concurrency:/m.test(
      workflowText('.github/workflows/steam-snapshot-channel.yml')
    )
  );
}

function checkWorkflows(ops: OpsRegistry, files: string[]): void {
  const workflows = files.filter(
    (file) => file.startsWith('.github/workflows/') && file.endsWith('.yml')
  );
  const registered = new Map(
    ops.workflows.map((workflow) => [workflow.path, workflow])
  );
  assert(
    workflows.length === 15,
    `expected 15 workflows, found ${workflows.length}`
  );
  assertUnique(
    ops.workflows.map((workflow) => workflow.path),
    'workflow paths'
  );
  assert(
    workflows.every((file) => registered.has(file)),
    'every workflow must be registered in ops.json'
  );

  const credentials = new Set(
    ops.credentials
      .filter((credential) => credential.kind === 'github')
      .map((credential) => credential.name)
  );
  for (const file of workflows) {
    const text = workflowText(file);
    assert(
      /^permissions:\s*$/m.test(text),
      `${file} lacks explicit top-level permissions`
    );
    assert(
      /^\s*concurrency:\s*$/m.test(text) || hasReusableConcurrency(text),
      `${file} lacks explicit concurrency`
    );
    for (const match of text.matchAll(/\b(?:secrets|vars)\.([A-Z][A-Z0-9_]*)/g))
      assert(
        credentials.has(match[1]),
        `${file} references unregistered GitHub credential ${match[1]}`
      );
    const uploadSteps = [
      ...text.matchAll(/uses:\s*actions\/upload-artifact@[^\n]+/g)
    ];
    for (const upload of uploadSteps) {
      if (upload.index === undefined)
        throw new Error(`${file} upload-artifact match has no position`);
      const nextStep = text.indexOf(
        '\n      -',
        upload.index + upload[0].length
      );
      const tail = text.slice(
        upload.index + upload[0].length,
        nextStep === -1 ? undefined : nextStep
      );
      assert(
        /retention-days:\s*\d+/.test(tail),
        `${file} upload-artifact step lacks retention-days`
      );
    }
  }
}

function checkWorkers(ops: OpsRegistry): void {
  const configs = trackedFiles().filter((file) =>
    /(?:^|\/)wrangler\.(?:toml|jsonc)$/.test(file)
  );
  const registered = new Set(ops.workers.map((worker) => worker.configPath));
  assert(
    configs.every((file) => registered.has(file)),
    'every Wrangler config must be registered in ops.json'
  );
  const cronValues = new Set(ops.workers.flatMap((worker) => worker.cron));
  for (const worker of ops.workers) {
    assertRepositoryPath(
      worker.configPath,
      `worker ${worker.configPath} config`
    );
    if (worker.envPath)
      assertRepositoryPath(worker.envPath, `worker ${worker.configPath} env`);
    const config = fs.readFileSync(path.join(root, worker.configPath), 'utf8');
    for (const cron of config.matchAll(/['"]([^'"]+\s+\*\s+[^'"]*)['"]/g))
      assert(
        cronValues.has(cron[1]),
        `${worker.configPath} has unregistered cron ${cron[1]}`
      );
  }
  const bindings = new Set(
    ops.credentials
      .filter((credential) => credential.kind === 'worker-runtime-binding')
      .map((credential) => credential.name)
  );
  for (const file of ops.workers
    .map((worker) => worker.envPath)
    .filter((file): file is string => file !== null)) {
    const text = fs.readFileSync(path.join(root, file), 'utf8');
    for (const match of text.matchAll(/^\s+([A-Z][A-Z0-9_]*)(?:\?)?:/gm))
      assert(
        bindings.has(match[1]),
        `${file} has unregistered Worker binding ${match[1]}`
      );
  }
}

export function findUnregisteredCdnUrls(files = trackedFiles()): string[] {
  const failures: string[] = [];
  const url = /https?:\/\/cdn\.bazaarplusplus\.com\/([^\s\]')}"`<>]+)/g;
  for (const file of files) {
    const absolute = path.join(root, file);
    if (!fs.existsSync(absolute) || fs.statSync(absolute).isDirectory())
      continue;
    const text = fs.readFileSync(absolute, 'utf8');
    for (const match of text.matchAll(url)) {
      const key = match[1].replace(/[),.;]+$/, '');
      const rootKey = key.replace(/\/+$/, '');
      if (
        key &&
        !/[${}<>*]/.test(key) &&
        ![
          'installer',
          'installer/latest',
          'installer/latest/mod',
          'card-art',
          'metrics',
          'metrics/v6',
          'mod-data'
        ].some((prefix) => rootKey === prefix)
      ) {
        assert(
          resolveCdnPolicy('bazaarplusplus-public', key),
          `${file} contains an unregistered CDN URL prefix: ${key}`
        );
      }
    }
  }
  return failures;
}

export function validateGovernance(): void {
  const files = trackedFiles();
  checkCdn();
  checkContracts();
  const ops = readJson<OpsRegistry>('governance/ops.json');
  assert(
    ops.workflows.length === 15,
    `expected 15 workflow registry entries, found ${ops.workflows.length}`
  );
  assert(
    ops.workers.length === 5,
    `expected 5 Worker registry entries, found ${ops.workers.length}`
  );
  assert(
    ops.credentials.length > 0,
    'ops registry has no credentials metadata'
  );
  for (const worker of ops.workers)
    assert(
      opsTiers.has(worker.tier as string),
      `invalid worker tier ${worker.tier}`
    );
  for (const workflow of ops.workflows)
    assert(
      opsTiers.has(workflow.tier),
      `invalid workflow tier ${workflow.tier}`
    );
  checkWorkflows(ops, files);
  checkWorkers(ops);
  findUnregisteredCdnUrls(files);
}

if (import.meta.main) {
  try {
    validateGovernance();
    console.log('governance check passed');
  } catch (error) {
    console.error(
      `governance check failed: ${error instanceof Error ? error.message : String(error)}`
    );
    process.exitCode = 1;
  }
}
