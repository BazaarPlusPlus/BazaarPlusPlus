import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { pathToFileURL } from 'node:url';
import { readPublishedCatalog } from '../packages/ui/src/catalog/index.ts';
import { modDataObject } from '../release/snapshots/mod-data.ts';
import { checkCloudflareDrift } from './cloudflare-rules.ts';

export type FetchImpl = (url: string, init?: RequestInit) => Promise<Response>;
export type CommandRunner = (
  command: string,
  args: string[],
  cwd?: string
) => Promise<{ status: number; stdout: string; stderr: string }>;

const CDN = 'https://cdn.bazaarplusplus.com/';
const PUBLIC_JSON = [
  'card-art/index.json',
  'metrics/v6/heroes/latest.json',
  'metrics/v6/builds/latest.json',
  'game-status/latest.json',
  'game-status/android.json',
  'mod-data/supporters/supporter-list.json',
  'mod-data/zh-names/zh-names.json',
  'mod-data/voice-lines/voice-lines.json'
] as const;

const execFileAsync = promisify(execFile);
const defaultRunner: CommandRunner = async (command, args, cwd) => {
  try {
    const result = await execFileAsync(command, args, {
      cwd,
      encoding: 'utf8'
    });
    return { status: 0, stdout: result.stdout, stderr: result.stderr };
  } catch (error) {
    const failure = error as {
      code?: number;
      stdout?: string;
      stderr?: string;
    };
    return {
      status: Number(failure.code ?? 1),
      stdout: failure.stdout ?? '',
      stderr: failure.stderr ?? ''
    };
  }
};

async function getJson(fetchImpl: FetchImpl, url: string): Promise<unknown> {
  const response = await fetchImpl(url, {
    headers: { accept: 'application/json' }
  });
  if (!response.ok) throw new Error(`${url} returned HTTP ${response.status}`);
  try {
    return await response.json();
  } catch {
    throw new Error(`${url} returned invalid JSON`);
  }
}

function record(value: unknown): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && !Array.isArray(value);
}

function requireRecord(value: unknown, label: string): Record<string, unknown> {
  if (!record(value)) throw new Error(`${label} must be an object`);
  return value;
}

function validateMetric(
  value: unknown,
  kind: 'hero_metrics' | 'ten_win_builds'
): void {
  const body = requireRecord(value, kind);
  if (
    body.schema_version !== (kind === 'hero_metrics' ? 1 : 2) ||
    body.kind !== kind
  )
    throw new Error(`${kind} schema version or kind is invalid`);
  const window = requireRecord(body.window, `${kind}.window`);
  for (const field of ['start', 'end'])
    if (
      typeof window[field] !== 'string' ||
      !/^\d{4}-\d{2}-\d{2}$/.test(window[field] as string)
    )
      throw new Error(`${kind}.window.${field} is invalid`);
  if (
    typeof window.days !== 'number' ||
    !Number.isInteger(window.days) ||
    window.days < 1 ||
    window.days > 7
  )
    throw new Error(`${kind}.window.days is invalid`);
  if (!Array.isArray(kind === 'hero_metrics' ? body.days : body.cards))
    throw new Error(`${kind} payload array is missing`);
  if (
    kind === 'ten_win_builds' &&
    (!record(body.heroes) || !record(body.schemas))
  )
    throw new Error('ten_win_builds heroes or schemas is missing');
}

function validateGameStatus(value: unknown, label: string): void {
  const body = requireRecord(value, label);
  if (body.schemaVersion !== 1)
    throw new Error(`${label}.schemaVersion is invalid`);
  if (
    label.endsWith('/latest.json') &&
    (body.channel !== 'online' || typeof body.buildid !== 'string')
  )
    throw new Error(`${label} is not an online game status document`);
}

export async function probeContracts(
  fetchImpl: FetchImpl = fetch
): Promise<string[]> {
  const values = new Map<string, unknown>();
  for (const relative of PUBLIC_JSON)
    values.set(relative, await getJson(fetchImpl, CDN + relative));
  const index = values.get('card-art/index.json');
  const parsed = readPublishedCatalog(index);
  const files = [
    parsed.text.en,
    parsed.text.zh,
    parsed.encounters.en,
    parsed.encounters.zh
  ];
  for (const file of files)
    if (typeof file !== 'string')
      throw new Error(`card-art index has an invalid referenced file`);
  for (const file of files) await getJson(fetchImpl, CDN + 'card-art/' + file);
  validateMetric(values.get('metrics/v6/heroes/latest.json'), 'hero_metrics');
  validateMetric(values.get('metrics/v6/builds/latest.json'), 'ten_win_builds');
  validateGameStatus(
    values.get('game-status/latest.json'),
    'game-status/latest.json'
  );
  validateGameStatus(
    values.get('game-status/android.json'),
    'game-status/android.json'
  );
  for (const [name, relative] of [
    ['supporters', 'mod-data/supporters/supporter-list.json'],
    ['voice-lines', 'mod-data/voice-lines/voice-lines.json'],
    ['zh-names', 'mod-data/zh-names/zh-names.json']
  ] as const)
    modDataObject(name, Buffer.from(JSON.stringify(values.get(relative))));
  return [...values.keys()];
}

export interface HeaderProbeResult {
  url: string;
  tier: string;
  status: number;
  cacheStatus: string | null;
  cacheControl: string | null;
  cors: string | null;
  vary: string | null;
}

const HEADER_TARGETS = [
  ['T1', 'card-art/0123456789abcdef0123.webp'],
  ['T2', 'installer/6.7.0/windows/latest.json'],
  ['T3a', 'installer/latest.json'],
  ['T3b', 'metrics/v6/heroes/latest.json']
] as const;

export async function resolveHeaderTargets(
  fetchImpl: FetchImpl = fetch
): Promise<readonly (readonly [string, string])[]> {
  let managedZip: string | undefined;
  const findSmallJsonUrl = (value: unknown): string | undefined => {
    if (Array.isArray(value)) {
      for (const item of value) {
        const found = findSmallJsonUrl(item);
        if (found) return found;
      }
    } else if (record(value)) {
      for (const [key, item] of Object.entries(value)) {
        if (
          key === 'url' &&
          typeof item === 'string' &&
          item.startsWith(CDN) &&
          item.includes('/managed/')
        ) {
          if (item.endsWith('.zip')) managedZip = item;
          else return item;
        }
        const found = findSmallJsonUrl(item);
        if (found) return found;
      }
    }
    return undefined;
  };
  let art: string | undefined;
  try {
    const index = (await getJson(fetchImpl, CDN + 'card-art/index.json')) as {
      cards?: Record<string, unknown>;
    };
    art = Object.values(index.cards ?? {}).find(
      (file): file is string =>
        typeof file === 'string' && file.endsWith('.webp')
    );
  } catch {
    // Keep the T1 fallback if the public index is unavailable.
  }
  let t2: string | undefined;
  try {
    const latest = await getJson(fetchImpl, CDN + 'installer/latest.json');
    const download =
      findSmallJsonUrl(latest) ??
      (managedZip ? `${managedZip}.sig` : undefined);
    if (typeof download === 'string' && download.startsWith(CDN))
      t2 = new URL(download).pathname.slice(1);
  } catch {
    // Keep the T2 fallback if the latest manifest is unavailable.
  }
  return [
    art ? ['T1', `card-art/${art}`] : HEADER_TARGETS[0],
    t2 ? ['T2', t2] : HEADER_TARGETS[1],
    HEADER_TARGETS[2],
    HEADER_TARGETS[3]
  ];
}

export async function probeHeaders(
  fetchImpl: FetchImpl = fetch,
  targets: readonly (readonly [string, string])[] = HEADER_TARGETS
): Promise<{ results: HeaderProbeResult[]; violations: string[] }> {
  const results: HeaderProbeResult[] = [];
  const violationSet = new Set<string>();
  const addViolation = (line: string): void => {
    violationSet.add(line);
  };
  for (const [tier, relative] of targets) {
    let last: HeaderProbeResult | undefined;
    for (let attempt = 0; attempt < 2; attempt++) {
      const response = await fetchImpl(CDN + relative, {
        method: 'GET',
        cache: 'no-store'
      });
      last = {
        url: CDN + relative,
        tier,
        status: response.status,
        cacheStatus: response.headers.get('cf-cache-status'),
        cacheControl: response.headers.get('cache-control'),
        cors: response.headers.get('access-control-allow-origin'),
        vary: response.headers.get('vary')
      };
      if (!response.ok)
        addViolation(`${tier} ${relative} returned HTTP ${response.status}`);
      await response.arrayBuffer();
    }
    if (!last)
      throw new Error(
        `header probe did not receive a response for ${relative}`
      );
    results.push(last);
    const t3 = tier === 'T3a' || tier === 'T3b';
    if (t3 && last.cacheStatus?.toUpperCase() === 'DYNAMIC')
      addViolation(`${tier} ${relative} is DYNAMIC after two GET requests`);
    if (!last.cors || last.cors !== '*')
      addViolation(
        `${tier} ${relative} is missing Access-Control-Allow-Origin: *`
      );
    if (
      last.vary
        ?.split(',')
        .some((value) => value.trim().toLowerCase() === 'origin')
    )
      addViolation(`${tier} ${relative} still has Vary: Origin`);
  }
  return { results, violations: [...violationSet] };
}

export async function verifyNpmCompatibility(
  directory: string,
  fetchImpl: FetchImpl,
  runner: CommandRunner
): Promise<void> {
  const temp = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-ui-compat-'));
  try {
    const packed = await runner(
      'npm',
      [
        'pack',
        '@bazaarplusplus/ui@latest',
        '--silent',
        '--pack-destination',
        temp
      ],
      temp
    );
    if (packed.status !== 0)
      throw new Error(`npm pack failed: ${packed.stderr || packed.stdout}`);
    const tarball = packed.stdout.trim().split(/\r?\n/).at(-1);
    if (!tarball) throw new Error('npm pack did not return a tarball');
    const install = await runner(
      'npm',
      [
        'install',
        '--ignore-scripts',
        '--no-save',
        '--prefix',
        temp,
        path.join(temp, tarball)
      ],
      temp
    );
    if (install.status !== 0)
      throw new Error(
        `npm install failed: ${install.stderr || install.stdout}`
      );
    const catalog = await import(
      pathToFileURL(
        path.join(temp, 'node_modules/@bazaarplusplus/ui/dist/catalog/index.js')
      ).href
    );
    const indexValue = JSON.parse(
      fs.readFileSync(path.join(directory, 'index.json'), 'utf8')
    ) as unknown;
    const index = catalog.readPublishedCatalog(indexValue) as {
      text: { en: string; zh: string };
      encounters: { en: string; zh: string };
      fx: Record<string, string>;
    };
    const readCatalogFile = async (
      file: string
    ): Promise<Record<string, unknown>> => {
      const local = path.join(directory, file);
      const value = fs.existsSync(local)
        ? (JSON.parse(fs.readFileSync(local, 'utf8')) as unknown)
        : await getJson(fetchImpl, CDN + 'card-art/' + file);
      return requireRecord(value, `catalog/${file}`);
    };
    for (const file of new Set(Object.values(index.text))) {
      const body = await readCatalogFile(file);
      if (
        body.version !== catalog.catalogVersions.text ||
        !record(body.cards) ||
        !Array.isArray(body.enchantments)
      )
        throw new Error(`invalid Card Text payload: ${file}`);
    }
    for (const file of new Set(Object.values(index.encounters))) {
      const body = await readCatalogFile(file);
      if (
        body.version !== catalog.catalogVersions.encounters ||
        !record(body.encounters)
      )
        throw new Error(`invalid Encounter Catalog payload: ${file}`);
    }
    for (const file of new Set(Object.values(index.fx))) {
      const body = await readCatalogFile(file);
      if (body.version !== catalog.catalogVersions.material)
        throw new Error(`invalid Enchantment FX payload: ${file}`);
    }
  } finally {
    fs.rmSync(temp, { recursive: true, force: true });
  }
}

function parseDate(value: string | undefined): Date {
  const date = new Date(value ?? Date.now());
  if (Number.isNaN(date.valueOf())) throw new Error(`invalid --now: ${value}`);
  return date;
}

export async function probeFreshness(
  now = new Date(),
  fetchImpl: FetchImpl = fetch
): Promise<string[]> {
  const heroes = await getJson(
    fetchImpl,
    CDN + 'metrics/v6/heroes/latest.json'
  );
  const end = requireRecord(
    requireRecord(heroes, 'heroes').window,
    'heroes.window'
  ).end;
  const yesterday = new Date(
    Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate() - 1)
  )
    .toISOString()
    .slice(0, 10);
  if (
    typeof end !== 'string' ||
    !/^\d{4}-\d{2}-\d{2}$/.test(end) ||
    end < yesterday
  )
    throw new Error(
      `heroes metrics window.end ${String(end)} is older than ${yesterday}`
    );
  const latest = await getJson(fetchImpl, CDN + 'game-status/latest.json');
  const android = await getJson(fetchImpl, CDN + 'game-status/android.json');
  validateGameStatus(latest, 'game-status/latest.json');
  validateGameStatus(android, 'game-status/android.json');
  const ops = JSON.parse(
    fs.readFileSync(path.join(import.meta.dirname, 'ops.json'), 'utf8')
  ) as {
    credentials: { name: string; expiresAt: string | null }[];
  };
  const warnings: string[] = [];
  for (const credential of ops.credentials)
    if (credential.expiresAt) {
      const days = credential.name === 'APPLE_CERTIFICATE' ? 30 : 14;
      if (
        new Date(credential.expiresAt).valueOf() - now.valueOf() <=
        days * 86400000
      )
        warnings.push(`${credential.name} expires within ${days} days`);
    }
  return warnings;
}

async function billing(fetchImpl: FetchImpl = fetch): Promise<string> {
  const lines = ['## Governance billing summary'];
  const token = process.env.CLOUDFLARE_API_TOKEN;
  const account = process.env.CLOUDFLARE_ACCOUNT_ID;
  const zone = process.env.CLOUDFLARE_ZONE_ID;
  if (token && account) {
    const now = new Date();
    const start = new Date(
      Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), 1)
    );
    const end = new Date(start);
    end.setUTCMonth(end.getUTCMonth() + 1);
    const graphql = async (
      query: string,
      variables: Record<string, string>
    ) => {
      const response = await fetchImpl(
        'https://api.cloudflare.com/client/v4/graphql',
        {
          method: 'POST',
          headers: {
            authorization: `Bearer ${token}`,
            'content-type': 'application/json'
          },
          body: JSON.stringify({ query, variables })
        }
      );
      const body = (await response.json().catch(() => null)) as {
        data?: unknown;
        errors?: unknown;
      } | null;
      if (!response.ok || body?.errors)
        throw new Error(
          body?.errors ? JSON.stringify(body.errors) : `HTTP ${response.status}`
        );
      return body?.data;
    };
    const variables = {
      account,
      start: start.toISOString(),
      end: end.toISOString()
    };
    const accountQueries = [
      [
        'R2 operations by bucket and action',
        `query($account: String!, $start: Time!, $end: Time!) {
          viewer { accounts(filter: {accountTag: $account}) {
            r2OperationsAdaptiveGroups(limit: 100, filter: {datetime_geq: $start, datetime_lt: $end}) {
              dimensions { actionType bucketName }
              sum { requests }
            }
          } }
        }`
      ],
      [
        'R2 storage by bucket',
        `query($account: String!, $start: Time!, $end: Time!) {
          viewer { accounts(filter: {accountTag: $account}) {
            r2StorageAdaptiveGroups(limit: 100, filter: {datetime_geq: $start, datetime_lt: $end}) {
              dimensions { bucketName }
              max { payloadSize }
            }
          } }
        }`
      ],
      [
        'Browser Rendering',
        `query($account: String!, $start: Time!, $end: Time!) {
          viewer { accounts(filter: {accountTag: $account}) {
            browserRenderingApiAdaptiveGroups(limit: 100, filter: {datetime_geq: $start, datetime_lt: $end}) { count }
          } }
        }`
      ]
    ] as const;
    for (const [label, query] of accountQueries) {
      try {
        const data = await graphql(query, variables);
        lines.push(`- Cloudflare ${label}: ${JSON.stringify(data ?? {})}`);
      } catch (error) {
        lines.push(
          `- Cloudflare ${label} unavailable: ${error instanceof Error ? error.message : String(error)}.`
        );
      }
    }
    if (zone) {
      try {
        const edge = await graphql(
          `
            query ($zone: String!, $start: Date!, $end: Date!) {
              viewer {
                zones(filter: { zoneTag: $zone }) {
                  httpRequests1dGroups(
                    limit: 31
                    filter: { date_geq: $start, date_lt: $end }
                  ) {
                    sum {
                      requests
                      bytes
                      cachedBytes
                    }
                  }
                }
              }
            }
          `,
          {
            zone,
            start: start.toISOString().slice(0, 10),
            end: end.toISOString().slice(0, 10)
          }
        );
        lines.push(
          `- Cloudflare edge hit-ratio data: ${JSON.stringify(edge ?? {})}`
        );
      } catch (error) {
        lines.push(
          `- Cloudflare edge hit-ratio unavailable: ${error instanceof Error ? error.message : String(error)}.`
        );
      }
    } else
      lines.push(
        '- Cloudflare edge hit-ratio skipped because CLOUDFLARE_ZONE_ID is missing.'
      );
  } else
    lines.push(
      '- Cloudflare billing skipped because CLOUDFLARE_API_TOKEN or CLOUDFLARE_ACCOUNT_ID is missing.'
    );
  const gh = process.env.GITHUB_TOKEN;
  const repo = process.env.GITHUB_REPOSITORY;
  if (gh && repo) {
    const month = new Date().toISOString().slice(0, 8) + '01';
    try {
      const authHeaders = {
        authorization: `Bearer ${gh}`,
        accept: 'application/vnd.github+json'
      };
      const maxRequests = 900;
      let requests = 0;
      let partialReason: string | undefined;
      const requestGitHub = async (url: string): Promise<Response | null> => {
        if (requests >= maxRequests) {
          partialReason = `request cap ${maxRequests} reached`;
          return null;
        }
        requests += 1;
        const response = await fetchImpl(url, { headers: authHeaders });
        const remaining = Number(response.headers.get('x-ratelimit-remaining'));
        if (Number.isFinite(remaining) && remaining < 25)
          partialReason = `GitHub rate limit nearly exhausted (${remaining} requests remaining)`;
        if (!response.ok) {
          partialReason =
            response.status === 403 || response.status === 429
              ? `GitHub rate limit response HTTP ${response.status}`
              : `GitHub billing endpoint returned HTTP ${response.status}`;
          return null;
        }
        return response;
      };
      let minutes = 0;
      let runPage = 1;
      let stop = false;
      for (; !stop;) {
        const response = await requestGitHub(
          `https://api.github.com/repos/${repo}/actions/runs?created=>=${month}&per_page=100&page=${runPage}`
        );
        if (!response) break;
        const body = (await response.json()) as {
          workflow_runs?: { id: number }[];
        };
        const runs = body.workflow_runs ?? [];
        for (const run of runs) {
          let jobPage = 1;
          for (; !stop;) {
            const timing = await requestGitHub(
              `https://api.github.com/repos/${repo}/actions/runs/${run.id}/jobs?per_page=100&page=${jobPage}`
            );
            if (!timing) {
              stop = true;
              break;
            }
            const jobs = (await timing.json()) as {
              jobs?: {
                started_at?: string;
                completed_at?: string;
                conclusion?: string | null;
                runner_name?: string | null;
                labels?: string[];
              }[];
            };
            const pageJobs = jobs.jobs ?? [];
            for (const job of pageJobs) {
              if (
                job.conclusion === 'skipped' ||
                !job.started_at ||
                !job.completed_at
              )
                continue;
              const duration =
                (new Date(job.completed_at).valueOf() -
                  new Date(job.started_at).valueOf()) /
                60000;
              if (!Number.isFinite(duration) || duration < 0) continue;
              const runner = [
                ...(job.labels ?? []),
                job.runner_name ?? ''
              ].join(' ');
              minutes +=
                duration *
                (/macos/i.test(runner) ? 10 : /windows/i.test(runner) ? 2 : 1);
            }
            if (pageJobs.length < 100) break;
            jobPage += 1;
          }
          if (partialReason) stop = true;
        }
        if (runs.length < 100 || partialReason) break;
        runPage += 1;
      }
      lines.push(
        `- GitHub Actions weighted minutes this month: ${minutes.toFixed(1)} (ubuntu 1x, windows 2x, macos 10x)${partialReason ? `; partial billing because ${partialReason}` : ''}. API requests: ${requests}.`
      );
    } catch (error) {
      lines.push(
        `- GitHub Actions billing skipped after transport failure: ${error instanceof Error ? error.message : String(error)}.`
      );
    }
  } else
    lines.push(
      '- GitHub Actions billing skipped because GITHUB_TOKEN or GITHUB_REPOSITORY is missing.'
    );
  return lines.join('\n');
}

export async function runProbe(
  args: string[],
  dependencies: {
    fetchImpl?: FetchImpl;
    runner?: CommandRunner;
    now?: Date;
  } = {}
): Promise<number> {
  const fetchImpl = dependencies.fetchImpl ?? fetch;
  const runner = dependencies.runner ?? defaultRunner;
  const strict = args.includes('--strict');
  const outputs: string[] = [];
  let failed = false;
  if (args.includes('--headers')) {
    const result = await probeHeaders(
      fetchImpl,
      await resolveHeaderTargets(fetchImpl)
    );
    for (const row of result.results)
      outputs.push(
        `- ${row.tier} ${row.url} GETx2 status=${row.status} CF-Cache-Status=${row.cacheStatus ?? 'missing'} Cache-Control=${row.cacheControl ?? 'missing'} Access-Control-Allow-Origin=${row.cors ?? 'missing'} Vary=${row.vary ?? 'missing'}`
      );
    outputs.push(...result.violations.map((line) => `WARNING: ${line}`));
    if (strict && result.violations.length) failed = true;
  }
  if (args.includes('--contracts')) {
    try {
      outputs.push(
        `Contracts passed for ${(await probeContracts(fetchImpl)).length} public JSON documents plus catalog payloads.`
      );
    } catch (error) {
      failed = true;
      outputs.push(
        `Contracts failed: ${error instanceof Error ? error.message : String(error)}`
      );
    }
  }
  const npmIndex = args.indexOf('--npm-compat');
  if (npmIndex >= 0) {
    const directory = args[npmIndex + 1];
    if (!directory) throw new Error('--npm-compat requires a directory');
    try {
      await verifyNpmCompatibility(directory, fetchImpl, runner);
      outputs.push('npm @bazaarplusplus/ui@latest compatibility passed.');
    } catch (error) {
      failed = true;
      outputs.push(
        `npm compatibility circuit breaker: ${error instanceof Error ? error.message : String(error)}`
      );
    }
  }
  if (args.includes('--freshness')) {
    try {
      const nowIndex = args.indexOf('--now');
      const warnings = await probeFreshness(
        dependencies.now ??
          parseDate(nowIndex >= 0 ? args[nowIndex + 1] : undefined),
        fetchImpl
      );
      outputs.push('Freshness passed.');
      outputs.push(...warnings.map((warning) => `WARNING: ${warning}`));
    } catch (error) {
      failed = true;
      outputs.push(
        `Freshness failed: ${error instanceof Error ? error.message : String(error)}`
      );
    }
  }
  if (args.includes('--cloudflare-drift')) {
    const result = await checkCloudflareDrift({
      fetchImpl,
      log: (line) => outputs.push(line)
    });
    if (result.drift.length) failed = true;
  }
  if (args.includes('--billing')) outputs.push(await billing(fetchImpl));
  console.log(outputs.join('\n'));
  return failed ? 1 : 0;
}

if (import.meta.main) {
  try {
    process.exitCode = await runProbe(process.argv.slice(2));
  } catch (error) {
    console.error(error instanceof Error ? error.message : String(error));
    process.exitCode = 2;
  }
}
