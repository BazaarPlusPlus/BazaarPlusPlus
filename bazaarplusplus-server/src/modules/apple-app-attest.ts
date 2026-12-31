import type { z } from 'zod';
import type { Env } from '../env';
import type { ClientAttestation } from '../http/schemas';
import { toBase64Url } from './account-crypto';
import { credentialKey, rawSignature } from './app-attest-certificate';

const encoder = new TextEncoder();
const decoder = new TextDecoder('utf-8', { fatal: true });
type AppleProof = Extract<
  z.infer<typeof ClientAttestation>,
  { provider: 'apple_app_attest' }
>;
function check(value: unknown): asserts value {
  if (!value) throw new Error('Invalid App Attest proof');
}

function binary(value: string) {
  const bytes = Uint8Array.from(
    atob(value.replace(/-/g, '+').replace(/_/g, '/')),
    (c) => c.charCodeAt(0)
  );
  const canonical = toBase64Url(bytes);
  const standard = canonical.replace(/-/g, '+').replace(/_/g, '/');
  check(
    value === canonical ||
      value === standard.padEnd(Math.ceil(standard.length / 4) * 4, '=')
  );
  return bytes;
}

async function hash(...parts: Uint8Array[]) {
  const joined = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
  let offset = 0;
  for (const p of parts) {
    joined.set(p, offset);
    offset += p.length;
  }
  return new Uint8Array(await crypto.subtle.digest('SHA-256', joined));
}

// App Attest uses definite-length byte strings, text, arrays and text-keyed maps.
function decodeCbor(data: Uint8Array) {
  let offset = 0;
  function read(depth: number): unknown {
    check(depth <= 4 && offset < data.length);
    const head = data[offset++];
    const type = head >> 5;
    let n = head & 31;
    if (n >= 24) {
      check(n <= 26);
      const width = 1 << (n - 24);
      n = 0;
      for (let i = 0; i < width; i++) n = n * 256 + data[offset++];
    }
    check(n <= data.length - offset);
    if (type === 2 || type === 3) {
      const bytes = data.subarray(offset, offset + n);
      offset += n;
      return type === 2 ? bytes : decoder.decode(bytes);
    }
    check(n <= 16);
    if (type === 4) return Array.from({ length: n }, () => read(depth + 1));
    check(type === 5);
    const map = new Map<string, unknown>();
    for (let i = 0; i < n; i++) {
      const key = read(depth + 1);
      check(typeof key === 'string' && !map.has(key));
      map.set(key, read(depth + 1));
    }
    return map;
  }
  const result = read(0);
  check(offset === data.length && result instanceof Map);
  return result as Map<string, unknown>;
}

export async function verifyApple(
  env: Env,
  proof: AppleProof,
  nonce: string,
  account: string,
  now: number,
  root?: Uint8Array
) {
  check(env.APPLE_APP_ATTEST_APP_ID);
  const keyId = toBase64Url(binary(proof.key_id));
  const clientHash = await hash(
    encoder.encode(
      `bpp-ios-attest:v1:${proof.challenge_id}:${nonce}:${account}`
    )
  );
  const object = decodeCbor(
    binary(proof.mode === 'attest' ? proof.attestation_object : proof.assertion)
  );
  const auth = object.get(
    proof.mode === 'attest' ? 'authData' : 'authenticatorData'
  );
  check(auth instanceof Uint8Array && auth.length >= 37);
  const rp = await hash(encoder.encode(env.APPLE_APP_ATTEST_APP_ID));
  check(rp.every((b, i) => auth[i] === b));
  const count = new DataView(auth.buffer, auth.byteOffset).getUint32(33);
  const digest = await hash(auth, clientHash);
  if (proof.mode === 'attest') {
    const statement = object.get('attStmt');
    check(object.get('fmt') === 'apple-appattest' && statement instanceof Map);
    const chain = statement.get('x5c');
    check(
      Array.isArray(chain) &&
        chain.length >= 2 &&
        chain.every((c) => c instanceof Uint8Array)
    );
    const pub = await credentialKey(chain[0], chain[1], digest, now, root);
    const aaguid = decoder.decode(auth.subarray(37, 53));
    check(
      count === 0 &&
        (aaguid === 'appattest' + '\0'.repeat(7) ||
          (env.APPLE_APP_ATTEST_ALLOW_DEV === 'true' &&
            aaguid === 'appattestdevelop'))
    );
    check(
      auth[53] === 0 &&
        auth[54] === 32 &&
        toBase64Url(auth.subarray(55, 87)) === keyId &&
        toBase64Url(await hash(pub)) === keyId
    );
    const inserted =
      await env.DB.prepare(`INSERT INTO ios_app_attest_keys(key_id,account_id,public_key_raw_b64,sign_count,created_at_ms,last_used_at_ms)
 VALUES (?1,?2,?3,0,?4,?4) ON CONFLICT DO NOTHING RETURNING key_id`)
        .bind(keyId, account, toBase64Url(pub), now)
        .first();
    return inserted ? keyId : null;
  }
  const row = await env.DB.prepare(
    'SELECT public_key_raw_b64 FROM ios_app_attest_keys WHERE key_id=?1 AND account_id=?2'
  )
    .bind(keyId, account)
    .first<{ public_key_raw_b64: string }>();
  const signature = object.get('signature');
  check(row && signature instanceof Uint8Array);
  const key = await crypto.subtle.importKey(
    'raw',
    binary(row.public_key_raw_b64),
    { name: 'ECDSA', namedCurve: 'P-256' },
    false,
    ['verify']
  );
  check(
    await crypto.subtle.verify(
      { name: 'ECDSA', hash: 'SHA-256' },
      key,
      rawSignature(signature),
      digest
    )
  );
  const updated = await env.DB.prepare(
    'UPDATE ios_app_attest_keys SET sign_count = ?1, last_used_at_ms = ?2 WHERE key_id = ?3 AND account_id = ?4 AND sign_count < ?1 RETURNING sign_count'
  )
    .bind(count, now, keyId, account)
    .first();
  return updated ? keyId : null;
}
