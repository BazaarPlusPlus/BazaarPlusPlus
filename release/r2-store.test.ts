import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { once } from 'node:events';
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { gzipSync } from 'node:zlib';
import { expect, test, vi } from 'vite-plus/test';
import {
  CLOUDFLARE_API,
  copyImmutable,
  createR2BucketAdmin,
  createR2Store,
  R2_SINGLE_PUT_LIMIT,
  credentialsFromApiToken,
  putImmutableFile,
  putReplaceable,
  parseR2ListXml,
  r2StoreFromApiToken,
  r2StoreFromEnvironment
} from './r2-store.ts';
import type { FetchImpl, StoredObjectHead } from './r2-store.ts';

const credentials = {
  accountId: 'a'.repeat(32),
  accessKeyId: 'test-access',
  secretAccessKey: 'test-secret',
  now: () => new Date('2026-09-19T00:00:00.000Z')
};

const sha256 = (value: string | NodeJS.ArrayBufferView) =>
  crypto.createHash('sha256').update(value).digest('hex');
const verifyResponse = (
  result: { id?: string; status: string } | null,
  { status = 200, success = true } = {}
) => new Response(JSON.stringify({ success, errors: [], result }), { status });
const uniqueToken = () => `token-${crypto.randomUUID()}`;

test('the S3 pair is the verified token id and the SHA-256 of the token value', async () => {
  const token = uniqueToken();
  const id = 'b'.repeat(32);
  const fetchImpl = vi.fn<FetchImpl>(async () =>
    verifyResponse({ id, status: 'active' })
  );
  const derived = await credentialsFromApiToken({
    token: ` ${token} `,
    accountId: 'A'.repeat(32),
    fetchImpl
  });
  expect(derived).toEqual({
    accountId: 'a'.repeat(32),
    accessKeyId: id,
    secretAccessKey: sha256(token)
  });
  const [url, request] = fetchImpl.mock.calls[0]!;
  expect(url).toBe(
    `${CLOUDFLARE_API}/accounts/${'a'.repeat(32)}/tokens/verify`
  );
  expect(request.headers.authorization).toBe(`Bearer ${token}`);
  expect(request.redirect).toBe('error');
  await credentialsFromApiToken({
    token,
    accountId: 'a'.repeat(32),
    fetchImpl
  });
  expect(fetchImpl).toHaveBeenCalledTimes(1);
  await credentialsFromApiToken({
    token,
    accountId: 'b'.repeat(32),
    fetchImpl
  });
  expect(fetchImpl).toHaveBeenCalledTimes(2);
  expect(fetchImpl.mock.calls[1]![0]).toBe(
    `${CLOUDFLARE_API}/accounts/${'b'.repeat(32)}/tokens/verify`
  );
});

test('ListObjectsV2 XML decodes escaped keys and continuation tokens', () => {
  expect(
    parseR2ListXml(
      '<ListBucketResult><IsTruncated>true</IsTruncated>' +
        '<NextContinuationToken>next&amp;&lt;token</NextContinuationToken>' +
        '<Contents><Key>card-art/a&amp;b&lt;c.webp</Key><Size>42</Size>' +
        '<LastModified>2026-09-19T00:00:00.000Z</LastModified></Contents>' +
        '</ListBucketResult>'
    )
  ).toEqual({
    objects: [
      {
        key: 'card-art/a&b<c.webp',
        size: 42,
        lastModified: new Date('2026-09-19T00:00:00.000Z')
      }
    ],
    isTruncated: true,
    nextContinuationToken: 'next&<token'
  });
});

test('ListObjectsV2 signs the bucket root and canonical query separately', async () => {
  const fetchImpl = vi.fn<FetchImpl>(
    async () =>
      new Response(
        '<ListBucketResult><IsTruncated>false</IsTruncated>' +
          '<Contents><Key>a&amp;b</Key><Size>3</Size></Contents></ListBucketResult>',
        { status: 200 }
      )
  );
  const admin = createR2BucketAdmin({
    ...credentials,
    bucket: 'test-bucket',
    fetchImpl
  });
  await expect(
    admin.list({ prefix: 'card-art/', continuationToken: 'a&b' })
  ).resolves.toMatchObject({
    objects: [{ key: 'a&b', size: 3 }],
    isTruncated: false
  });
  const [url, request] = fetchImpl.mock.calls[0]!;
  expect(url).toContain(
    `https://${credentials.accountId}.r2.cloudflarestorage.com/test-bucket/?continuation-token=${['a', '%26', 'b'].join('')}&list-type=2&prefix=card-art%2F`
  );
  expect(request.headers.authorization).toMatch(
    /SignedHeaders=host;x-amz-content-sha256;x-amz-date/
  );
  expect(request.headers.authorization).not.toContain('a%26b');
});

test('a token-backed store signs requests with the derived pair after one verify call', async () => {
  const token = uniqueToken();
  const id = 'c'.repeat(32);
  const fetchImpl = vi.fn<FetchImpl>(async (url) =>
    url.startsWith(CLOUDFLARE_API)
      ? verifyResponse({ id, status: 'active' })
      : new Response('', { status: 404 })
  );
  const store = r2StoreFromApiToken({
    token,
    accountId: credentials.accountId,
    bucket: 'bazaarplusplus-game-libs',
    fetchImpl,
    now: credentials.now
  });
  expect(fetchImpl).not.toHaveBeenCalled();
  expect(await store.head('game-libs/missing.json')).toBeNull();
  expect(await store.head('game-libs/other.json')).toBeNull();
  const requests = fetchImpl.mock.calls.filter(
    ([url]) => !url.startsWith(CLOUDFLARE_API)
  );
  expect(fetchImpl.mock.calls.length - requests.length).toBe(1);
  expect(requests[0]![0]).toBe(
    `https://${credentials.accountId}.r2.cloudflarestorage.com/bazaarplusplus-game-libs/game-libs/missing.json`
  );
  expect(requests[0]![1].headers.authorization).toMatch(
    new RegExp(`Credential=${id}/20260919/auto/s3/aws4_request`)
  );
  expect(requests[0]![1].headers.authorization).not.toContain(token);
  expect(requests[0]![1].headers.authorization).not.toContain(sha256(token));
});

test('derivation refuses an empty token, a malformed account id and a bad bucket before any request', async () => {
  const fetchImpl = vi.fn();
  for (const token of ['', '   ', undefined])
    await expect(
      credentialsFromApiToken({
        token,
        accountId: credentials.accountId,
        fetchImpl
      })
    ).rejects.toThrow(/CLOUDFLARE_API_TOKEN is empty/);
  for (const accountId of ['', 'abc', 'g'.repeat(32), 'a'.repeat(31)])
    await expect(
      credentialsFromApiToken({ token: 'token', accountId, fetchImpl })
    ).rejects.toThrow(/CLOUDFLARE_ACCOUNT_ID must be/);
  expect(() =>
    r2StoreFromApiToken({
      token: 'token',
      accountId: credentials.accountId,
      bucket: 'Bad_Bucket',
      fetchImpl
    })
  ).toThrow(/Invalid R2 bucket/);
  expect(() => r2StoreFromEnvironment({})).toThrow(
    /CLOUDFLARE_API_TOKEN and CLOUDFLARE_ACCOUNT_ID/
  );
  expect(() =>
    r2StoreFromEnvironment({
      CLOUDFLARE_API_TOKEN: 'token',
      CLOUDFLARE_ACCOUNT_ID: 'short'
    })
  ).toThrow(/CLOUDFLARE_ACCOUNT_ID must be/);
  expect(fetchImpl).not.toHaveBeenCalled();
});

test('a rejected, malformed or inactive verification fails the request and is retried next time', async () => {
  const accountId = credentials.accountId;
  const cases = [
    [
      verifyResponse(null, { status: 401, success: false }),
      /Cloudflare rejected CLOUDFLARE_API_TOKEN: HTTP 401; it must be an Account API Token/
    ],
    [new Response('not json', { status: 500 }), /HTTP 500/],
    [verifyResponse({ status: 'active' }), /returned no token id/],
    [
      verifyResponse({ id: 'd'.repeat(32), status: 'expired' }),
      /is expired, not active/
    ]
  ];
  for (const [response, pattern] of cases) {
    const token = uniqueToken();
    const fetchImpl = vi
      .fn()
      .mockResolvedValueOnce(response)
      .mockResolvedValueOnce(
        verifyResponse({ id: 'e'.repeat(32), status: 'active' })
      )
      .mockResolvedValue(new Response('', { status: 404 }));
    const store = r2StoreFromApiToken({ token, accountId, fetchImpl });
    await expect(store.head('latest.json')).rejects.toThrow(pattern);
    expect(await store.head('latest.json')).toBeNull();
    expect(
      fetchImpl.mock.calls.filter(([url]) => url.startsWith(CLOUDFLARE_API))
    ).toHaveLength(2);
  }
});

test('a verification that fails in transport reports every cause, not the token', async () => {
  const token = uniqueToken();
  const refused = (address: string) =>
    Object.assign(new Error(`connect ECONNREFUSED ${address}:443`), {
      code: 'ECONNREFUSED',
      syscall: 'connect',
      address,
      port: 443
    });
  const fetchImpl = vi.fn().mockRejectedValue(
    new TypeError('fetch failed', {
      cause: new AggregateError(
        [refused('104.19.192.29'), refused('2606:4700::6813:c01d')],
        ''
      )
    })
  );
  const store = r2StoreFromApiToken({
    token,
    accountId: credentials.accountId,
    fetchImpl
  });
  const message = await store
    .head('latest.json')
    .catch((error) => error.message);
  expect(message).toBe(
    'Cloudflare token verification failed: TypeError: fetch failed <- AggregateError:  [' +
      'Error: connect ECONNREFUSED 104.19.192.29:443 (code=ECONNREFUSED syscall=connect address=104.19.192.29 port=443); ' +
      'Error: connect ECONNREFUSED 2606:4700::6813:c01d:443 (code=ECONNREFUSED syscall=connect address=2606:4700::6813:c01d port=443)]'
  );
  expect(message).not.toContain(token);
});

test('a verification error that quotes the authorization header is redacted', async () => {
  const token = uniqueToken();
  const fetchImpl = vi
    .fn()
    .mockRejectedValue(
      new TypeError(
        `Headers.append: "Bearer ${token}" is an invalid header value.`
      )
    );
  const store = r2StoreFromApiToken({
    token,
    accountId: credentials.accountId,
    fetchImpl
  });
  const message = await store
    .head('latest.json')
    .catch((error) => error.message);
  expect(message).toBe(
    'Cloudflare token verification failed: TypeError: Headers.append: "Bearer <token>" is an invalid header value.'
  );
});

test('R2 writes are signed and always carry the conditional precondition', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValue(new Response(null, { status: 200 }));
  const store = createR2Store({ ...credentials, fetchImpl });
  await store.put('latest.json', Buffer.from('{}'), {
    ifMatch: '"previous-etag"',
    contentType: 'application/json'
  });
  const [url, request] = fetchImpl.mock.calls[0];
  expect(url).toBe(
    `https://${credentials.accountId}.r2.cloudflarestorage.com/bazaarplusplus-public/installer/latest.json`
  );
  expect(request.headers['if-match']).toBe('"previous-etag"');
  expect(request.headers['x-amz-date']).toBe('20260919T000000Z');
  expect(request.headers.authorization).toMatch(
    /Credential=test-access\/20260919\/auto\/s3\/aws4_request/
  );
  expect(request.headers.authorization).toContain('if-match');
  expect(request.headers.authorization).not.toContain(
    credentials.secretAccessKey
  );
  expect(request.redirect).toBe('error');
  await expect(store.put('latest.json', Buffer.from('{}'))).rejects.toThrow(
    /conditional/
  );
  await expect(
    store.put('latest.json', Buffer.from('{}'), {
      ifMatch: 'etag',
      ifNoneMatch: true
    })
  ).rejects.toThrow(/conditional/);
});

test('public R2 writes receive the five-tier cache policy and private writes do not', async () => {
  const fetchImpl = vi
    .fn<FetchImpl>()
    .mockResolvedValue(new Response(null, { status: 200 }));
  const store = createR2Store({ ...credentials, prefix: '', fetchImpl });
  const expected = new Map([
    [`card-art/${'a'.repeat(20)}.webp`, 'public, max-age=31536000, immutable'],
    ['card-art/fx-a.json', 'public, max-age=31536000, immutable'],
    ['card-art/text-a.json', 'public, max-age=31536000, immutable'],
    ['card-art/encounters-a.json', 'public, max-age=31536000, immutable'],
    [
      'installer/managed/chunks/aa/chunk.deflate',
      'public, max-age=31536000, immutable'
    ],
    ['installer/android/interop/a.zip', 'public, max-age=31536000, immutable'],
    ['installer/6.1.2/windows/app.exe', 'public, max-age=31536000, immutable'],
    [
      'installer/latest.json',
      'public, max-age=60, s-maxage=60, stale-while-revalidate=300'
    ],
    [
      'installer/latest/platform.json',
      'public, max-age=60, s-maxage=60, stale-while-revalidate=300'
    ],
    [
      'game-status/latest.json',
      'public, max-age=60, s-maxage=60, stale-while-revalidate=300'
    ],
    [
      'card-art/index.json',
      'public, max-age=600, s-maxage=3600, stale-while-revalidate=3600'
    ],
    [
      'mod-data/voice-lines.json',
      'public, max-age=300, s-maxage=1800, stale-while-revalidate=3600'
    ],
    ['installer/candidates/6.1.2/build/file.exe', 'no-store']
  ]);
  for (const key of expected.keys())
    await store.put(key, Buffer.from('{}'), { ifNoneMatch: true });
  expect(
    fetchImpl.mock.calls.map(([, request]) => request.headers['cache-control'])
  ).toEqual([...expected.values()]);
  expect(fetchImpl.mock.calls[0]![1].headers.authorization).toContain(
    'cache-control'
  );

  const privateFetch = vi
    .fn<FetchImpl>()
    .mockResolvedValue(new Response(null, { status: 200 }));
  const privateStore = createR2Store({
    ...credentials,
    bucket: 'bazaarplusplus-game-libs',
    fetchImpl: privateFetch
  });
  await privateStore.put('game-libs/latest.json', Buffer.from('{}'), {
    ifNoneMatch: true
  });
  expect(
    privateFetch.mock.calls[0]![1].headers['cache-control']
  ).toBeUndefined();
});

test('public R2 writes reject keys without a governance CDN policy', async () => {
  const store = createR2Store({
    ...credentials,
    prefix: '',
    fetchImpl: vi.fn<FetchImpl>()
  });
  await expect(
    store.put('unregistered/file.bin', Buffer.from('x'), { ifNoneMatch: true })
  ).rejects.toThrow(/Unregistered public CDN prefix/);
});

test('public promotion copies merge the final cache policy over candidate metadata', async () => {
  const fetchImpl = vi.fn<FetchImpl>().mockResolvedValue(
    new Response('<CopyObjectResult><ETag>"1"</ETag></CopyObjectResult>', {
      status: 200
    })
  );
  const store = createR2Store({ ...credentials, fetchImpl });
  await store.copy('candidates/6.1.2/build/app.exe', '6.1.2/windows/app.exe');
  const headers = fetchImpl.mock.calls[0]![1].headers;
  expect(headers['x-amz-metadata-directive']).toBe('MERGE');
  expect(headers['cache-control']).toBe('public, max-age=31536000, immutable');
});

test('R2 GET preserves ETag and only 404 means absent', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValueOnce(
      new Response('{}', { headers: { etag: '"quoted-etag"' } })
    )
    .mockResolvedValueOnce(new Response('', { status: 404 }))
    .mockResolvedValueOnce(new Response('', { status: 403 }))
    .mockResolvedValueOnce(new Response('', { status: 503 }));
  const store = createR2Store({ ...credentials, fetchImpl });
  expect((await store.get('latest.json'))!.etag).toBe('"quoted-etag"');
  expect(await store.get('missing')).toBeNull();
  await expect(store.get('denied')).rejects.toThrow(/403/);
  await expect(store.get('unavailable')).rejects.toThrow(/503/);
});

test('conditional replacement preserves strong ETags across HTTP content negotiation', async ({
  onTestFinished
}) => {
  let stored = Buffer.from('{"version":"5.6.0"}');
  const etag = () => `"${sha256(stored)}"`;
  const server = createServer(async (request, response) => {
    if (request.method === 'PUT') {
      if (request.headers['if-match'] !== etag()) {
        response.writeHead(412).end();
        return;
      }
      const chunks: Buffer[] = [];
      for await (const chunk of request) chunks.push(chunk);
      stored = Buffer.concat(chunks);
      response.writeHead(200).end();
      return;
    }
    // Compression changes the representation and weakens its validator.
    const compressed = request.headers['accept-encoding'] !== 'identity';
    const body = compressed ? gzipSync(stored) : stored;
    response.writeHead(200, {
      'content-type': 'application/json',
      'content-length': body.length,
      'x-amz-meta-sha256': sha256(stored),
      etag: compressed ? `W/${etag()}` : etag(),
      ...(compressed ? { 'content-encoding': 'gzip' } : {})
    });
    response.end(request.method === 'HEAD' ? undefined : body);
  });
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  onTestFinished(
    () => new Promise<void>((resolve) => server.close(() => resolve()))
  );
  const endpoint = `http://127.0.0.1:${(server.address() as AddressInfo).port}/latest.json`;
  const store = createR2Store({
    ...credentials,
    fetchImpl: (_url, options) => fetch(endpoint, options)
  });
  const previous = (await store.get('latest.json'))!;
  const next = Buffer.from('{"version":"5.7.0"}');

  await putReplaceable(store, 'latest.json', next, 'application/json');

  expect(stored).toEqual(next);
  expect(await store.get('latest.json')).toEqual({ bytes: next, etag: etag() });
  expect(await store.head('latest.json')).toEqual({
    size: next.length,
    sha256: sha256(next),
    etag: etag()
  });
  expect(
    await store.put('latest.json', previous.bytes, {
      ifMatch: previous.etag,
      contentType: 'application/json'
    })
  ).toBe(false);
  expect(stored).toEqual(next);
});

test('conditional conflict returns false and never retries unconditionally', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValue(new Response('', { status: 412 }));
  const store = createR2Store({ ...credentials, fetchImpl });
  expect(
    await store.put('latest.json', Buffer.from('{}'), { ifNoneMatch: true })
  ).toBe(false);
  expect(fetchImpl).toHaveBeenCalledTimes(1);
  expect(fetchImpl.mock.calls[0][1].headers['if-none-match']).toBe('*');
});

test('a missing pair, missing ETag and oversized reads fail closed', async () => {
  expect(() =>
    createR2Store({ accountId: credentials.accountId, accessKeyId: 'k' })
  ).toThrow(/access key id and secret/);
  const fetchImpl = vi
    .fn()
    .mockResolvedValueOnce(new Response('{}'))
    .mockResolvedValueOnce(
      new Response('too large', { headers: { etag: '"e"' } })
    );
  const store = createR2Store({ ...credentials, fetchImpl });
  await expect(store.get('no-etag')).rejects.toThrow(/ETag/);
  await expect(store.get('large', { maxBytes: 2 })).rejects.toThrow(
    /expected size/
  );
});

test('only the release bucket defaults to the installer/ prefix', async () => {
  const fetchImpl = vi
    .fn()
    .mockResolvedValue(new Response(null, { status: 404 }));
  await createR2Store({
    ...credentials,
    bucket: 'bazaarplusplus-game-libs',
    fetchImpl
  }).head('macos/online.zip');
  await createR2Store({
    ...credentials,
    bucket: 'bazaarplusplus-public',
    prefix: 'mod-data',
    fetchImpl
  }).head('supporters/supporter-list.json');
  expect(fetchImpl.mock.calls.map(([url]) => new URL(url).pathname)).toEqual([
    '/bazaarplusplus-game-libs/macos/online.zip',
    '/bazaarplusplus-public/mod-data/supporters/supporter-list.json'
  ]);
  expect(() =>
    createR2Store({ ...credentials, prefix: '../x', fetchImpl })
  ).toThrow('Invalid R2 key prefix');
});

test('putFile streams a file under its sha256 and getFile streams an object to disk', async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-r2-file-'));
  try {
    const file = path.join(root, 'TheBazaar.apk');
    const bytes = Buffer.alloc(200000, 7);
    fs.writeFileSync(file, bytes);
    const received: { headers: Record<string, string>; body: Buffer }[] = [];
    const fetchImpl = vi.fn<FetchImpl>(async (url, request) => {
      if (request.method === 'PUT') {
        const chunks: Buffer[] = [];
        for await (const chunk of request.body as ReadableStream<Uint8Array>)
          chunks.push(Buffer.from(chunk));
        received.push({
          headers: request.headers,
          body: Buffer.concat(chunks)
        });
        return new Response('', {
          status:
            received.length === 1 || request.headers['if-match'] ? 200 : 412
        });
      }
      return url.endsWith('/missing.apk')
        ? new Response('', { status: 404 })
        : new Response(bytes, { status: 200, headers: { etag: '"e"' } });
    });
    const store = createR2Store({
      ...credentials,
      bucket: 'bazaarplusplus-game-libs',
      fetchImpl
    });
    const digest = sha256(bytes);
    expect(
      await store.putFile('game-libs/apk/a.apk', file, { sha256: digest })
    ).toBe(true);
    expect(
      await store.putFile('game-libs/apk/a.apk', file, { sha256: digest })
    ).toBe(false);
    const first = received[0]!;
    expect(first.body.equals(bytes)).toBe(true);
    expect(first.headers['content-length']).toBe(String(bytes.length));
    expect(first.headers['x-amz-content-sha256']).toBe(digest);
    expect(first.headers['x-amz-meta-sha256']).toBe(digest);
    expect(first.headers['if-none-match']).toBe('*');
    expect(fetchImpl.mock.calls[0]![1].duplex).toBe('half');
    await expect(
      store.putFile('game-libs/apk/a.apk', file, { sha256: 'nope' })
    ).rejects.toThrow(/needs the file sha256/);
    expect(
      await store.putFile('game-libs/apk/a.apk', file, {
        sha256: digest,
        ifMatch: '"e"'
      })
    ).toBe(true);
    const replacement = received.at(-1)!;
    expect(replacement.headers['if-match']).toBe('"e"');
    expect(replacement.headers['if-none-match']).toBeUndefined();
    await expect(
      store.putFile('game-libs/apk/a.apk', file, {
        sha256: digest,
        ifMatch: '"e"',
        ifNoneMatch: true
      })
    ).rejects.toThrow(/exactly one conditional precondition/);
    const copy = path.join(root, 'copy.apk');
    expect(await store.getFile('game-libs/apk/a.apk', copy)).toEqual({
      size: bytes.length
    });
    expect(fs.readFileSync(copy).equals(bytes)).toBe(true);
    expect(
      await store.getFile('game-libs/apk/missing.apk', path.join(root, 'x'))
    ).toBeNull();
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('putImmutableFile retries a failed stream and settles lost responses by HEAD', async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-r2-immutable-'));
  try {
    const file = path.join(root, 'BazaarPlusPlus.apk');
    fs.writeFileSync(file, 'apk bytes');
    const digest = sha256('apk bytes');
    const fake = (
      outcomes: (boolean | Error | 'store-then-fail')[],
      stored: StoredObjectHead | null = null
    ) => {
      const object = { current: stored };
      return {
        object,
        putFile: vi.fn(async () => {
          const next = outcomes.shift()!;
          if (next === 'store-then-fail') {
            object.current = { size: 9, sha256: digest, etag: null };
            throw new Error('socket hang up');
          }
          if (next instanceof Error) throw next;
          if (next) object.current = { size: 9, sha256: digest, etag: null };
          return next;
        }),
        head: vi.fn(async () => object.current)
      };
    };
    const wait = vi.fn(async () => {});
    const options = { sha256: digest, wait };

    const flaky = fake([new Error('ECONNRESET'), true]);
    expect(await putImmutableFile(flaky, 'k', file, options)).toBe('uploaded');
    expect(flaky.putFile).toHaveBeenCalledTimes(2);
    expect(wait).toHaveBeenCalledTimes(1);

    const lost = fake(['store-then-fail']);
    expect(await putImmutableFile(lost, 'k', file, options)).toBe('present');
    expect(lost.putFile).toHaveBeenCalledTimes(1);

    const same = fake([false], { size: 9, sha256: digest, etag: null });
    expect(await putImmutableFile(same, 'k', file, options)).toBe('present');

    const other = fake([false], {
      size: 9,
      sha256: 'f'.repeat(64),
      etag: null
    });
    await expect(putImmutableFile(other, 'k', file, options)).rejects.toThrow(
      'Immutable release object differs: k'
    );

    const down = fake([
      new Error('ETIMEDOUT 1'),
      new Error('ETIMEDOUT 2'),
      new Error('ETIMEDOUT 3')
    ]);
    await expect(putImmutableFile(down, 'k', file, options)).rejects.toThrow(
      'ETIMEDOUT 3'
    );
    expect(down.putFile).toHaveBeenCalledTimes(3);

    const huge = fake([true]);
    await expect(
      putImmutableFile(huge, 'k', file, {
        ...options,
        size: R2_SINGLE_PUT_LIMIT + 1
      })
    ).rejects.toThrow(/single PUT limit/);
    expect(huge.putFile).not.toHaveBeenCalled();
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('R2 CopyObject signs the encoded copy-source, enforces destination if-none-match, and rejects 404 or HTTP 200 XML errors', async () => {
  const okXml =
    '<?xml version="1.0" encoding="UTF-8"?><CopyObjectResult><ETag>"1"</ETag></CopyObjectResult>';
  const fetchImpl = vi
    .fn<FetchImpl>()
    .mockResolvedValueOnce(new Response(okXml, { status: 200 }))
    .mockResolvedValueOnce(new Response('', { status: 412 }))
    .mockResolvedValueOnce(new Response('', { status: 404 }))
    .mockResolvedValueOnce(
      new Response(
        '<Error><Code>InternalError</Code><Message>copy failed mid-stream</Message></Error>',
        { status: 200 }
      )
    )
    .mockResolvedValueOnce(new Response('', { status: 200 }));
  const store = createR2Store({ ...credentials, fetchImpl });

  expect(
    await store.copy(
      'candidates/6.5.0/aaaaaaaaaaaa/macos/app (1).dmg',
      '6.5.0/macos/app (1).dmg'
    )
  ).toBe(true);
  const [url, req] = fetchImpl.mock.calls[0]!;
  expect(url).toBe(
    `https://${credentials.accountId}.r2.cloudflarestorage.com/bazaarplusplus-public/installer/6.5.0/macos/app%20%281%29.dmg`
  );
  expect(req.method).toBe('PUT');
  expect(req.headers['x-amz-copy-source']).toBe(
    '/bazaarplusplus-public/installer/candidates/6.5.0/aaaaaaaaaaaa/macos/app%20%281%29.dmg'
  );
  expect(req.headers['x-amz-metadata-directive']).toBe('MERGE');
  expect(req.headers['cache-control']).toBe(
    'public, max-age=31536000, immutable'
  );
  expect(req.headers['cf-copy-destination-if-none-match']).toBe('*');
  expect(req.headers.authorization).toContain(
    'cf-copy-destination-if-none-match'
  );
  expect(req.headers.authorization).toContain('x-amz-copy-source');

  expect(await store.copy('a/src', '6.1.2/windows/dst')).toBe(false);
  await expect(store.copy('a/missing', '6.1.2/windows/dst')).rejects.toThrow(
    /HTTP 404/
  );
  await expect(store.copy('a/src', '6.1.2/windows/dst')).rejects.toThrow(
    /InternalError: copy failed mid-stream/
  );
  await expect(store.copy('a/src', '6.1.2/windows/dst')).rejects.toThrow(
    /unexpected response body/
  );
  await expect(
    store.copy('a/src', '6.1.2/windows/dst', { ifNoneMatch: false })
  ).rejects.toThrow(/ifNoneMatch: true/);
  await expect(store.copy('../escape', '6.1.2/windows/dst')).rejects.toThrow(
    /Invalid R2 object key/
  );
});

test('copyImmutable retries transient failures and settles 412 or lost responses through HEAD', async () => {
  const digest = sha256('artifact bytes');
  const fake = (
    outcomes: (boolean | Error | 'copy-then-fail')[],
    stored: StoredObjectHead | null = null
  ) => {
    const object = { current: stored };
    return {
      copy: vi.fn(async () => {
        const next = outcomes.shift()!;
        if (next === 'copy-then-fail') {
          object.current = { size: 14, sha256: digest, etag: '"1"' };
          throw new Error('socket hang up');
        }
        if (next instanceof Error) throw next;
        if (next) object.current = { size: 14, sha256: digest, etag: '"1"' };
        return next;
      }),
      head: vi.fn(async () => object.current)
    };
  };
  const wait = vi.fn(async () => {});
  const options = { size: 14, sha256: digest, wait };

  const flaky = fake([new Error('ECONNRESET'), true]);
  expect(await copyImmutable(flaky, 'src', 'dst', options)).toBe('uploaded');
  expect(flaky.copy).toHaveBeenCalledTimes(2);
  expect(wait).toHaveBeenCalledTimes(1);

  const lost = fake(['copy-then-fail']);
  expect(await copyImmutable(lost, 'src', 'dst', options)).toBe('present');

  const same = fake([false], { size: 14, sha256: digest, etag: '"1"' });
  expect(await copyImmutable(same, 'src', 'dst', options)).toBe('present');

  const conflict = fake([false], {
    size: 14,
    sha256: 'f'.repeat(64),
    etag: '"1"'
  });
  await expect(copyImmutable(conflict, 'src', 'dst', options)).rejects.toThrow(
    'Immutable release object differs: dst'
  );
});

test('SigV4 authenticates canonical list, conditional PUT and CopyObject requests', async () => {
  const fetchImpl = vi
    .fn<FetchImpl>()
    .mockResolvedValueOnce(
      new Response(
        '<ListBucketResult><IsTruncated>false</IsTruncated></ListBucketResult>'
      )
    )
    .mockResolvedValueOnce(new Response(''))
    .mockResolvedValueOnce(new Response('<CopyObjectResult/>'));
  const options = { ...credentials, bucket: 'test-bucket', fetchImpl };
  await createR2BucketAdmin(options).list({
    prefix: 'card art/',
    continuationToken: 'a&b/c'
  });
  const store = createR2Store(options);
  await createR2Store({
    ...options,
    bucket: 'bazaarplusplus-public',
    prefix: ''
  }).put('installer/latest.json', Buffer.from('payload'), {
    ifMatch: '"v1"',
    cacheControl: 'max-age=42'
  });
  await store.copy('source (1).bin', 'copy');
  const host = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.r2.cloudflarestorage.com';
  const date = '20260919T000000Z';
  const scope = '20260919/auto/s3/aws4_request';
  let key: Buffer = Buffer.from('AWS4test-secret');
  for (const part of scope.split('/'))
    key = crypto.createHmac('sha256', key).update(part).digest();
  const empty = sha256('');
  const payload = sha256('payload');
  const vectors = [
    [
      'GET',
      '/test-bucket/',
      'continuation-token=a%26b%2Fc&list-type=2&prefix=card%20art%2F',
      empty,
      [`host:${host}`, `x-amz-content-sha256:${empty}`, `x-amz-date:${date}`]
    ],
    [
      'PUT',
      '/bazaarplusplus-public/installer/latest.json',
      '',
      payload,
      [
        'cache-control:max-age=42',
        'content-type:application/octet-stream',
        `host:${host}`,
        'if-match:"v1"',
        `x-amz-content-sha256:${payload}`,
        `x-amz-date:${date}`,
        `x-amz-meta-sha256:${payload}`
      ]
    ],
    [
      'PUT',
      '/test-bucket/copy',
      '',
      empty,
      [
        'cf-copy-destination-if-none-match:*',
        `host:${host}`,
        `x-amz-content-sha256:${empty}`,
        'x-amz-copy-source:/test-bucket/source%20%281%29.bin',
        `x-amz-date:${date}`,
        'x-amz-metadata-directive:COPY'
      ]
    ]
  ] as const;
  for (const [i, [method, uri, query, hash, headers]] of vectors.entries()) {
    const [url, request] = fetchImpl.mock.calls[i]!;
    expect(url).toBe('https://' + host + uri + (query ? '?' + query : ''));
    expect(request.method).toBe(method);
    const names = headers.map((line) => line.split(':')[0]).join(';');
    for (const line of headers)
      expect(request.headers[line.slice(0, line.indexOf(':'))]).toBe(
        line.slice(line.indexOf(':') + 1)
      );
    const canonical = [method, uri, query, ...headers, '', names, hash].join(
      '\n'
    );
    const signature = crypto
      .createHmac('sha256', key)
      .update(['AWS4-HMAC-SHA256', date, scope, sha256(canonical)].join('\n'))
      .digest('hex');
    expect(request.headers.authorization).toBe(
      `AWS4-HMAC-SHA256 Credential=test-access/${scope}, SignedHeaders=${names}, Signature=${signature}`
    );
  }
});
