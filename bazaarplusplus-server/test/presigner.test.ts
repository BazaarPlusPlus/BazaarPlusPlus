import { createHash, createHmac } from 'node:crypto';
import { env } from 'cloudflare:test';
import { describe, expect, test, vi } from 'vitest';

import { createBundleDownloadSigner, signDownloadPage } from '../src/presigner';

function recordingSigner() {
  const calls: Array<{ objectKey: string; issuedAtMs: number }> = [];
  return {
    calls,
    sign: vi.fn(async (objectKey: string, issuedAtMs: number) => {
      calls.push({ objectKey, issuedAtMs });
      return {
        url: `https://signed.test/${objectKey}`,
        expiresAtMs: issuedAtMs + 604_800_000
      };
    })
  };
}

describe('Bundle download presigner adapters', () => {
  test('signs each distinct page key once while preserving input alignment', async () => {
    const signer = recordingSigner();
    const first = 'bundles/2026-08-02/01J00000000000000000000803.bundle';
    const second = 'bundles/2026-08-02/01J00000000000000000000804.bundle';
    const downloads = await signDownloadPage(
      signer,
      [first, second, first],
      2_000,
      'failed'
    );

    expect(signer.calls).toEqual([
      { objectKey: first, issuedAtMs: 2_000 },
      { objectKey: second, issuedAtMs: 2_000 }
    ]);
    expect(downloads).toHaveLength(3);
    expect(downloads[0]).toEqual(downloads[2]);
    expect(downloads[0].url).toContain(first);
    expect(downloads[1].url).toContain(second);
  });
});

test('a cold download page derives one signing key and preserves signatures across UTC dates', async () => {
  const signer = createBundleDownloadSigner(env);
  const keys = Array.from(
    { length: 50 },
    (_, index) =>
      `bundles/2026-08-02/01J${String(index).padStart(23, '0')}.bundle`
  );
  for (const issuedAt of [1_785_715_199_000, 1_785_715_200_000]) {
    const sign = vi.spyOn(crypto.subtle, 'sign');
    try {
      const actual = await signDownloadPage(signer, keys, issuedAt, 'failed');
      expect(actual).toHaveLength(keys.length);
      for (const [i, download] of actual.entries()) {
        verifySignature(
          download.url,
          keys[i],
          issuedAt === 1_785_715_199_000
            ? '20260802T235959Z'
            : '20260803T000000Z',
          604800
        );
      }
      expect(sign).toHaveBeenCalledTimes(keys.length + 4);
    } finally {
      sign.mockRestore();
    }
  }
});

test('an empty download page performs no signing', async () => {
  const signer = recordingSigner();
  expect(await signDownloadPage(signer, [], 1_000, 'failed')).toEqual([]);
  expect(signer.calls).toEqual([]);
});

test('a later signing failure retains the page error contract', async () => {
  const signer = recordingSigner();
  signer.sign.mockResolvedValueOnce({
    url: 'https://signed.test/first',
    expiresAtMs: 1_000
  });
  signer.sign.mockRejectedValueOnce(new Error('later signature failed'));
  await expect(
    signDownloadPage(signer, ['first', 'second'], 1_000, 'page failed')
  ).rejects.toMatchObject({
    status: 503,
    code: 'storage_unavailable',
    message: 'page failed'
  });
});

test('supports bounded shorter TTLs and rejects out-of-range TTLs', async () => {
  const signer = createBundleDownloadSigner(env);
  const key = 'bundles/2026-08-02/01J00000000000000000000805.bundle';
  const issuedAt = 1_785_715_200_000;
  const signed = await signer.sign(key, issuedAt, 900);
  expect(signed.expiresAtMs).toBe(issuedAt + 900_000);
  expect(new URL(signed.url).searchParams.get('X-Amz-Expires')).toBe('900');

  await expect(signer.sign(key, issuedAt, 0)).rejects.toThrow();
  await expect(signer.sign(key, issuedAt, 604_801)).rejects.toThrow();
});

function verifySignature(url: string, key: string, date: string, ttl: number) {
  const host = `bazaarplusplus-bundle-v6.${env.R2_ACCOUNT_ID}.r2.cloudflarestorage.com`;
  const scope = date.slice(0, 8) + '/auto/s3/aws4_request';
  const credential = env.R2_PRESIGN_ACCESS_KEY_ID + '/' + scope;
  const query = `X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential=${encodeURIComponent(credential)}&X-Amz-Date=${date}&X-Amz-Expires=${ttl}&X-Amz-SignedHeaders=host`;
  const canonical = `GET\n/${key}\n${query}\nhost:${host}\n\nhost\nUNSIGNED-PAYLOAD`;
  let signingKey = Buffer.from('AWS4' + env.R2_PRESIGN_SECRET_ACCESS_KEY);
  for (const part of scope.split('/'))
    signingKey = createHmac('sha256', signingKey).update(part).digest();
  const hash = createHash('sha256').update(canonical).digest('hex');
  const signature = createHmac('sha256', signingKey)
    .update(`AWS4-HMAC-SHA256\n${date}\n${scope}\n${hash}`)
    .digest('hex');
  const parsed = new URL(url);
  expect(parsed.origin + parsed.pathname).toBe(`https://${host}/${key}`);
  const expected = new URLSearchParams(query);
  expected.set('X-Amz-Signature', signature);
  expected.sort();
  parsed.searchParams.sort();
  expect([...parsed.searchParams]).toEqual([...expected]);
}

const validKey = 'bundles/2026-08-02/01J00000000000000000000803.bundle';
test('forwards a custom TTL to both primed and concurrent signatures', async () => {
  const keys = [validKey, validKey.replace('803', '804')];
  const downloads = await signDownloadPage(
    createBundleDownloadSigner(env),
    keys,
    Date.UTC(2026, 7, 2, 12, 34, 56),
    'failed',
    371
  );
  expect(downloads).toHaveLength(2);
  downloads.forEach(({ url }, i) =>
    verifySignature(url, keys[i], '20260802T123456Z', 371)
  );
});
test.each([
  ['bundles/../../x', 1000],
  [validKey, -1],
  [validKey, 1.5]
] as const)('rejects key %s or signing time %s', async (key, time) => {
  await expect(createBundleDownloadSigner(env).sign(key, time)).rejects.toThrow(
    'R2 object key or signing time is invalid'
  );
});
test.each([
  'R2_ACCOUNT_ID',
  'R2_PRESIGN_ACCESS_KEY_ID',
  'R2_PRESIGN_SECRET_ACCESS_KEY'
] as const)('requires %s', (name) => {
  expect(() => createBundleDownloadSigner({ ...env, [name]: '' })).toThrow(
    'R2 presigner configuration is invalid'
  );
  expect(() =>
    createBundleDownloadSigner({ ...env, [name]: undefined })
  ).toThrow();
});
