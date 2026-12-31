import { validIdentifier } from '../bundle/manifest';
import type { Env } from '../env';
import { apiError, HttpError } from '../errors';
import { readBoundedText } from '../http/bounded-text';
import { enforceAccountRateLimit } from '../http/request';
import type { AccountBindResponse } from '../http/schemas';
import { hmacBindCode, maskEmail, normalizeBindCode } from './account-crypto';
import {
  type GameAuthProvider,
  isLegacyUuid,
  isSdkInt64AccountId,
  type OfficialGameAccount,
  type VerifyGameAccountInput,
  verifyOfficialGameAccount
} from './game-account-verifier';
import { isPollTokenPrefix } from './ghost-poll';
import { generateGrantGeneration } from './push-crypto';

const SAFE_HEADER_TOKEN = /^[\x20-\x7e]{1,64}$/;
const MAX_JSON_BODY_BYTES = 16 * 1024;

export function requireCodeSecret(env: Env): string {
  const secret = env.ACCOUNT_CODE_SECRET;
  if (typeof secret !== 'string' || secret.trim().length < 16) {
    throw apiError(
      'internal_error',
      'Account verification secret is not configured'
    );
  }
  return secret.trim();
}

export async function readJsonObject(
  request: Request,
  maxBytes = MAX_JSON_BODY_BYTES
): Promise<Record<string, unknown>> {
  const contentType = request.headers.get('Content-Type') ?? '';
  if (
    contentType !== '' &&
    !contentType.toLowerCase().startsWith('application/json')
  ) {
    throw apiError('invalid_body', 'Request body must be JSON');
  }
  let raw: string | null;
  try {
    raw = await readBoundedText(request, maxBytes);
  } catch {
    throw apiError('invalid_body', 'Failed to read request body');
  }
  if (raw === null)
    throw new HttpError(413, 'invalid_body', 'Request body is too large');
  if (raw.length === 0) {
    throw apiError('invalid_body', 'Request body is empty or too large');
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch {
    throw apiError('invalid_body', 'Request body is not valid JSON');
  }
  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) {
    throw apiError('invalid_body', 'Request body must be a JSON object');
  }
  return parsed as Record<string, unknown>;
}

function requiredString(
  body: Record<string, unknown>,
  field: string,
  maxLength = 4096
): string {
  const value = body[field];
  if (typeof value !== 'string') {
    throw apiError('invalid_body', `${field} must be a string`, {
      details: { field }
    });
  }
  const trimmed = value.trim();
  if (trimmed.length === 0 || trimmed.length > maxLength) {
    throw apiError('invalid_body', `${field} is invalid`, {
      details: { field }
    });
  }
  return trimmed;
}

function requiredHeaderToken(
  body: Record<string, unknown>,
  field: string
): string {
  const value = body[field];
  if (
    typeof value !== 'string' ||
    !SAFE_HEADER_TOKEN.test(value) ||
    !value.trim()
  ) {
    throw apiError('invalid_body', `${field} is invalid`, {
      details: { field }
    });
  }
  return value.trim();
}

function optionalHeaderToken(
  body: Record<string, unknown>,
  field: string
): string | undefined {
  if (body[field] === undefined) return undefined;
  return requiredHeaderToken(body, field);
}

function readAuthProvider(body: Record<string, unknown>): GameAuthProvider {
  const raw = body.auth_provider;
  if (raw === undefined) return 'legacy';
  if (raw === 'legacy' || raw === 'sdk') return raw;
  throw apiError('invalid_body', 'auth_provider is invalid', {
    details: { field: 'auth_provider' }
  });
}

export type GameAccountClaim = VerifyGameAccountInput & {
  readonly gameAccountId: string;
};

export function readGameAccountClaim(
  body: Record<string, unknown>
): GameAccountClaim {
  const authProvider = readAuthProvider(body);
  const gameToken = body.game_token;
  if (
    typeof gameToken !== 'string' ||
    !/^[\x21-\x7e]{1,8192}$/.test(gameToken) ||
    isPollTokenPrefix(gameToken)
  ) {
    throw apiError('invalid_body', 'game_token is invalid', {
      details: { field: 'game_token' }
    });
  }
  const gameAccountId = requiredString(body, 'game_account_id', 128);
  if (
    !validIdentifier(gameAccountId) ||
    (authProvider === 'sdk' && !isSdkInt64AccountId(gameAccountId))
  ) {
    throw apiError('invalid_body', 'game_account_id is invalid', {
      details: { field: 'game_account_id' }
    });
  }
  if (authProvider === 'sdk') {
    return {
      authProvider: 'sdk',
      gameToken,
      gameAccountId,
      platform: optionalHeaderToken(body, 'platform'),
      flavor: optionalHeaderToken(body, 'flavor')
    };
  }
  return {
    authProvider: 'legacy',
    gameToken,
    gameAccountId,
    platform: requiredHeaderToken(body, 'platform'),
    flavor: requiredHeaderToken(body, 'flavor')
  };
}

export async function verifyGameAccountClaim(
  claim: GameAccountClaim
): Promise<OfficialGameAccount> {
  const official = await verifyOfficialGameAccount(claim);
  if (official.id !== claim.gameAccountId) {
    throw apiError(
      'account_mismatch',
      'Official game account ID differs from the claimed game account ID'
    );
  }
  return official;
}

function invalidBindCode(): HttpError {
  return apiError(
    'invalid_bind_code',
    'Bind Code is malformed, unknown, or expired'
  );
}

function alreadyBound(): HttpError {
  return apiError(
    'game_account_already_bound',
    'Game account is linked to another BPP Account; unlink it on bazaarplusplus.com first'
  );
}

function accountAlreadyLinked(): HttpError {
  return apiError(
    'game_account_already_bound',
    'This BPP Account is already linked to a game account'
  );
}

async function findGameAccountOwner(
  db: D1Database,
  gameAccountId: string
): Promise<{ account_id: string } | null> {
  return db
    .prepare(
      `SELECT account_id FROM bpp_accounts WHERE game_account_id = ?1
       UNION ALL
       SELECT account_id FROM bpp_account_game_identities WHERE game_account_id = ?1
       LIMIT 1`
    )
    .bind(gameAccountId)
    .first<{ account_id: string }>();
}

export async function bindGameAccount(
  request: Request,
  env: Env
): Promise<AccountBindResponse> {
  await enforceAccountRateLimit(request, env);
  const secret = requireCodeSecret(env);
  const body = await readJsonObject(request);
  const rawCode = body.bind_code;
  if (typeof rawCode !== 'string') {
    throw apiError('invalid_body', 'bind_code must be a string', {
      details: { field: 'bind_code' }
    });
  }
  const bindCode = normalizeBindCode(rawCode);
  const claim = readGameAccountClaim(body);
  if (bindCode === null) throw invalidBindCode();

  const codeHash = await hmacBindCode(secret, bindCode);

  let code: {
    account_id: string;
    email: string;
    game_account_id: string | null;
  } | null;
  let linkedTo: { account_id: string } | null;
  try {
    code = await env.DB.prepare(
      `SELECT c.account_id, a.email, a.game_account_id
         FROM bpp_bind_codes AS c
         JOIN bpp_accounts AS a ON a.account_id = c.account_id
         WHERE c.code_hash = ?1 AND c.expires_at_ms >= ?2`
    )
      .bind(codeHash, Date.now())
      .first<{
        account_id: string;
        email: string;
        game_account_id: string | null;
      }>();
  } catch {
    throw apiError('storage_unavailable', 'Account storage is unavailable');
  }
  if (code === null) throw invalidBindCode();
  const official = await verifyGameAccountClaim(claim);
  try {
    linkedTo = await findGameAccountOwner(env.DB, official.id);
  } catch {
    throw apiError('storage_unavailable', 'Account storage is unavailable');
  }
  const now = Date.now();
  // Leaves the code in place, so the player can unlink the other account and retry.
  if (linkedTo !== null && linkedTo.account_id !== code.account_id) {
    throw alreadyBound();
  }

  const isLegacyUpgrade =
    code.game_account_id !== null &&
    isLegacyUuid(code.game_account_id) &&
    claim.authProvider === 'sdk' &&
    isSdkInt64AccountId(official.id);

  if (code.game_account_id !== null && !isLegacyUpgrade) {
    throw accountAlreadyLinked();
  }

  // BEFORE triggers enforce cross-table uniqueness across bpp_accounts and
  // bpp_account_game_identities without altering UPDATE meta.changes.
  const updateAccount = isLegacyUpgrade
    ? env.DB.prepare(
        `UPDATE bpp_accounts
         SET game_account_id = ?4, game_user_name = ?6, linked_at_ms = ?3, updated_at_ms = ?3
         WHERE account_id = ?1
           AND game_account_id = ?5
           AND EXISTS (
             SELECT 1 FROM bpp_bind_codes
             WHERE code_hash = ?2 AND account_id = ?1 AND expires_at_ms >= ?3
           )`
      ).bind(
        code.account_id,
        codeHash,
        now,
        official.id,
        code.game_account_id,
        official.userName
      )
    : env.DB.prepare(
        `UPDATE bpp_accounts
         SET game_account_id = ?4, game_user_name = ?5, linked_at_ms = ?3, updated_at_ms = ?3
         WHERE account_id = ?1
           AND game_account_id IS NULL
           AND EXISTS (
             SELECT 1 FROM bpp_bind_codes
             WHERE code_hash = ?2 AND account_id = ?1 AND expires_at_ms >= ?3
           )`
      ).bind(code.account_id, codeHash, now, official.id, official.userName);

  const deleteBindCode = env.DB.prepare(
    `DELETE FROM bpp_bind_codes
     WHERE code_hash = ?1
       AND EXISTS (
         SELECT 1 FROM bpp_accounts
         WHERE account_id = ?2 AND game_account_id = ?3 AND updated_at_ms = ?4
       )`
  ).bind(codeHash, code.account_id, official.id, now);

  const statements: D1PreparedStatement[] = [updateAccount];
  if (isLegacyUpgrade) {
    const nextGeneration = generateGrantGeneration();
    statements.push(
      env.DB.prepare(
        `INSERT INTO bpp_account_game_identities (
           game_account_id, account_id, linked_at_ms
         )
         SELECT ?5, ?1, ?3
         WHERE EXISTS (
           SELECT 1 FROM bpp_accounts
           WHERE account_id = ?1 AND game_account_id = ?4 AND updated_at_ms = ?3
         )
         AND EXISTS (
           SELECT 1 FROM bpp_bind_codes
           WHERE code_hash = ?2 AND account_id = ?1 AND expires_at_ms >= ?3
         )
         AND NOT EXISTS (
           SELECT 1 FROM bpp_account_game_identities
           WHERE game_account_id = ?5 AND account_id = ?1
         )`
      ).bind(code.account_id, codeHash, now, official.id, code.game_account_id),
      env.DB.prepare(
        `UPDATE ghost_inbox
         SET delivery_state = 'skipped', due_at_ms = NULL
         WHERE receiver_account_id = ?5
           AND delivery_state = 'pending'
           AND EXISTS (
             SELECT 1 FROM bpp_accounts
             WHERE account_id = ?1 AND game_account_id = ?4 AND updated_at_ms = ?3
           )
           AND EXISTS (
             SELECT 1 FROM bpp_bind_codes
             WHERE code_hash = ?2 AND account_id = ?1 AND expires_at_ms >= ?3
           )`
      ).bind(code.account_id, codeHash, now, official.id, code.game_account_id),
      env.DB.prepare(
        `UPDATE push_grants
         SET installation_id = NULL,
             token_hmac = NULL,
             token_cipher = NULL,
             revoke_hash = NULL,
             generation = ?6,
             registration_version = registration_version + 1,
             expires_at_ms = ?3
         WHERE account_id = ?5
           AND EXISTS (
             SELECT 1 FROM bpp_accounts
             WHERE account_id = ?1 AND game_account_id = ?4 AND updated_at_ms = ?3
           )
           AND EXISTS (
             SELECT 1 FROM bpp_bind_codes
             WHERE code_hash = ?2 AND account_id = ?1 AND expires_at_ms >= ?3
           )`
      ).bind(
        code.account_id,
        codeHash,
        now,
        official.id,
        code.game_account_id,
        nextGeneration
      ),
      env.DB.prepare(
        `DELETE FROM ghost_poll_grants
         WHERE account_id = ?5
           AND EXISTS (
             SELECT 1 FROM bpp_accounts
             WHERE account_id = ?1 AND game_account_id = ?4 AND updated_at_ms = ?3
           )
           AND EXISTS (
             SELECT 1 FROM bpp_bind_codes
             WHERE code_hash = ?2 AND account_id = ?1 AND expires_at_ms >= ?3
           )`
      ).bind(code.account_id, codeHash, now, official.id, code.game_account_id)
    );
  }
  statements.push(deleteBindCode);

  let results: D1Result[];
  try {
    results = await env.DB.batch(statements);
  } catch {
    // The batch rolled back as a whole, so the code survives. The only
    // constraint it can break is the game account's UNIQUE/PRIMARY KEY link.
    const raced = await findGameAccountOwner(env.DB, official.id).catch(
      () => null
    );
    if (raced !== null && raced.account_id !== code.account_id) {
      throw alreadyBound();
    }
    throw apiError('storage_unavailable', 'Failed to link game account');
  }
  if ((results[0]?.meta?.changes ?? 0) !== 1) {
    throw invalidBindCode();
  }

  return {
    user_name: official.userName,
    email_masked: maskEmail(code.email)
  };
}
