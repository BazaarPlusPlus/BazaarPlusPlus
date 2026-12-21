import { expect, test } from 'vite-plus/test';
import {
  assertRegisteredCdnUrl,
  findUnregisteredCdnUrls,
  hasReusableConcurrency,
  validateGovernance
} from './check.ts';
import { resolveCdnPolicy } from './cdn-policy.ts';

test('the complete governance registry and workflow bijection pass the offline static gate', () => {
  expect(() => validateGovernance()).not.toThrow();
});

test('CDN policy resolves the five tiers and rejects unknown public prefixes', () => {
  expect(
    resolveCdnPolicy(
      'bazaarplusplus-public',
      'card-art/0123456789abcdef0123.webp'
    )?.tier
  ).toBe('T1');
  expect(
    resolveCdnPolicy('bazaarplusplus-public', 'installer/6.1.2/windows/app.exe')
      ?.tier
  ).toBe('T2');
  expect(
    resolveCdnPolicy('bazaarplusplus-public', 'installer/latest.json')?.tier
  ).toBe('T3a');
  expect(
    resolveCdnPolicy('bazaarplusplus-public', 'metrics/v6/heroes/latest.json')
      ?.tier
  ).toBe('T3b');
  expect(
    resolveCdnPolicy(
      'bazaarplusplus-public',
      'installer/candidates/6.1.2/build/app.exe'
    )?.tier
  ).toBe('T4');
  expect(resolveCdnPolicy('bazaarplusplus-game-libs', 'apk/a.apk')?.tier).toBe(
    'T5'
  );
  expect(
    resolveCdnPolicy('bazaarplusplus-public', 'unknown/private.bin')
  ).toBeUndefined();
});

test('CDN URL scan accepts existing registry paths and fails unknown prefixes', () => {
  expect(() =>
    findUnregisteredCdnUrls(['release/fixtures/latest/android-aarch64.json'])
  ).not.toThrow();
  expect(() =>
    findUnregisteredCdnUrls(['governance/governance.test.ts'])
  ).not.toThrow();
  expect(() =>
    assertRegisteredCdnUrl('fixture.ts', 'unregistered/file.bin')
  ).toThrow(/unregistered CDN URL prefix/);
});

test('reusable concurrency requires at least one reusable workflow target', () => {
  expect(hasReusableConcurrency('name: standalone workflow')).toBe(false);
});
