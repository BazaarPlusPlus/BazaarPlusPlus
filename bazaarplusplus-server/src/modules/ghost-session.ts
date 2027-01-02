import { toHex } from '../bundle/hex';
import { validIdentifier } from '../bundle/manifest';
import type { Env } from '../env';
import { apiError } from '../errors';
import { enforceAccountRateLimit } from '../http/request';
import type { GhostSessionResponse } from '../http/schemas';
import { GHOST_SESSION_TTL_MS } from '../limits';
import { logEvent } from '../observability';
import { fromBase64Url, toBase64Url } from './account-crypto';
import {
  readGameAccountClaim,
  readJsonObject,
  requireCodeSecret,
  verifyGameAccountClaim
} from './account-service';
import {
  type Attested,
  isAttestationEnforced,
  verifyClientAttestation
} from './client-attestation';

const GHOST_SESSION_PREFIX = 'bppg1';
const GHOST_SESSION_SIGNING_DOMAIN = 'ghost-session:v1:';
const GHOST_SESSION_MAX_TOKEN_LENGTH = 1024;
const HMAC_SHA256_BYTES = 32;

const encoder = new TextEncoder();
const decoder = new TextDecoder('utf-8', { fatal: true, ignoreBOM: false });

export interface VerifiedGhostSession {
  readonly attested: boolean;
  readonly attestationProvider?: string;
  readonly attestationKeyId?: string;
  readonly gameAccountId: string;
  readonly expiresAtMs: number;
}

export type ParsedBearerToken =
  | { readonly present: false }
  | { readonly present: true; readonly token: string | null };

export async function accountHash(accountId: string): Promise<string> {
  const bytes = new Uint8Array(
    await crypto.subtle.digest('SHA-256', encoder.encode(accountId))
  );
  return toHex(bytes.subarray(0, 8));
}

async function importSessionKey(
  secret: string,
  usage: 'sign' | 'verify'
): Promise<CryptoKey> {
  return crypto.subtle.importKey(
    'raw',
    encoder.encode(secret),
    { name: 'HMAC', hash: 'SHA-256' },
    false,
    [usage]
  );
}

export function parseBearerToken(request: Request): ParsedBearerToken {
  const header = request.headers.get('Authorization');
  if (header === null) return { present: false };
  const match = /^Bearer\s+(\S+)$/i.exec(header.trim());
  return { present: true, token: match?.[1] ?? null };
}

export async function signGhostSessionToken(
  secret: string,
  gameAccountId: string,
  nowMs = Date.now(),
  attestation?: Attested
): Promise<{ readonly sessionToken: string; readonly expiresAtMs: number }> {
  const expiresAtMs = nowMs + GHOST_SESSION_TTL_MS;
  const payloadB64 = toBase64Url(
    encoder.encode(
      JSON.stringify({
        sub: gameAccountId,
        exp: expiresAtMs,
        ...(attestation && {
          att: 1,
          att_p: attestation.provider,
          att_kid: attestation.keyId
        })
      })
    )
  );
  const key = await importSessionKey(secret, 'sign');
  const signature = await crypto.subtle.sign(
    'HMAC',
    key,
    encoder.encode(`${GHOST_SESSION_SIGNING_DOMAIN}${payloadB64}`)
  );
  const sigB64 = toBase64Url(new Uint8Array(signature));
  return {
    sessionToken: `${GHOST_SESSION_PREFIX}.${payloadB64}.${sigB64}`,
    expiresAtMs
  };
}

export async function verifyGhostSessionToken(
  secret: string,
  rawToken: string,
  nowMs = Date.now()
): Promise<VerifiedGhostSession | null> {
  if (
    rawToken.length === 0 ||
    rawToken.length > GHOST_SESSION_MAX_TOKEN_LENGTH
  ) {
    return null;
  }
  const parts = rawToken.split('.');
  if (parts.length !== 3 || parts[0] !== GHOST_SESSION_PREFIX) {
    return null;
  }
  const [, payloadB64, sigB64] = parts;
  if (payloadB64.length === 0 || sigB64.length === 0) {
    return null;
  }
  const sigBytes = fromBase64Url(sigB64);
  if (
    sigBytes === null ||
    sigBytes.byteLength !== HMAC_SHA256_BYTES ||
    toBase64Url(sigBytes) !== sigB64
  ) {
    return null;
  }

  let verified: boolean;
  try {
    const key = await importSessionKey(secret, 'verify');
    verified = await crypto.subtle.verify(
      'HMAC',
      key,
      sigBytes,
      encoder.encode(`${GHOST_SESSION_SIGNING_DOMAIN}${payloadB64}`)
    );
  } catch {
    return null;
  }
  if (!verified) return null;

  const payloadBytes = fromBase64Url(payloadB64);
  if (payloadBytes === null) return null;

  let parsed: unknown;
  try {
    parsed = JSON.parse(decoder.decode(payloadBytes));
  } catch {
    return null;
  }
  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) {
    return null;
  }
  const record = parsed as Record<string, unknown>;
  const sub = record.sub;
  const exp = record.exp;
  if (
    typeof sub !== 'string' ||
    !validIdentifier(sub) ||
    typeof exp !== 'number' ||
    !Number.isSafeInteger(exp) ||
    exp <= nowMs
  ) {
    return null;
  }
  const base = { gameAccountId: sub, expiresAtMs: exp };
  if (
    record.att === 1 &&
    typeof record.att_p === 'string' &&
    typeof record.att_kid === 'string'
  ) {
    return {
      ...base,
      attested: true,
      attestationProvider: record.att_p,
      attestationKeyId: record.att_kid
    };
  }
  return { ...base, attested: false };
}

export function requireAttestation(env: Env, session: VerifiedGhostSession) {
  if (isAttestationEnforced(env) && !session.attested)
    throw apiError('attestation_required', 'Client attestation required');
}

export async function requireGhostSession(
  request: Request,
  env: Env,
  nowMs: number
): Promise<string> {
  const bearer = parseBearerToken(request);
  if (!bearer.present || bearer.token === null) {
    throw apiError('unauthorized', 'A valid Ghost session token is required');
  }
  const secret = requireCodeSecret(env);
  const verified = await verifyGhostSessionToken(secret, bearer.token, nowMs);
  if (verified === null) {
    throw apiError('unauthorized', 'A valid Ghost session token is required');
  }
  requireAttestation(env, verified);
  return verified.gameAccountId;
}

// Grant routes have their own credentials. An optional Ghost bearer never replaces them.
export async function checkPresentedGhostSession(request: Request, env: Env) {
  if (!isAttestationEnforced(env)) return;
  const bearer = parseBearerToken(request);
  if (!bearer.present || !bearer.token?.startsWith(GHOST_SESSION_PREFIX + '.'))
    return;
  const session = await verifyGhostSessionToken(
    requireCodeSecret(env),
    bearer.token
  );
  if (session) requireAttestation(env, session);
}

export async function createGhostSession(
  request: Request,
  env: Env,
  requestId: string
): Promise<GhostSessionResponse> {
  await enforceAccountRateLimit(request, env);
  const secret = requireCodeSecret(env);
  const body = await readJsonObject(request, 48 * 1024);
  const claim = readGameAccountClaim(body);
  const official = await verifyGameAccountClaim(claim);
  const now = Date.now();
  const result =
    body.attestation === undefined
      ? undefined
      : await verifyClientAttestation(env, body.attestation, official.id, now);
  if (!result?.verified && isAttestationEnforced(env)) {
    throw result
      ? apiError('attestation_invalid', 'Client attestation rejected')
      : apiError('attestation_required', 'Client attestation required');
  }
  if (!result) logEvent('attest.unattested', { request_id: requestId });
  else if (result.verified)
    logEvent('attest.verified', { request_id: requestId });
  else
    logEvent('attest.rejected', {
      request_id: requestId,
      reason: result.reason
    });
  const { sessionToken, expiresAtMs } = await signGhostSessionToken(
    secret,
    official.id,
    now,
    result?.verified ? result : undefined
  );
  logEvent('ghost.session.issued', {
    request_id: requestId,
    account_hash: await accountHash(official.id),
    auth_provider: claim.authProvider
  });
  return {
    attested: result?.verified ?? false,
    session_token: sessionToken,
    account_id: official.id,
    expires_at_ms: expiresAtMs
  };
}
