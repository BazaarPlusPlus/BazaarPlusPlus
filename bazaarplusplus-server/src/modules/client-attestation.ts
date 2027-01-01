import { z } from 'zod';
import type { Env } from '../env';
import { apiError, HttpError } from '../errors';
import { readBoundedText } from '../http/bounded-text';
import { clientRateLimitKey, enforceRateLimit } from '../http/request';
import { AttestChallengeRequest, ClientAttestation } from '../http/schemas';
import { fromBase64Url, toBase64Url } from './account-crypto';
import { verifyApple } from './apple-app-attest';

const encoder = new TextEncoder();
const keySchema = z
  .object({
    public_key: z.string(),
    platform: z.string().min(1),
    version: z.string(),
    version_match: z.enum(['exact', 'at_least']).optional(),
    revoked: z.boolean().optional()
  })
  .refine(
    (entry) => entry.version_match === 'at_least' || entry.version.length > 0
  );
type Proof = z.infer<typeof ClientAttestation>;
export type Attested = {
  verified: true;
  provider: Proof['provider'];
  keyId: string;
};
type Result = Attested | { verified: false; reason: string };

export function isAttestationEnforced(env: Env) {
  return !!env.ATTEST_MODE && env.ATTEST_MODE !== 'shadow';
}

export async function createAttestChallenge(request: Request, env: Env) {
  await enforceRateLimit(
    env.ACCOUNT_RATE_LIMITER,
    `attest-challenge:${clientRateLimitKey(request)}`
  );
  const raw = await readBoundedText(request, 4096).catch(() => {
    throw apiError('invalid_body', 'Cannot read challenge request');
  });
  if (raw === null)
    throw new HttpError(413, 'invalid_body', 'Request body is too large');
  let body;
  try {
    body = AttestChallengeRequest.parse(raw === '' ? {} : JSON.parse(raw));
  } catch {
    throw apiError('invalid_body', 'Invalid challenge request');
  }
  const challenge_id = toBase64Url(crypto.getRandomValues(new Uint8Array(16)));
  const nonce = toBase64Url(crypto.getRandomValues(new Uint8Array(32)));
  const now = Date.now();
  const expires_at_ms = now + 60000;
  try {
    await env.DB.prepare(
      'INSERT INTO attest_challenges (challenge_id,nonce,platform,version,created_at_ms,expires_at_ms) VALUES (?1,?2,?3,?4,?5,?6)'
    )
      .bind(
        challenge_id,
        nonce,
        body.platform ?? null,
        body.version ?? null,
        now,
        expires_at_ms
      )
      .run();
  } catch {
    throw apiError('storage_unavailable', 'Challenge storage unavailable');
  }
  return { challenge_id, nonce, expires_at_ms, server_time_ms: now };
}

function decode(text: string, length?: number) {
  const bytes = fromBase64Url(text);
  if (
    !bytes ||
    (length !== undefined && bytes.length !== length) ||
    toBase64Url(bytes) !== text
  )
    throw new Error('Invalid encoding');
  return bytes;
}

const releaseVersion = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;

function matchesVersion(version: unknown, entry: z.infer<typeof keySchema>) {
  if (entry.version_match !== 'at_least') return version === entry.version;
  if (typeof version !== 'string') return false;
  const actual = releaseVersion.exec(version);
  const minimum = releaseVersion.exec(entry.version);
  if (!actual || !minimum) return false;
  for (let i = 1; i <= 3; i++) {
    if (actual[i] !== minimum[i]) return BigInt(actual[i]) > BigInt(minimum[i]);
  }
  return true;
}

async function verifyEd25519(
  env: Env,
  proof: Extract<Proof, { provider: 'ed25519' }>,
  nonce: string,
  account: string,
  now: number
): Promise<Result> {
  const keys: Record<string, unknown> = JSON.parse(
    env.ATTEST_PUBLIC_KEYS || '{}'
  );
  if (!Object.hasOwn(keys, proof.key_id))
    return { verified: false, reason: 'unknown_key' };
  const entry = keySchema.parse(keys[proof.key_id]);
  if (entry.revoked) return { verified: false, reason: 'key_revoked' };
  const key = await crypto.subtle.importKey(
    'raw',
    decode(entry.public_key, 32),
    { name: 'Ed25519' },
    false,
    ['verify']
  );
  const valid = await crypto.subtle.verify(
    'Ed25519',
    key,
    decode(proof.signature, 64),
    encoder.encode('bpp-attest:v1:' + proof.payload)
  );
  if (!valid) return { verified: false, reason: 'signature_invalid' };
  const payload = JSON.parse(
    new TextDecoder('utf-8', { fatal: true }).decode(decode(proof.payload))
  );
  if (
    !payload ||
    Array.isArray(payload) ||
    payload.v !== 1 ||
    payload.challenge_id !== proof.challenge_id ||
    payload.nonce !== nonce ||
    payload.account_id !== account ||
    payload.platform !== entry.platform ||
    !matchesVersion(payload.version, entry) ||
    payload.verdict !== 'clean' ||
    !Number.isSafeInteger(payload.issued_at_ms) ||
    Math.abs(now - payload.issued_at_ms) > 300000 ||
    typeof payload.scan_digest !== 'string' ||
    !/^[0-9a-f]{64}$/.test(payload.scan_digest)
  )
    return { verified: false, reason: 'payload_invalid' };
  return { verified: true, provider: proof.provider, keyId: proof.key_id };
}

export async function verifyClientAttestation(
  env: Env,
  input: unknown,
  account: string,
  now = Date.now(),
  root?: Uint8Array
): Promise<Result> {
  const parsed = ClientAttestation.safeParse(input);
  if (!parsed.success) return { verified: false, reason: 'malformed' };
  const proof = parsed.data;
  try {
    const challenge = await env.DB.prepare(
      'UPDATE attest_challenges SET consumed_at_ms = ?1 WHERE challenge_id = ?2 AND consumed_at_ms IS NULL AND expires_at_ms > ?1 RETURNING nonce'
    )
      .bind(now, proof.challenge_id)
      .first<{ nonce: string }>();
    if (!challenge) return { verified: false, reason: 'challenge_invalid' };
    if (proof.provider === 'ed25519')
      return await verifyEd25519(env, proof, challenge.nonce, account, now);
    const keyId = await verifyApple(
      env,
      proof,
      challenge.nonce,
      account,
      now,
      root
    );
    return keyId
      ? { verified: true, provider: proof.provider, keyId }
      : { verified: false, reason: 'apple_invalid' };
  } catch {
    return { verified: false, reason: 'verification_failed' };
  }
}
