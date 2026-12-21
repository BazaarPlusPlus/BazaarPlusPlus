import { expect, test } from 'vite-plus/test';
import {
  checkCloudflareDrift,
  renderDesiredRules
} from './cloudflare-rules.ts';

test('Cloudflare desired rules are derived from public CDN entries', () => {
  const desired = renderDesiredRules({
    domain: 'cdn.example.test',
    entries: [
      {
        id: 'exact',
        bucket: 'bazaarplusplus-public',
        pattern: 'installer/latest.json',
        accessModel: 'public',
        cacheControl: 'public',
        edgeRule: 'respect-origin',
        retention: 'managed'
      },
      {
        id: 'candidates',
        bucket: 'bazaarplusplus-public',
        pattern: 'installer/candidates/**',
        accessModel: 'public',
        cacheControl: 'no-store',
        edgeRule: 'bypass-cache',
        retention: '14d lifecycle'
      },
      {
        id: 'other-bucket',
        bucket: 'site',
        pattern: 'assets/**',
        accessModel: 'public',
        cacheControl: 'public',
        edgeRule: 'respect-origin',
        retention: 'managed'
      }
    ]
  });
  expect(desired.cache.rules.map((rule) => rule.expression)).toContain(
    '(http.host eq "cdn.example.test" and http.request.uri.path eq "/installer/latest.json")'
  );
  expect(desired.cache.rules.map((rule) => rule.ref)).not.toContain(
    'other-bucket'
  );
  expect(
    desired.lifecycle.buckets['bazaarplusplus-public'].rules[0]
      .deleteObjectsTransition.condition
  ).toEqual({ type: 'Age', maxAge: 1209600 });
});

test('optional Cloudflare read permissions degrade to skipped drift checks', async () => {
  const result = await checkCloudflareDrift({
    zoneId: 'zone',
    accountId: 'account',
    token: 'token',
    fetchImpl: async () => new Response('{}', { status: 403 }),
    log: () => {}
  });
  expect(result.drift).toEqual([]);
  expect(result.skipped.length).toBeGreaterThan(0);
});

test('lifecycle drift ignores default multipart abort rules and rule id names while catching retention drift', async () => {
  const desired = renderDesiredRules();
  const responses = new Map<string, unknown>([
    ['/http_request_cache_settings/entrypoint', desired.cache],
    ['/http_response_headers_transform/entrypoint', desired.responseHeaders],
    [
      '/r2/buckets/bazaarplusplus-public/lifecycle',
      {
        rules: [
          {
            id: 'Default Multipart Abort Rule',
            enabled: true,
            conditions: {},
            abortMultipartUploadsTransition: {
              condition: { type: 'Age', maxAge: 604800 }
            }
          },
          {
            id: 'installer-candidates-retention',
            enabled: true,
            conditions: { prefix: 'installer/candidates/' },
            deleteObjectsTransition: {
              condition: { type: 'Age', maxAge: 1209600 }
            }
          }
        ]
      }
    ],
    [
      '/r2/buckets/bazaarplusplus-bundle-v6/lifecycle',
      {
        rules: [
          {
            id: 'Default Multipart Abort Rule',
            enabled: true,
            conditions: {},
            abortMultipartUploadsTransition: {
              condition: { type: 'Age', maxAge: 604800 }
            }
          },
          {
            id: 'v6-bundle-retention',
            enabled: true,
            conditions: { prefix: 'bundles/' },
            deleteObjectsTransition: {
              condition: { type: 'Age', maxAge: 691200 }
            }
          }
        ]
      }
    ]
  ]);
  const clean = await checkCloudflareDrift({
    zoneId: 'zone',
    accountId: 'account',
    token: 'token',
    fetchImpl: async (url) => {
      const match = [...responses.entries()].find(([suffix]) =>
        url.endsWith(suffix)
      );
      return new Response(JSON.stringify({ result: match?.[1] ?? {} }), {
        status: 200
      });
    },
    log: () => {}
  });
  expect(clean.drift).toEqual([]);
  expect(clean.checked).toEqual([
    'cache',
    'response headers',
    'lifecycle bazaarplusplus-public',
    'lifecycle bazaarplusplus-bundle-v6'
  ]);

  responses.set('/r2/buckets/bazaarplusplus-bundle-v6/lifecycle', {
    rules: [
      {
        id: 'v6-bundle-retention',
        enabled: true,
        conditions: { prefix: 'bundles/' },
        deleteObjectsTransition: {
          condition: { type: 'Age', maxAge: 691200 }
        }
      },
      {
        id: 'accidental-state-delete',
        enabled: true,
        conditions: { prefix: 'analyzer-state/' },
        deleteObjectsTransition: {
          condition: { type: 'Age', maxAge: 691200 }
        }
      }
    ]
  });
  const drifted = await checkCloudflareDrift({
    zoneId: 'zone',
    accountId: 'account',
    token: 'token',
    fetchImpl: async (url) => {
      const match = [...responses.entries()].find(([suffix]) =>
        url.endsWith(suffix)
      );
      return new Response(JSON.stringify({ result: match?.[1] ?? {} }), {
        status: 200
      });
    },
    log: () => {}
  });
  expect(drifted.drift).toEqual([
    'lifecycle bazaarplusplus-bundle-v6 differs from governance/cdn.json'
  ]);
});
