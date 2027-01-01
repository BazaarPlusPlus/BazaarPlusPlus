import { env } from 'cloudflare:test';
import { afterEach, expect, test, vi } from 'vitest';
import worker from '../../src/index';
import { verifyClientAttestation } from '../../src/modules/client-attestation';
import { pruneExpiredAuthState } from '../../src/modules/d1-retention';
import { verifyGhostSessionToken } from '../../src/modules/ghost-session';
import vectors from '../fixtures/app-attest.json';

const allow = { limit: async () => ({ success: true }) };
const bindings = {
  ...env,
  ACCOUNT_RATE_LIMITER: allow,
  GHOST_BATTLE_RATE_LIMITER: allow,
  GHOST_INBOX_RATE_LIMITER: allow,
  PUSH_RATE_LIMITER: allow,
  ATTEST_MODE: 'enforce'
};
const account = 'player-17';
const origin = 'https://worker.test';
const encoder = new TextEncoder();
function encode(bytes: Uint8Array) {
  return btoa(String.fromCharCode(...bytes))
    .replaceAll('+', '-')
    .replaceAll('/', '_')
    .replace(/=+$/, '');
}
function decode(text: string) {
  return Uint8Array.from(
    atob(text.replaceAll('-', '+').replaceAll('_', '/')),
    (c) => c.charCodeAt(0)
  );
}
afterEach(async () => {
  vi.restoreAllMocks();
  await env.DB.batch([
    env.DB.prepare('DELETE FROM attest_challenges'),
    env.DB.prepare('DELETE FROM ios_app_attest_keys')
  ]);
});
function post(path: string, body: string) {
  return new Request(origin + path, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      'CF-Connecting-IP': '192.0.2.7'
    },
    body
  });
}
async function challenge(body = '') {
  const response = await worker.fetch(
    post('/attest/challenge', body),
    bindings
  );
  expect(response.status).toBe(200);
  return response.json<{
    challenge_id: string;
    nonce: string;
    expires_at_ms: number;
    server_time_ms: number;
  }>();
}
function session(
  attestation?: unknown,
  overrides: Partial<Cloudflare.Env> = {}
) {
  vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
    Response.json({ id: account, userName: 'Player' })
  );
  return worker.fetch(
    post(
      '/ghost-battles/session',
      JSON.stringify({
        game_token: 'official',
        game_account_id: account,
        platform: 'Steam',
        flavor: 'Paid',
        attestation
      })
    ),
    { ...bindings, ...overrides }
  );
}
async function forbidden(response: Response, code = 'attestation_required') {
  expect(response.status).toBe(403);
  expect(await response.json()).toMatchObject({
    error: { code, retryable: false }
  });
}

test('rate limits before reading and bounds challenge requests', async () => {
  const limit = vi.fn(async () => ({ success: false }));
  const request = post('/attest/challenge', '{');
  expect(
    (
      await worker.fetch(request, {
        ...bindings,
        ACCOUNT_RATE_LIMITER: { limit }
      })
    ).status
  ).toBe(429);
  expect(limit).toHaveBeenCalledWith({ key: 'attest-challenge:192.0.2.7' });
  expect(request.bodyUsed).toBe(false);
  for (const [body, status] of [
    ['[]', 400],
    ['{"version":42}', 400],
    ['{}'.padEnd(4097), 413]
  ] as const) {
    expect(
      (await worker.fetch(post('/attest/challenge', body), bindings)).status
    ).toBe(status);
  }
});
test('issues unique challenges, stores metadata and prunes only after expiry', async () => {
  const a = await challenge(
    '{"platform":"ios","version":"1.2.3"}'.padEnd(4096)
  );
  const b = await challenge();
  expect(a.challenge_id).toMatch(/^[\w-]{22}$/);
  expect(a.nonce).toMatch(/^[\w-]{43}$/);
  expect(a.expires_at_ms - a.server_time_ms).toBe(60000);
  expect(a.challenge_id).not.toBe(b.challenge_id);
  expect(a.nonce).not.toBe(b.nonce);
  const row = () =>
    env.DB.prepare('SELECT * FROM attest_challenges WHERE challenge_id=?')
      .bind(a.challenge_id)
      .first();
  await pruneExpiredAuthState(env.DB, a.expires_at_ms);
  expect(await row()).toMatchObject({
    platform: 'ios',
    version: '1.2.3',
    nonce: a.nonce,
    consumed_at_ms: null
  });
  await pruneExpiredAuthState(env.DB, a.expires_at_ms + 1);
  expect(await row()).toBeNull();
});

async function signed(changes: Record<string, unknown> = {}) {
  const c = await challenge('{}');
  const keys = (await crypto.subtle.generateKey({ name: 'Ed25519' }, true, [
    'sign',
    'verify'
  ])) as CryptoKeyPair;
  const entry = {
    platform: 'darwin-aarch64',
    version: '6.9.3',
    public_key: encode(
      new Uint8Array(
        (await crypto.subtle.exportKey('raw', keys.publicKey)) as ArrayBuffer
      )
    )
  };
  const payload = encode(
    encoder.encode(
      JSON.stringify({
        v: 1,
        challenge_id: c.challenge_id,
        nonce: c.nonce,
        account_id: account,
        platform: 'darwin-aarch64',
        version: '6.9.3',
        verdict: 'clean',
        issued_at_ms: c.server_time_ms,
        scan_digest: '3d'.repeat(32),
        ...changes
      })
    )
  );
  const signature = encode(
    new Uint8Array(
      await crypto.subtle.sign(
        'Ed25519',
        keys.privateKey,
        encoder.encode('bpp-attest:v1:' + payload)
      )
    )
  );
  const proof = {
    provider: 'ed25519',
    key_id: 'release',
    challenge_id: c.challenge_id,
    payload,
    signature
  };
  return {
    proof,
    entry,
    c,
    config: {
      ...bindings,
      ATTEST_PUBLIC_KEYS: JSON.stringify({ release: entry })
    }
  };
}
async function verifyVersion(
  version: unknown,
  policy: Record<string, unknown>
) {
  const { proof, entry } = await signed({ version });
  return verifyClientAttestation(
    {
      ...bindings,
      ATTEST_PUBLIC_KEYS: JSON.stringify({
        release: { ...entry, version: '6.9.5', ...policy }
      })
    },
    proof,
    account
  );
}

const invalidVersion = { verified: false, reason: 'payload_invalid' };

test.each([undefined, 'exact'])(
  'version_match %s rejects newer releases',
  async (version_match) => {
    expect(await verifyVersion('6.9.6', { version_match })).toEqual(
      invalidVersion
    );
  }
);

test.each(['6.9.5', '6.9.6', '6.10.0', '7.0.0'])(
  'at_least accepts %s',
  async (version) => {
    expect(
      await verifyVersion(version, { version_match: 'at_least' })
    ).toMatchObject({ verified: true });
  }
);

test.each(['6.9.4', '6.8.99', '5.99.99', 695])(
  'at_least rejects invalid or older payload %s',
  async (version) => {
    expect(await verifyVersion(version, { version_match: 'at_least' })).toEqual(
      invalidVersion
    );
  }
);

test.each(['6.9.5.prod', '06.9.5', '6.9', '6.9.5-rc1', ''])(
  'at_least rejects malformed version "%s" on either side',
  async (version) => {
    expect(await verifyVersion(version, { version_match: 'at_least' })).toEqual(
      invalidVersion
    );
    expect(
      await verifyVersion('7.0.0', { version_match: 'at_least', version })
    ).toEqual(invalidVersion);
  }
);

test('revocation takes precedence over at_least', async () => {
  expect(
    await verifyVersion('6.9.6', { version_match: 'at_least', revoked: true })
  ).toEqual({ verified: false, reason: 'key_revoked' });
});

test('Ed25519 roundtrip binds the signed session and consumes the challenge once', async () => {
  const { proof, config } = await signed();
  const response = await session(proof, config);
  expect(response.status).toBe(200);
  const body = await response.json<{
    session_token: string;
    attested: boolean;
  }>();
  expect(body.attested).toBe(true);
  expect(
    await verifyGhostSessionToken(env.ACCOUNT_CODE_SECRET!, body.session_token)
  ).toMatchObject({
    gameAccountId: account,
    attested: true,
    attestationProvider: 'ed25519',
    attestationKeyId: 'release'
  });
  expect(await verifyClientAttestation(config, proof, account)).toEqual({
    verified: false,
    reason: 'challenge_invalid'
  });
});
test('expired, revoked and unknown credentials fail', async () => {
  const { proof, config, c } = await signed();
  expect(
    await verifyClientAttestation(config, proof, account, c.expires_at_ms)
  ).toMatchObject({ reason: 'challenge_invalid' });
  const revoked = await signed();
  expect(
    await verifyClientAttestation(
      {
        ...bindings,
        ATTEST_PUBLIC_KEYS: JSON.stringify({
          release: { ...revoked.entry, revoked: true }
        })
      },
      revoked.proof,
      account
    )
  ).toMatchObject({ reason: 'key_revoked' });
  expect(
    await verifyClientAttestation(bindings, (await signed()).proof, account)
  ).toMatchObject({ reason: 'unknown_key' });
});
test('bad signature and tampered payload fail before claims are trusted', async () => {
  for (const field of ['signature', 'payload'] as const) {
    const { proof, config } = await signed();
    const bytes = decode(proof[field]);
    bytes[4] ^= 1;
    expect(
      await verifyClientAttestation(
        config,
        { ...proof, [field]: encode(bytes) },
        account
      )
    ).toEqual({ verified: false, reason: 'signature_invalid' });
    expect(await verifyClientAttestation(config, proof, account)).toMatchObject(
      { reason: 'challenge_invalid' }
    );
  }
});
test.each([
  { account_id: 'player-18' },
  { platform: 'ios' },
  { version: '6.9.4' },
  { verdict: 'invalid' },
  { nonce: 'wrong' },
  { challenge_id: 'wrong' },
  { v: 2 },
  { issued_at_ms: 1 },
  { issued_at_ms: Date.now() + 600000 },
  { issued_at_ms: 1.25 },
  { scan_digest: 'A'.repeat(64) }
])('rejects signed claim mismatch %j', async (changes) => {
  const { proof, config } = await signed(changes);
  expect(await verifyClientAttestation(config, proof, account)).toEqual({
    verified: false,
    reason: 'payload_invalid'
  });
});

test('shadow keeps legacy sessions usable and enforcement rejects them on protected routes', async () => {
  const response = await session(undefined, { ATTEST_MODE: 'shadow' });
  const body = await response.json<{
    session_token: string;
    attested: boolean;
  }>();
  expect(body.attested).toBe(false);
  expect(
    await verifyGhostSessionToken(env.ACCOUNT_CODE_SECRET!, body.session_token)
  ).toMatchObject({ attested: false });
  expect(
    await (await session({ provider: 'unknown' }, { ATTEST_MODE: '' })).json()
  ).toMatchObject({ attested: false });
  await forbidden(await session());
  await forbidden(await session({}), 'attestation_invalid');
  await forbidden(await session(undefined, { ATTEST_MODE: 'typo' }));
  for (const path of [
    '/ghost-battles',
    '/ghost-battles/inbox',
    '/ghost-battles/inbox/poll',
    '/ghost-battles/resolve',
    '/push/register',
    '/push/poll/register'
  ]) {
    const method =
      path.startsWith('/push') || path.endsWith('resolve') ? 'POST' : 'GET';
    await forbidden(
      await worker.fetch(
        new Request(origin + path, {
          method,
          headers: { Authorization: 'Bearer ' + body.session_token }
        }),
        bindings
      )
    );
  }
});

// Independent P-256 vectors generated with Python cryptography and cbor2.
// Each assertion has a distinct challenge, including the repeated counter.
const now = Date.UTC(2027, 0, 2);
const root = decode(vectors.root);
const apple = {
  ...bindings,
  APPLE_APP_ATTEST_APP_ID: 'EXAMPLE.com.example.app'
};
async function verifyVector(
  v: typeof vectors.register,
  mode: 'attest' | 'assert',
  id = account,
  config = apple,
  anchor: Uint8Array | null = root,
  at = now
) {
  await env.DB.prepare(
    'INSERT INTO attest_challenges(challenge_id,nonce,created_at_ms,expires_at_ms) VALUES(?,?,?,?)'
  )
    .bind(v.id, v.nonce, at - 500, at + 59500)
    .run();
  return verifyClientAttestation(
    config,
    {
      provider: 'apple_app_attest',
      mode,
      key_id: vectors.keyId,
      challenge_id: v.id,
      [mode === 'attest' ? 'attestation_object' : 'assertion']: v.object
    },
    id,
    at,
    anchor ?? undefined
  );
}
test('Apple certificate registration, account binding and monotonic assertion counters', async () => {
  expect(await verifyVector(vectors.register, 'attest')).toEqual({
    verified: true,
    provider: 'apple_app_attest',
    keyId: vectors.keyId
  });
  const stored = () =>
    env.DB.prepare('SELECT * FROM ios_app_attest_keys WHERE key_id=?')
      .bind(vectors.keyId)
      .first();
  expect(await stored()).toMatchObject({
    account_id: account,
    public_key_raw_b64: vectors.pub,
    sign_count: 0
  });
  expect(
    (await verifyVector(vectors.other, 'attest', 'player-32')).verified
  ).toBe(false);
  expect((await verifyVector(vectors.first, 'assert')).verified).toBe(true);
  expect((await verifyVector(vectors.repeat, 'assert')).verified).toBe(false);
  expect((await verifyVector(vectors.second, 'assert')).verified).toBe(true);
  expect(
    (await verifyVector(vectors.wrong, 'assert', 'player-32')).verified
  ).toBe(false);
  expect(await stored()).toMatchObject({ account_id: account, sign_count: 2 });
});
test('Apple rejects an untrusted chain, development AAGUID and malformed CBOR', async () => {
  expect(
    (await verifyVector(vectors.register, 'attest', account, apple, null))
      .verified
  ).toBe(false);
  expect((await verifyVector(vectors.dev, 'attest')).verified).toBe(false);
  expect(
    (
      await verifyVector(
        { ...vectors.other, object: 'oAAB' },
        'attest',
        'player-32'
      )
    ).verified
  ).toBe(false);
});
test('Apple verifies nonce binding and assertion signatures before updating storage', async () => {
  expect(
    (await verifyVector({ ...vectors.register, nonce: 'incorrect' }, 'attest'))
      .verified
  ).toBe(false);
  expect(
    (
      await verifyVector(vectors.dev, 'attest', account, {
        ...apple,
        APPLE_APP_ATTEST_ALLOW_DEV: 'true'
      })
    ).verified
  ).toBe(true);
  expect(
    (await verifyVector({ ...vectors.first, nonce: 'incorrect' }, 'assert'))
      .verified
  ).toBe(false);
  expect((await verifyVector(vectors.repeat, 'assert')).verified).toBe(true);
});

test.each([0, 1])(
  'rejects a changed signature on certificate %i',
  async (index) => {
    // Each x5c byte string in the independent CBOR vector has a uint16 length.
    const bytes = decode(vectors.register.object);
    const chain = String.fromCharCode(...bytes).indexOf('x5c');
    expect(chain).toBeGreaterThan(0);
    let offset = chain + 4;
    for (let i = 0; i <= index; i++) {
      expect(bytes[offset]).toBe(0x59);
      offset += 3 + bytes[offset + 1] * 256 + bytes[offset + 2];
    }
    bytes[offset - 1] ^= 1;
    expect(
      (
        await verifyVector(
          { ...vectors.register, object: encode(bytes) },
          'attest'
        )
      ).verified
    ).toBe(false);
  }
);
test('rejects expired Apple certificates and a mismatched App ID', async () => {
  expect(
    (
      await verifyVector(
        vectors.register,
        'attest',
        account,
        apple,
        root,
        Date.UTC(2031, 3, 1)
      )
    ).verified
  ).toBe(false);
  expect(
    (
      await verifyVector(vectors.other, 'attest', 'player-32', {
        ...apple,
        APPLE_APP_ATTEST_APP_ID: 'EXAMPLE.other'
      })
    ).verified
  ).toBe(false);
});

test('shadow records safe decisions and never includes proof material', async () => {
  const log = vi.spyOn(console, 'log').mockImplementation(() => {});
  const { proof, c, config } = await signed();
  const shadow = { ...config, ATTEST_MODE: 'shadow' };
  const response = await session(proof, shadow);
  const { session_token } = await response.json<{ session_token: string }>();
  await session(proof, shadow);
  await session(undefined, shadow);
  const lines = JSON.stringify(log.mock.calls);
  for (const event of [
    'attest.verified',
    'attest.unattested',
    'attest.rejected',
    'challenge_invalid'
  ])
    expect(lines).toContain(event);
  for (const sensitive of [
    proof.signature,
    c.nonce,
    proof.payload,
    session_token
  ])
    expect(lines).not.toContain(sensitive);
});
