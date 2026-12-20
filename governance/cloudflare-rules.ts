import fs from 'node:fs';
import path from 'node:path';

export const CLOUDFLARE_API = 'https://api.cloudflare.com/client/v4';

type CdnEntry = {
  id: string;
  bucket: string;
  pattern: string;
  accessModel: string;
  cacheControl: string;
  edgeRule: string;
  retention: string;
};

type CdnRegistry = { domain: string; entries: CdnEntry[] };
export type FetchImpl = (url: string, init?: RequestInit) => Promise<Response>;

const root = path.resolve(import.meta.dirname, '..');

export function readCdnRegistry(): CdnRegistry {
  return JSON.parse(
    fs.readFileSync(path.join(root, 'governance/cdn.json'), 'utf8')
  ) as CdnRegistry;
}

function publicPrefix(
  pattern: string
): { path: string; exact: boolean } | null {
  const exact = !/[<{*]/.test(pattern);
  const prefix = pattern.split(/[<{*]/, 1)[0].replace(/\/+$/, '');
  return prefix ? { path: `/${prefix}${exact ? '' : '/'}`, exact } : null;
}

function expression(
  domain: string,
  target: { path: string; exact: boolean }
): string {
  const predicate = target.exact
    ? `http.request.uri.path eq "${target.path}"`
    : `starts_with(http.request.uri.path, "${target.path}")`;
  return `(http.host eq "${domain}" and ${predicate})`;
}

function publicEntries(registry: CdnRegistry): CdnEntry[] {
  return registry.entries.filter(
    (entry) =>
      entry.bucket === 'bazaarplusplus-public' &&
      entry.accessModel === 'public' &&
      publicPrefix(entry.pattern) !== null
  );
}

export function renderDesiredRules(registry = readCdnRegistry()) {
  const entries = publicEntries(registry);
  const cacheRules = entries.map((entry) => {
    const target = publicPrefix(entry.pattern);
    if (!target) throw new Error(`CDN entry ${entry.id} has no public prefix`);
    const noStore = entry.edgeRule === 'bypass-cache';
    return {
      ref: entry.id,
      description: `Governance ${entry.id}`,
      expression: expression(registry.domain, target),
      action: 'set_cache_settings',
      action_parameters: noStore
        ? { cache: false }
        : {
            cache: true,
            edge_ttl: { mode: 'respect_origin' }
          }
    };
  });
  const headerRules = entries.map((entry) => {
    const target = publicPrefix(entry.pattern);
    if (!target) throw new Error(`CDN entry ${entry.id} has no public prefix`);
    return {
      ref: entry.id,
      description: `Public CORS ${entry.id}`,
      expression: expression(registry.domain, target),
      action: 'rewrite',
      action_parameters: {
        headers: {
          'Access-Control-Allow-Origin': { operation: 'set', value: '*' },
          Vary: { operation: 'remove' }
        }
      }
    };
  });
  const lifecycle = registry.entries
    .filter((entry) => /^(?:14d|8d)/.test(entry.retention))
    .map((entry) => ({
      id: entry.id,
      enabled: true,
      conditions: {
        prefix: `${entry.pattern.split(/[<{*]/, 1)[0].replace(/\/+$/, '')}/`
      },
      deleteObjectsTransition: {
        condition: {
          type: 'Age',
          maxAge: Number.parseInt(entry.retention, 10) * 86400
        }
      }
    }));
  return {
    cache: { phase: 'http_request_cache_settings', rules: cacheRules },
    responseHeaders: {
      phase: 'http_response_headers_transform',
      rules: headerRules
    },
    lifecycle: {
      buckets: Object.fromEntries(
        [
          ...new Set(
            lifecycle.map((rule) => {
              const bucket = registry.entries.find(
                (entry) => entry.id === rule.id
              )?.bucket;
              if (!bucket)
                throw new Error(`lifecycle entry ${rule.id} has no bucket`);
              return bucket;
            })
          )
        ].map((bucket) => [
          bucket,
          {
            rules: lifecycle.filter(
              (rule) =>
                registry.entries.find((entry) => entry.id === rule.id)
                  ?.bucket === bucket
            )
          }
        ])
      )
    }
  };
}

function comparable(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(comparable);
  if (value && typeof value === 'object')
    return Object.fromEntries(
      Object.entries(value as Record<string, unknown>)
        .filter(([key]) => !['id', 'last_updated', 'version'].includes(key))
        .sort(([a], [b]) => a.localeCompare(b))
        .map(([key, item]) => [key, comparable(item)])
    );
  return value;
}

function comparableRules(value: unknown): unknown {
  if (
    value &&
    typeof value === 'object' &&
    Array.isArray((value as { rules?: unknown }).rules)
  )
    return { rules: (value as { rules: unknown[] }).rules };
  return value;
}

class CloudflareHttpError extends Error {
  readonly status: number;
  constructor(status: number, url: string) {
    super(`Cloudflare drift GET ${status} for ${url}`);
    this.status = status;
  }
}

async function getJson(
  url: string,
  token: string,
  fetchImpl: FetchImpl
): Promise<unknown> {
  const response = await fetchImpl(url, {
    headers: { authorization: `Bearer ${token}`, accept: 'application/json' }
  });
  const body = await response.json().catch(() => null);
  if (!response.ok) throw new CloudflareHttpError(response.status, url);
  return (body as { result?: unknown } | null)?.result ?? body;
}

export interface DriftOptions {
  zoneId?: string;
  accountId?: string;
  token?: string;
  fetchImpl?: FetchImpl;
  log?: (line: string) => void;
}

export interface DriftResult {
  skipped: string[];
  drift: string[];
  checked: string[];
}

export async function checkCloudflareDrift({
  zoneId = process.env.CLOUDFLARE_ZONE_ID,
  accountId = process.env.CLOUDFLARE_ACCOUNT_ID,
  token = process.env.CLOUDFLARE_API_TOKEN,
  fetchImpl = fetch,
  log = console.log
}: DriftOptions = {}): Promise<DriftResult> {
  const desired = renderDesiredRules();
  const result: DriftResult = { skipped: [], drift: [], checked: [] };
  if (!token) {
    result.skipped.push('CLOUDFLARE_API_TOKEN is not set');
    log('Cloudflare drift skipped: CLOUDFLARE_API_TOKEN is not set');
    return result;
  }
  if (zoneId) {
    for (const [name, phase, wanted] of [
      ['cache', 'http_request_cache_settings', desired.cache],
      [
        'response headers',
        'http_response_headers_transform',
        desired.responseHeaders
      ]
    ] as const) {
      const url = `${CLOUDFLARE_API}/zones/${zoneId}/rulesets/phases/${phase}/entrypoint`;
      try {
        const actual = await getJson(url, token, fetchImpl);
        result.checked.push(name);
        if (
          JSON.stringify(comparable(comparableRules(actual))) !==
          JSON.stringify(comparable(comparableRules(wanted)))
        )
          result.drift.push(`${name} rules differ from governance/cdn.json`);
      } catch (error) {
        if (
          error instanceof CloudflareHttpError &&
          [401, 403].includes(error.status)
        ) {
          result.skipped.push(`${name} read returned HTTP ${error.status}`);
          log(
            `Cloudflare ${name} drift skipped: optional token lacks read permission (HTTP ${error.status})`
          );
          continue;
        }
        result.drift.push(
          `${name} could not be read: ${error instanceof Error ? error.message : String(error)}`
        );
      }
    }
  } else {
    result.skipped.push('CLOUDFLARE_ZONE_ID is not set');
    log('Cloudflare zone rules drift skipped: CLOUDFLARE_ZONE_ID is not set');
  }
  if (accountId) {
    for (const [bucket, wanted] of Object.entries(desired.lifecycle.buckets)) {
      const url = `${CLOUDFLARE_API}/accounts/${accountId}/r2/buckets/${bucket}/lifecycle`;
      try {
        const actual = await getJson(url, token, fetchImpl);
        result.checked.push(`lifecycle ${bucket}`);
        if (
          JSON.stringify(comparable(comparableRules(actual))) !==
          JSON.stringify(comparable(comparableRules(wanted)))
        )
          result.drift.push(
            `lifecycle ${bucket} differs from governance/cdn.json`
          );
      } catch (error) {
        if (
          error instanceof CloudflareHttpError &&
          [401, 403].includes(error.status)
        ) {
          result.skipped.push(
            `lifecycle ${bucket} read returned HTTP ${error.status}`
          );
          log(
            `Cloudflare lifecycle ${bucket} drift skipped: optional token lacks read permission (HTTP ${error.status})`
          );
          continue;
        }
        result.drift.push(
          `lifecycle ${bucket} could not be read: ${error instanceof Error ? error.message : String(error)}`
        );
      }
    }
  } else {
    result.skipped.push('CLOUDFLARE_ACCOUNT_ID is not set');
    log('Cloudflare lifecycle drift skipped: CLOUDFLARE_ACCOUNT_ID is not set');
  }
  for (const line of result.drift) log(`Cloudflare drift: ${line}`);
  if (!result.drift.length)
    log(
      `Cloudflare drift check passed (${result.checked.join(', ') || 'no optional endpoints'})`
    );
  return result;
}

if (import.meta.main) {
  const result = await checkCloudflareDrift();
  process.exitCode = result.drift.length ? 1 : 0;
}
