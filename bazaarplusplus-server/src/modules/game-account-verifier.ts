import { validIdentifier } from '../bundle/manifest';
import { apiError } from '../errors';
import { readBoundedText } from '../http/bounded-text';
import { logEvent } from '../observability';

// Hardcoded upstream origins and read-only paths; never accept a client-supplied URL.
export const OFFICIAL_ACCOUNT_SUMMARY_URL =
  'https://enter.playthebazaar.com/api/Accounts/me/summary';
export const OFFICIAL_SDK_ACCOUNT_URL = 'https://api.playthebazaar.com/account';

export const OFFICIAL_API_MAX_RESPONSE_BYTES = 2 * 1024 * 1024;
const OFFICIAL_API_TIMEOUT_MS = 10_000;
const LEGACY_UUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const SDK_INT64_PATTERN = /^[1-9][0-9]{0,18}$/;
const MAX_INT64 = 9_223_372_036_854_775_807n;

export type GameAuthProvider = 'legacy' | 'sdk';

export interface OfficialGameAccount {
  readonly id: string;
  readonly userName: string;
}

export type VerifyGameAccountInput =
  | {
      readonly authProvider?: 'legacy';
      readonly gameToken: string;
      readonly platform: string;
      readonly flavor: string;
    }
  | {
      readonly authProvider: 'sdk';
      readonly gameToken: string;
      readonly platform?: string;
      readonly flavor?: string;
    };

export function isLegacyUuid(value: string): boolean {
  return LEGACY_UUID_PATTERN.test(value);
}

export function isSdkInt64AccountId(value: string): boolean {
  if (!SDK_INT64_PATTERN.test(value)) return false;
  return BigInt(value) <= MAX_INT64;
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function skipWhitespace(text: string, index: number): number {
  let i = index;
  while (i < text.length) {
    const code = text.charCodeAt(i);
    if (code === 0x20 || code === 0x09 || code === 0x0a || code === 0x0d) {
      i++;
    } else {
      break;
    }
  }
  return i;
}

function scanJsonStringEnd(text: string, quoteStart: number): number {
  let i = quoteStart + 1;
  while (i < text.length) {
    const ch = text[i];
    if (ch === '\\') {
      i += 2;
      continue;
    }
    if (ch === '"') return i + 1;
    i++;
  }
  return -1;
}

function scanJsonValueEnd(text: string, start: number): number {
  const ch = text[start];
  if (ch === '"') return scanJsonStringEnd(text, start);
  if (ch === '{' || ch === '[') {
    let depth = 0;
    let i = start;
    while (i < text.length) {
      const c = text[i];
      if (c === '"') {
        i = scanJsonStringEnd(text, i);
        if (i < 0) return -1;
        continue;
      }
      if (c === '{' || c === '[') {
        depth++;
      } else if (c === '}' || c === ']') {
        depth--;
        if (depth === 0) return i + 1;
      }
      i++;
    }
    return -1;
  }

  let i = start;
  while (i < text.length) {
    const c = text[i];
    if (
      c === ',' ||
      c === '}' ||
      c === ']' ||
      c === ' ' ||
      c === '\t' ||
      c === '\n' ||
      c === '\r'
    ) {
      break;
    }
    i++;
  }
  return i;
}

// Extracts the exact raw JSON token for a top-level property from an already-validated JSON object,
// avoiding IEEE-754 precision loss on int64 IDs above Number.MAX_SAFE_INTEGER.
export function extractTopLevelJsonPropertyRaw(
  rawJson: string,
  targetKey: string
): string | null {
  let i = skipWhitespace(rawJson, 0);
  if (rawJson[i] !== '{') return null;
  i++;

  let found: string | null = null;
  while (i < rawJson.length) {
    i = skipWhitespace(rawJson, i);
    if (rawJson[i] === '}') break;
    if (rawJson[i] !== '"') return null;

    const keyEnd = scanJsonStringEnd(rawJson, i);
    if (keyEnd < 0) return null;
    let key: string;
    try {
      key = JSON.parse(rawJson.slice(i, keyEnd)) as string;
    } catch {
      return null;
    }
    i = skipWhitespace(rawJson, keyEnd);
    if (rawJson[i] !== ':') return null;
    i = skipWhitespace(rawJson, i + 1);

    const valueStart = i;
    const valueEnd = scanJsonValueEnd(rawJson, valueStart);
    if (valueEnd < 0) return null;
    if (key === targetKey) {
      found = rawJson.slice(valueStart, valueEnd);
    }

    i = skipWhitespace(rawJson, valueEnd);
    if (rawJson[i] === ',') {
      i++;
      continue;
    }
    if (rawJson[i] === '}') break;
    return null;
  }
  return found;
}

function parseSdkAccountId(rawJson: string, parsedId: unknown): string | null {
  if (typeof parsedId === 'string') {
    const trimmed = parsedId.trim();
    return isSdkInt64AccountId(trimmed) ? trimmed : null;
  }
  if (typeof parsedId === 'number') {
    const rawToken = extractTopLevelJsonPropertyRaw(rawJson, 'id');
    return rawToken !== null && isSdkInt64AccountId(rawToken) ? rawToken : null;
  }
  return null;
}

type VerificationFailure =
  | 'timeout_or_network'
  | 'unexpected_status'
  | 'response_too_large'
  | 'body_read_failed'
  | 'invalid_json'
  | 'invalid_payload'
  | 'missing_identity'
  | 'token_rejected';

function failureLogger(provider: GameAuthProvider) {
  const start = Date.now();
  return (
    reason: VerificationFailure,
    status?: number,
    details?:
      | { has_id: boolean; has_username: boolean }
      | { max_bytes: number; content_length?: number }
  ) => {
    logEvent('game_api.verify_failed', {
      auth_provider: provider,
      reason,
      upstream_status: status,
      duration_ms: Math.max(0, Date.now() - start),
      ...details
    });
  };
}

async function fetchOfficialJsonText(
  logFailure: ReturnType<typeof failureLogger>,
  url: string,
  headers: Record<string, string>
): Promise<string> {
  let response: Response;
  try {
    response = await fetch(url, {
      method: 'GET',
      headers,
      redirect: 'manual',
      signal: AbortSignal.timeout(OFFICIAL_API_TIMEOUT_MS)
    });
  } catch {
    logFailure('timeout_or_network');
    throw apiError(
      'game_api_unavailable',
      'Official game API is unavailable or timed out'
    );
  }

  if (response.status !== 200)
    await response.body?.cancel().catch(() => undefined);
  if (response.status === 401 || response.status === 403) {
    logFailure('token_rejected', response.status);
    throw apiError(
      'game_token_rejected',
      'Official game API rejected the game access token'
    );
  }
  if (response.status !== 200) {
    logFailure('unexpected_status', response.status);
    throw apiError(
      'game_api_unavailable',
      'Official game API returned an unexpected status'
    );
  }

  let raw: string | null;
  try {
    raw = await readBoundedText(response, OFFICIAL_API_MAX_RESPONSE_BYTES);
  } catch {
    logFailure('body_read_failed', response.status);
    throw apiError(
      'game_api_unavailable',
      'Official game API returned an invalid response'
    );
  }
  if (raw !== null) return raw;

  const header = response.headers.get('Content-Length');
  const length = header !== null && /^\d+$/.test(header) ? Number(header) : NaN;
  logFailure('response_too_large', response.status, {
    max_bytes: OFFICIAL_API_MAX_RESPONSE_BYTES,
    ...(Number.isSafeInteger(length) ? { content_length: length } : {})
  });
  throw apiError(
    'game_api_unavailable',
    'Official game API returned an invalid response'
  );
}

function parseJsonObjectText(
  rawText: string,
  logFailure: ReturnType<typeof failureLogger>
): Record<string, unknown> {
  let body: unknown;
  try {
    body = JSON.parse(rawText);
  } catch {
    logFailure('invalid_json', 200);
    throw apiError(
      'game_api_unavailable',
      'Official game API returned an invalid response'
    );
  }
  if (!isPlainObject(body)) {
    logFailure('invalid_payload', 200);
    throw apiError(
      'game_api_unavailable',
      'Official game API returned an unexpected payload'
    );
  }
  return body;
}

async function verifyLegacyGameAccount(input: {
  readonly gameToken: string;
  readonly platform: string;
  readonly flavor: string;
}): Promise<OfficialGameAccount> {
  const logFailure = failureLogger('legacy');
  const rawText = await fetchOfficialJsonText(
    logFailure,
    OFFICIAL_ACCOUNT_SUMMARY_URL,
    {
      Authorization: `Bearer ${input.gameToken}`,
      'X-Platform': input.platform,
      'X-ClientFlavor': input.flavor,
      Accept: 'application/json'
    }
  );
  const record = parseJsonObjectText(rawText, logFailure);
  const id = typeof record.id === 'string' ? record.id.trim() : '';
  const rawUserName =
    typeof record.userName === 'string' ? record.userName.trim() : '';
  if (!validIdentifier(id) || rawUserName.length === 0) {
    logFailure('missing_identity', 200);
    throw apiError(
      'game_api_unavailable',
      'Official game API response lacked account identity'
    );
  }

  // Keep only id and userName; discard email and all other fields immediately.
  return {
    id,
    userName: rawUserName.slice(0, 128)
  };
}

async function verifySdkGameAccount(input: {
  readonly gameToken: string;
}): Promise<OfficialGameAccount> {
  const logFailure = failureLogger('sdk');
  const rawText = await fetchOfficialJsonText(
    logFailure,
    OFFICIAL_SDK_ACCOUNT_URL,
    {
      Authorization: `Bearer ${input.gameToken}`,
      Accept: 'application/json'
    }
  );
  const record = parseJsonObjectText(rawText, logFailure);
  const id = parseSdkAccountId(rawText, record.id);
  const player = isPlainObject(record.player) ? record.player : null;
  const profile =
    player !== null && isPlainObject(player.profile) ? player.profile : null;
  const rawUserName =
    profile !== null && typeof profile.username === 'string'
      ? profile.username.trim()
      : '';
  const hasId = id !== null && validIdentifier(id);
  const hasUsername = rawUserName.length > 0;
  if (!hasId || !hasUsername) {
    logFailure('missing_identity', 200, {
      has_id: hasId,
      has_username: hasUsername
    });
    throw apiError(
      'game_api_unavailable',
      'Official game API response lacked account identity'
    );
  }

  // Keep only id and username; discard identities and all other fields immediately.
  return {
    id,
    userName: rawUserName.slice(0, 128)
  };
}

export async function verifyOfficialGameAccount(
  input: VerifyGameAccountInput
): Promise<OfficialGameAccount> {
  if (input.authProvider === 'sdk') {
    return verifySdkGameAccount(input);
  }
  return verifyLegacyGameAccount(input);
}
