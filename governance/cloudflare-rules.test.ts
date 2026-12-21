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
