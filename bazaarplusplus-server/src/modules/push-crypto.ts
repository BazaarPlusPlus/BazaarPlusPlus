import { toHex } from '../bundle/hex';
import { fromBase64Url, toBase64Url } from './account-crypto';

const encoder = new TextEncoder();
const decoder = new TextDecoder('utf-8', { fatal: true, ignoreBOM: false });

const HMAC_SUBKEY_DOMAIN = 'bpp-push-token-hmac:v1';
const AES_SUBKEY_DOMAIN = 'bpp-push-token-aes:v1';
const CIPHER_PREFIX = 'v1';
const AES_GCM_IV_BYTES = 12;
const LOCATOR_BYTES = 16;
const GENERATION_BYTES = 16;
const APNS_JWT_REUSE_MS = 45 * 60 * 1000;

export type ApnsEnvironment = 'sandbox' | 'production';

export function readPushTokenSecret(raw: string | undefined): string | null {
  if (typeof raw !== 'string') return null;
  const trimmed = raw.trim();
  return trimmed.length >= 16 ? trimmed : null;
}

async function deriveSubkeyBytes(
  masterSecret: string,
  domain: string
): Promise<ArrayBuffer> {
  const key = await crypto.subtle.importKey(
    'raw',
    encoder.encode(masterSecret),
    { name: 'HMAC', hash: 'SHA-256' },
    false,
    ['sign']
  );
  return crypto.subtle.sign('HMAC', key, encoder.encode(domain));
}

export function generateOpaqueId(byteLength = LOCATOR_BYTES): string {
  const bytes = new Uint8Array(byteLength);
  crypto.getRandomValues(bytes);
  return toBase64Url(bytes);
}

export function generateGrantGeneration(): string {
  return generateOpaqueId(GENERATION_BYTES);
}

export async function hmacPushToken(
  secret: string,
  environment: ApnsEnvironment,
  topic: string,
  normalizedTokenHex: string
): Promise<string> {
  const subkey = await deriveSubkeyBytes(secret, HMAC_SUBKEY_DOMAIN);
  const key = await crypto.subtle.importKey(
    'raw',
    subkey,
    { name: 'HMAC', hash: 'SHA-256' },
    false,
    ['sign']
  );
  const sig = await crypto.subtle.sign(
    'HMAC',
    key,
    encoder.encode(`${environment}:${topic}:${normalizedTokenHex}`)
  );
  return toHex(sig);
}

function tokenAad(
  accountId: string,
  environment: ApnsEnvironment,
  topic: string
): Uint8Array {
  return encoder.encode(`${accountId}:${environment}:${topic}`);
}

export async function encryptPushToken(
  secret: string,
  accountId: string,
  environment: ApnsEnvironment,
  topic: string,
  normalizedTokenHex: string
): Promise<string> {
  const subkey = await deriveSubkeyBytes(secret, AES_SUBKEY_DOMAIN);
  const key = await crypto.subtle.importKey(
    'raw',
    subkey,
    { name: 'AES-GCM' },
    false,
    ['encrypt']
  );
  const iv = new Uint8Array(AES_GCM_IV_BYTES);
  crypto.getRandomValues(iv);
  const ciphertext = await crypto.subtle.encrypt(
    {
      name: 'AES-GCM',
      iv,
      additionalData: tokenAad(accountId, environment, topic)
    },
    key,
    encoder.encode(normalizedTokenHex)
  );
  return `${CIPHER_PREFIX}.${toBase64Url(iv)}.${toBase64Url(new Uint8Array(ciphertext))}`;
}

export async function decryptPushToken(
  secret: string,
  accountId: string,
  environment: ApnsEnvironment,
  topic: string,
  encodedCipher: string
): Promise<string | null> {
  const parts = encodedCipher.split('.');
  if (parts.length !== 3 || parts[0] !== CIPHER_PREFIX) return null;
  const iv = fromBase64Url(parts[1]);
  const ciphertext = fromBase64Url(parts[2]);
  if (iv === null || ciphertext === null || iv.byteLength !== AES_GCM_IV_BYTES)
    return null;

  const subkey = await deriveSubkeyBytes(secret, AES_SUBKEY_DOMAIN);
  const key = await crypto.subtle.importKey(
    'raw',
    subkey,
    { name: 'AES-GCM' },
    false,
    ['decrypt']
  );
  try {
    const plain = await crypto.subtle.decrypt(
      {
        name: 'AES-GCM',
        iv,
        additionalData: tokenAad(accountId, environment, topic)
      },
      key,
      ciphertext
    );
    return decoder.decode(plain);
  } catch {
    return null;
  }
}

function pemToPkcs8Bytes(pem: string): Uint8Array | null {
  const body = pem
    .replace(/\\n/g, '\n')
    .replace(/-----BEGIN PRIVATE KEY-----/g, '')
    .replace(/-----END PRIVATE KEY-----/g, '')
    .replace(/\s+/g, '');
  if (body.length === 0 || !/^[A-Za-z0-9+/=]+$/.test(body)) return null;
  try {
    const binary = atob(body);
    return Uint8Array.from(binary, (c) => c.charCodeAt(0));
  } catch {
    return null;
  }
}

interface CachedApnsJwt {
  readonly cacheKey: string;
  readonly token: string;
  readonly issuedAtMs: number;
}

let cachedApnsJwt: CachedApnsJwt | null = null;

export function clearApnsJwtCache(): void {
  cachedApnsJwt = null;
}

export async function getApnsProviderJwt(
  teamId: string,
  keyId: string,
  privateKeyPem: string,
  nowMs = Date.now()
): Promise<string> {
  const keyDigest = toHex(
    await crypto.subtle.digest('SHA-256', encoder.encode(privateKeyPem))
  );
  const cacheKey = `${teamId}:${keyId}:${keyDigest}`;
  if (
    cachedApnsJwt !== null &&
    cachedApnsJwt.cacheKey === cacheKey &&
    nowMs >= cachedApnsJwt.issuedAtMs &&
    nowMs - cachedApnsJwt.issuedAtMs < APNS_JWT_REUSE_MS
  ) {
    return cachedApnsJwt.token;
  }

  const pkcs8 = pemToPkcs8Bytes(privateKeyPem);
  if (pkcs8 === null) {
    throw new Error('APNs private key PEM is invalid');
  }
  const signingKey = await crypto.subtle.importKey(
    'pkcs8',
    pkcs8,
    { name: 'ECDSA', namedCurve: 'P-256' },
    false,
    ['sign']
  );
  const headerB64 = toBase64Url(
    encoder.encode(JSON.stringify({ alg: 'ES256', kid: keyId }))
  );
  const iat = Math.floor(nowMs / 1000);
  const claimsB64 = toBase64Url(
    encoder.encode(JSON.stringify({ iss: teamId, iat }))
  );
  const signingInput = `${headerB64}.${claimsB64}`;
  // WebCrypto ECDSA returns IEEE P1363 raw (r || s), which JWS ES256 requires directly.
  const signature = await crypto.subtle.sign(
    { name: 'ECDSA', hash: 'SHA-256' },
    signingKey,
    encoder.encode(signingInput)
  );
  const token = `${signingInput}.${toBase64Url(new Uint8Array(signature))}`;
  cachedApnsJwt = { cacheKey, token, issuedAtMs: nowMs };
  return token;
}
