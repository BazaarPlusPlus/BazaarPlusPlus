/// <reference types="vite/client" />
import { env } from 'cloudflare:test';
import { describe, expect, test } from 'vitest';

import apiReference from '../../docs/api-reference.md?raw';
import { ROUTES } from '../../src/http/routes';
import worker from '../../src/index';
import wranglerToml from '../../wrangler.toml?raw';

const queryPlansModules = import.meta.glob<string>('../query-plans.test.ts', {
  query: '?raw',
  import: 'default',
  eager: true
});

const srcModules = import.meta.glob<string>('../../src/**/*.ts', {
  query: '?raw',
  import: 'default',
  eager: true
});

const migrationFiles = Object.keys(
  import.meta.glob<string>('../../migrations-v6/*.sql', {
    query: '?raw',
    import: 'default',
    eager: true
  })
)
  .map((file) => file.split('/').at(-1) ?? file)
  .sort();

const RETIRED_VOCABULARY = [
  /\bBoundle\b/i,
  /\bRun artifact\b/i,
  /\bRun Bundle\b/i,
  /\bScreenshot upload\b/i
];

function extractWranglerBindings(toml: string): string[] {
  const names = new Set<string>();
  let section = '';
  for (const rawLine of toml.split('\n')) {
    const line = rawLine.replace(/#.*$/, '').trim();
    if (!line) continue;
    const secMatch = /^\[+([^\]]+)\]+$/.exec(line);
    if (secMatch) {
      section = secMatch[1].trim();
      continue;
    }
    const kv = /^([A-Za-z0-9_]+)\s*=\s*"([^"]*)"/.exec(line);
    if (!kv) continue;
    const [, key, value] = kv;
    if (section === 'vars') {
      names.add(key);
    } else if (
      (section === 'd1_databases' || section === 'r2_buckets') &&
      key === 'binding'
    ) {
      names.add(value);
    } else if (
      (section === 'ratelimits' || section === 'send_email') &&
      key === 'name'
    ) {
      names.add(value);
    }
  }
  return [...names].sort();
}

describe('server architecture contracts', () => {
  test('Env in src/env.ts is the sole Env declaration and covers every wrangler.toml binding and var', () => {
    const declarers = Object.entries(srcModules)
      .filter(([, source]) => /\b(?:interface|type)\s+Env\b/.test(source))
      .map(([file]) => file.replace(/^\.\.\/\.\.\//, ''))
      .sort();
    expect(declarers).toEqual(['src/env.ts']);

    const envSource = srcModules['../../src/env.ts'];
    expect(envSource).toBeDefined();
    const declaredProps = new Set(
      [...envSource.matchAll(/^\s+([A-Z][A-Z0-9_]+)\??\s*:/gm)].map(
        (match) => match[1]
      )
    );
    const missing = extractWranglerBindings(wranglerToml).filter(
      (binding) => !declaredProps.has(binding)
    );
    expect(missing).toEqual([]);
  });

  test('migrations-v6 files use strictly sequential 4-digit prefixes', () => {
    expect(migrationFiles.length).toBeGreaterThan(0);
    const expected = migrationFiles.map((_, idx) =>
      String(idx + 1).padStart(4, '0')
    );
    const actual = migrationFiles.map((file) => {
      const match = /^(\d{4})_[a-z0-9_]+\.sql$/.exec(file);
      expect(match, `Invalid migration filename: ${file}`).not.toBeNull();
      return match?.[1] ?? '';
    });
    expect(actual).toEqual(expected);
  });

  test('every route in ROUTES is documented in docs/api-reference.md', () => {
    const missing = ROUTES.filter(
      (route) =>
        !apiReference.includes(`${route.method} ${route.path}`) &&
        !apiReference.includes(`\`${route.path}\``)
    ).map((route) => `${route.method} ${route.path}`);
    expect(missing).toEqual([]);
  });

  test('retired vocabulary does not appear in src/ or docs/api-reference.md', () => {
    const hits: string[] = [];
    for (const [file, source] of [
      ...Object.entries(srcModules),
      ['docs/api-reference.md', apiReference]
    ]) {
      for (const pattern of RETIRED_VOCABULARY) {
        if (pattern.test(source)) {
          hits.push(`${file.replace(/^\.\.\/\.\.\//, '')}: ${pattern.source}`);
        }
      }
    }
    expect(hits).toEqual([]);
  });

  test('every protected route authenticates before touching storage or parsing', async () => {
    const protectedRoutes = ROUTES.filter(
      (route) => 'auth' in route && route.auth !== undefined
    );
    expect(protectedRoutes.length).toBeGreaterThan(0);

    const poisonedEnv = {
      ...env,
      DB: new Proxy(
        {},
        {
          get() {
            throw new Error('DB accessed before authentication');
          }
        }
      ),
      BUNDLE_BUCKET: new Proxy(
        {},
        {
          get() {
            throw new Error('R2 accessed before authentication');
          }
        }
      )
    } as unknown as Cloudflare.Env;

    for (const route of protectedRoutes) {
      const response = await worker.fetch(
        new Request(
          `https://mod-api-v6.bazaarplusplus.com${route.path}?bad_param=1`,
          { method: route.method }
        ),
        poisonedEnv
      );
      expect(
        response.status,
        `${route.method} ${route.path} should reject missing auth before parsing/storage`
      ).toBe(401);
    }
  });

  test('rate-limited public routes invoke their rate limiter before parsing or storage', async () => {
    const poisonedEnv = {
      ...env,
      DB: new Proxy(
        {},
        {
          get() {
            throw new Error('DB accessed before rate limit');
          }
        }
      ),
      BUNDLE_BUCKET: new Proxy(
        {},
        {
          get() {
            throw new Error('R2 accessed before rate limit');
          }
        }
      ),
      GHOST_BATTLE_RATE_LIMITER: { limit: async () => ({ success: false }) },
      BUNDLE_UPLOAD_RATE_LIMITER: { limit: async () => ({ success: false }) },
      ACCOUNT_RATE_LIMITER: { limit: async () => ({ success: false }) },
      PUSH_RATE_LIMITER: { limit: async () => ({ success: false }) },
      GHOST_INBOX_RATE_LIMITER: { limit: async () => ({ success: false }) }
    } as unknown as Cloudflare.Env;

    const ghostRes = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles?invalid_query=1'
      ),
      poisonedEnv
    );
    expect(ghostRes.status).toBe(429);

    const sessionRes = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles/session',
        {
          method: 'POST',
          headers: { 'Content-Type': 'text/plain' },
          body: 'invalid'
        }
      ),
      poisonedEnv
    );
    expect(sessionRes.status).toBe(429);

    const uploadRes = await worker.fetch(
      new Request('https://mod-api-v6.bazaarplusplus.com/bundles', {
        method: 'POST',
        headers: { 'Content-Type': 'text/plain' },
        body: 'invalid'
      }),
      poisonedEnv
    );
    expect(uploadRes.status).toBe(429);

    const inboxRes = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles/inbox?bad=1'
      ),
      poisonedEnv
    );
    expect(inboxRes.status).toBe(429);

    const resolveRes = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles/resolve',
        {
          method: 'POST',
          headers: { 'Content-Type': 'text/plain' },
          body: 'invalid'
        }
      ),
      poisonedEnv
    );
    expect(resolveRes.status).toBe(429);

    const pushPostRes = await worker.fetch(
      new Request('https://mod-api-v6.bazaarplusplus.com/push/register', {
        method: 'POST',
        headers: { 'Content-Type': 'text/plain' },
        body: 'invalid'
      }),
      poisonedEnv
    );
    expect(pushPostRes.status).toBe(429);

    const pushDeleteRes = await worker.fetch(
      new Request('https://mod-api-v6.bazaarplusplus.com/push/register', {
        method: 'DELETE',
        headers: { 'Content-Type': 'text/plain' },
        body: 'invalid'
      }),
      poisonedEnv
    );
    expect(pushDeleteRes.status).toBe(429);

    const pollPostRes = await worker.fetch(
      new Request('https://mod-api-v6.bazaarplusplus.com/push/poll/register', {
        method: 'POST',
        headers: { 'Content-Type': 'text/plain' },
        body: 'invalid'
      }),
      poisonedEnv
    );
    expect(pollPostRes.status).toBe(429);

    const pollDeleteRes = await worker.fetch(
      new Request('https://mod-api-v6.bazaarplusplus.com/push/poll/register', {
        method: 'DELETE',
        headers: { 'Content-Type': 'text/plain' },
        body: 'invalid'
      }),
      poisonedEnv
    );
    expect(pollDeleteRes.status).toBe(429);

    const pollInboxRes = await worker.fetch(
      new Request(
        'https://mod-api-v6.bazaarplusplus.com/ghost-battles/inbox/poll?bad=1'
      ),
      poisonedEnv
    );
    expect(pollInboxRes.status).toBe(429);
  });

  test('query-plans.test.ts inspects recorded D1 queries from live handlers for SELECT plans, never hardcoded SQL literals', () => {
    const queryPlansTest = queryPlansModules['../query-plans.test.ts'];
    expect(queryPlansTest).toBeDefined();
    expect(queryPlansTest).not.toMatch(
      /\bawait\s+plan\s*\(\s*\{\s*sql:\s*[`'"]\s*SELECT\b/i
    );
  });
});
