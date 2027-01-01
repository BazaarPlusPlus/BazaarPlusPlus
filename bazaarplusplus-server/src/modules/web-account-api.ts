import { validIdentifier } from '../bundle/manifest';
import { RUN_CONTENT_TYPE } from '../bundle/prefix';
import type { Env } from '../env';
import { apiError, HttpError } from '../errors';
import { jsonError, jsonResponse, readBoundedText } from '../http/json';
import {
  clientRateLimitKey,
  enforceAccountRateLimit,
  enforceRateLimit
} from '../http/request';
import { ReviewShareId } from '../http/schemas';
import type { AccountRecord, WebMeResponse } from '../http/web-schemas';
import { R2_RETENTION_MS } from '../limits';
import { logError } from '../observability';
import {
  BIND_CODE_TTL_MS,
  constantTimeHexEquals,
  generateBindCode,
  generateSessionToken,
  generateSixDigitCode,
  hashPassword,
  hmacBindCode,
  hmacVerificationCode,
  HOURLY_EMAIL_SEND_LIMIT,
  HOURLY_WINDOW_MS,
  normalizeEmail,
  sha256Hex,
  validPasswordLength,
  validSixDigitCode,
  VERIFICATION_CODE_MAX_ATTEMPTS,
  VERIFICATION_CODE_TTL_MS,
  verifyPassword,
  WEB_SESSION_TTL_MS
} from './account-crypto';
import { renderVerificationEmail, sendAccountEmail } from './account-email';
import { requireCodeSecret } from './account-service';
import { isLegacyUuid } from './game-account-verifier';
import { buildRevokePushStatementsForWebAccount } from './ghost-push';
import {
  loadRunReview,
  loadSharedReview,
  mintReviewShare,
  readAccountReviewAchievements,
  syncAccountReviewAchievements
} from './run-reviews';
import { verifyTurnstile } from './turnstile';

const SESSION_COOKIE_NAME = '__Host-bpp_session';
const SESSION_MAX_AGE_SECONDS = Math.floor(WEB_SESSION_TTL_MS / 1000);
const RUN_DETAIL_CACHE_CONTROL = 'private, no-store';

type EmailPurpose = 'register' | 'reset';

function isAllowedOrigin(origin: string, requestUrl: URL): boolean {
  let parsed: URL;
  try {
    parsed = new URL(origin);
  } catch {
    return false;
  }
  if (parsed.origin !== requestUrl.origin) return false;
  if (parsed.protocol === 'https:') {
    return (
      parsed.hostname === 'bazaarplusplus.com' ||
      parsed.hostname === 'www.bazaarplusplus.com' ||
      parsed.hostname === 'bazaarplusplus-site-preview.cauyxy.workers.dev'
    );
  }
  return (
    parsed.protocol === 'http:' &&
    (parsed.hostname === 'localhost' || parsed.hostname === '127.0.0.1')
  );
}

function requireValidPostOrigin(request: Request, requestUrl: URL): void {
  const origin = request.headers.get('Origin');
  if (origin === null || !isAllowedOrigin(origin, requestUrl)) {
    throw new HttpError(403, 'forbidden_origin', 'Origin is not allowed');
  }
}

function readSessionCookie(request: Request): string | null {
  const header = request.headers.get('Cookie');
  if (header === null) return null;
  for (const part of header.split(';')) {
    const equals = part.indexOf('=');
    if (equals <= 0) continue;
    const name = part.slice(0, equals).trim();
    if (name !== SESSION_COOKIE_NAME) continue;
    const value = part.slice(equals + 1).trim();
    return /^[A-Za-z0-9_-]{43}$/.test(value) ? value : null;
  }
  return null;
}

function buildSessionCookie(token: string | null): string {
  if (token === null) {
    return `${SESSION_COOKIE_NAME}=; HttpOnly; Secure; SameSite=Lax; Path=/; Max-Age=0`;
  }
  return `${SESSION_COOKIE_NAME}=${token}; HttpOnly; Secure; SameSite=Lax; Path=/; Max-Age=${SESSION_MAX_AGE_SECONDS}`;
}

interface WebSession {
  readonly accountId: string;
  readonly email: string;
  readonly gameAccountId: string | null;
  readonly gameUserName: string | null;
  readonly linkedAtMs: number | null;
  readonly linkedGameAccountIds: readonly string[];
}

async function authenticateWebSession(
  request: Request,
  db: D1Database
): Promise<WebSession> {
  const token = readSessionCookie(request);
  if (token === null) {
    throw apiError('unauthorized', 'Sign in is required');
  }
  const sessionHash = await sha256Hex(token);
  let rows: Array<{
    account_id: string;
    email: string;
    game_account_id: string | null;
    game_user_name: string | null;
    linked_at_ms: number | null;
    expires_at_ms: number;
    identity_game_account_id: string | null;
  }>;
  try {
    rows = (
      await db
        .prepare(
          `SELECT a.account_id, a.email, a.game_account_id, a.game_user_name, a.linked_at_ms,
                  s.expires_at_ms, i.game_account_id AS identity_game_account_id
           FROM bpp_web_sessions AS s
           JOIN bpp_accounts AS a ON a.account_id = s.account_id
           LEFT JOIN bpp_account_game_identities AS i
             ON i.account_id = a.account_id AND a.game_account_id IS NOT NULL
           WHERE s.session_hash = ?1`
        )
        .bind(sessionHash)
        .all<{
          account_id: string;
          email: string;
          game_account_id: string | null;
          game_user_name: string | null;
          linked_at_ms: number | null;
          expires_at_ms: number;
          identity_game_account_id: string | null;
        }>()
    ).results;
  } catch {
    throw apiError('storage_unavailable', 'Session storage is unavailable');
  }
  const first = rows[0];
  if (first === undefined || first.expires_at_ms < Date.now()) {
    throw apiError('unauthorized', 'Sign in is required');
  }

  let linkedGameAccountIds: readonly string[];
  if (first.game_account_id === null) {
    linkedGameAccountIds = [];
  } else {
    const ids = new Set<string>([first.game_account_id]);
    for (const row of rows) {
      if (row.identity_game_account_id !== null) {
        ids.add(row.identity_game_account_id);
      }
    }
    linkedGameAccountIds = [...ids];
  }

  return {
    accountId: first.account_id,
    email: first.email,
    gameAccountId: first.game_account_id,
    gameUserName: first.game_user_name,
    linkedAtMs: first.linked_at_ms,
    linkedGameAccountIds
  };
}

// The session row is inserted only while `guard` (SQL over ?5 and later) holds,
// so a session never outlives the check that granted it: the guard runs in the
// same statement as the insert.
async function newSession(
  db: D1Database,
  accountId: string,
  now: number,
  guard: string,
  ...guardBindings: unknown[]
): Promise<{ cookie: string; statement: D1PreparedStatement }> {
  const token = generateSessionToken();
  const statement = db
    .prepare(
      `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
       SELECT ?1, ?2, ?3, ?4 WHERE ${guard}`
    )
    .bind(
      await sha256Hex(token),
      accountId,
      now,
      now + WEB_SESSION_TTL_MS,
      ...guardBindings
    );
  return { cookie: buildSessionCookie(token), statement };
}

const MAX_JSON_BODY_BYTES = 16 * 1024;

async function readOptionalJsonObject(request: Request) {
  return readJsonObject(request, true);
}

async function readJsonObject(
  request: Request,
  optional = false
): Promise<Record<string, unknown>> {
  const text = await readBoundedText(request, MAX_JSON_BODY_BYTES);
  if (optional && text === '') return {};
  if (
    request.headers.get('Content-Type')?.split(';')[0].trim().toLowerCase() !==
    'application/json'
  ) {
    throw apiError('invalid_body', 'Request body must be JSON');
  }
  if (optional && text.trim() === '') return {};
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    throw apiError('invalid_body', 'Request body is not valid JSON');
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    throw apiError('invalid_body', 'Request body must be a JSON object');
  }
  return value as Record<string, unknown>;
}

interface ExpectedSessionGuard {
  expectedEmail?: string;
  expectedLinkedAtMs?: number | null;
}

function readExpectedSessionGuard(
  body: Record<string, unknown>
): ExpectedSessionGuard {
  const guard: ExpectedSessionGuard = {};
  if (body.expected_email !== undefined) {
    const email =
      typeof body.expected_email === 'string'
        ? normalizeEmail(body.expected_email)
        : null;
    if (email === null) {
      throw apiError('invalid_body', 'expected_email is invalid', {
        details: { field: 'expected_email' }
      });
    }
    guard.expectedEmail = email;
  }
  if (body.expected_linked_at_ms !== undefined) {
    const raw = body.expected_linked_at_ms;
    if (
      raw !== null &&
      (typeof raw !== 'number' || !Number.isSafeInteger(raw) || raw < 0)
    ) {
      throw apiError(
        'invalid_body',
        'expected_linked_at_ms must be a non-negative integer or null',
        { details: { field: 'expected_linked_at_ms' } }
      );
    }
    guard.expectedLinkedAtMs = raw;
  }
  return guard;
}

function assertExpectedSession(
  session: WebSession,
  guard: ExpectedSessionGuard
): void {
  if (
    guard.expectedEmail !== undefined &&
    session.email !== guard.expectedEmail
  ) {
    throw apiError(
      'account_mismatch',
      'Signed-in account does not match the requested account'
    );
  }
  if (
    guard.expectedLinkedAtMs !== undefined &&
    session.linkedAtMs !== guard.expectedLinkedAtMs
  ) {
    throw apiError('account_mismatch', 'Account link state has changed');
  }
}

function readEmail(body: Record<string, unknown>): string {
  const email =
    typeof body.email === 'string' ? normalizeEmail(body.email) : null;
  if (email === null) {
    throw apiError('invalid_body', 'email is invalid', {
      details: { field: 'email' }
    });
  }
  return email;
}

function readPassword(body: Record<string, unknown>): string {
  if (typeof body.password !== 'string') {
    throw apiError('invalid_body', 'password must be a string', {
      details: { field: 'password' }
    });
  }
  return body.password;
}

function readNewPassword(body: Record<string, unknown>): string {
  const password = readPassword(body);
  if (!validPasswordLength(password)) {
    throw apiError(
      'invalid_password',
      'Password must be 8 to 128 characters long'
    );
  }
  return password;
}

function invalidVerificationCode(): HttpError {
  return apiError(
    'invalid_verification_code',
    'Verification code is invalid, expired, or exceeded max attempts'
  );
}

function readVerificationCode(body: Record<string, unknown>): string {
  const code = typeof body.code === 'string' ? body.code.trim() : '';
  if (!validSixDigitCode(code)) throw invalidVerificationCode();
  return code;
}

async function findAccountByEmail(
  db: D1Database,
  email: string
): Promise<{ account_id: string; password_hash: string } | null> {
  try {
    return await db
      .prepare(
        `SELECT account_id, password_hash FROM bpp_accounts WHERE email = ?1`
      )
      .bind(email)
      .first();
  } catch {
    throw apiError('storage_unavailable', 'Account storage is unavailable');
  }
}

// Sends a code unless the email reached its hourly cap; the caller answers
// 200 either way, so the response never tells whether a code went out.
async function sendEmailChallenge(
  env: Env,
  secret: string,
  email: string,
  purpose: EmailPurpose
): Promise<void> {
  const now = Date.now();
  const challengeId = crypto.randomUUID();
  const code = generateSixDigitCode();
  const codeHmac = await hmacVerificationCode(
    secret,
    purpose,
    challengeId,
    email,
    code
  );
  try {
    const result = await env.DB.prepare(
      `INSERT INTO bpp_email_challenges (
        challenge_id, purpose, email, code_hmac, attempts, created_at_ms, expires_at_ms
      ) SELECT ?1, ?2, ?3, ?4, 0, ?5, ?6
      WHERE (SELECT COUNT(*) FROM bpp_email_challenges
             WHERE email = ?3 AND created_at_ms >= ?7) < ?8
        AND NOT EXISTS (SELECT 1 FROM bpp_email_challenges
             WHERE email = ?3 AND purpose = ?2 AND created_at_ms > ?9)`
    )
      .bind(
        challengeId,
        purpose,
        email,
        codeHmac,
        now,
        now + VERIFICATION_CODE_TTL_MS,
        now - HOURLY_WINDOW_MS,
        HOURLY_EMAIL_SEND_LIMIT,
        now - 60_000
      )
      .run();
    if (result.meta.changes === 0) return;
  } catch {
    throw apiError('storage_unavailable', 'Failed to store email challenge');
  }
  try {
    await sendAccountEmail(
      env,
      email,
      renderVerificationEmail({ purpose, code })
    );
  } catch (error) {
    await env.DB.prepare(
      `DELETE FROM bpp_email_challenges WHERE challenge_id = ?1`
    )
      .bind(challengeId)
      .run()
      .catch(() => undefined);
    throw error;
  }
}

interface EmailChallengeRow {
  challenge_id: string;
  code_hmac: string;
}

interface VerifiedChallenge {
  readonly consume: D1PreparedStatement;
  // SQL true once this request's `consume` ran (binds ?5 = challenge id, ?6 = now).
  readonly consumedGuard: string;
  readonly guardBindings: readonly [string, number];
}

// Reserve an attempt before comparing the code. Consumption still commits
// together with the account change, so a failed batch can retry within budget.
async function verifyEmailChallenge(
  env: Env,
  secret: string,
  email: string,
  purpose: EmailPurpose,
  code: string,
  now: number
): Promise<VerifiedChallenge> {
  await enforceRateLimit(
    env.LOGIN_EMAIL_RATE_LIMITER,
    `otp-confirm:${purpose}:${email}`
  );
  let challenge: EmailChallengeRow | null;
  try {
    challenge = await env.DB.prepare(
      `UPDATE bpp_email_challenges SET attempts = attempts + 1
       WHERE challenge_id = (
         SELECT challenge_id FROM bpp_email_challenges
         WHERE email = ?1 AND purpose = ?2
         ORDER BY created_at_ms DESC LIMIT 1
       )
       AND consumed_at_ms IS NULL AND expires_at_ms >= ?3 AND attempts < ?4
       RETURNING challenge_id, code_hmac`
    )
      .bind(email, purpose, now, VERIFICATION_CODE_MAX_ATTEMPTS)
      .first<EmailChallengeRow>();
  } catch {
    throw apiError('storage_unavailable', 'Account storage is unavailable');
  }
  if (challenge === null) throw invalidVerificationCode();

  const expected = await hmacVerificationCode(
    secret,
    purpose,
    challenge.challenge_id,
    email,
    code
  );
  if (!constantTimeHexEquals(expected, challenge.code_hmac)) {
    throw invalidVerificationCode();
  }

  return {
    consume: env.DB.prepare(
      `UPDATE bpp_email_challenges
       SET consumed_at_ms = ?1
       WHERE challenge_id = ?2
         AND consumed_at_ms IS NULL
         AND attempts <= ?3
         AND expires_at_ms >= ?1`
    ).bind(now, challenge.challenge_id, VERIFICATION_CODE_MAX_ATTEMPTS),
    consumedGuard: `EXISTS (
      SELECT 1 FROM bpp_email_challenges
      WHERE challenge_id = ?5 AND consumed_at_ms = ?6
    )`,
    guardBindings: [challenge.challenge_id, now]
  };
}

function signedIn(email: string, cookie: string, requestId: string): Response {
  return jsonResponse(
    { email },
    { status: 200, requestId, headers: { 'Set-Cookie': cookie } }
  );
}

function ok(requestId: string, headers?: HeadersInit): Response {
  return jsonResponse({ ok: true }, { status: 200, requestId, headers });
}

async function handleRegisterStart(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const secret = requireCodeSecret(env);
  const body = await readJsonObject(request);
  const email = readEmail(body);
  await verifyTurnstile(request, env, body, 'register');
  if ((await findAccountByEmail(env.DB, email)) === null) {
    await sendEmailChallenge(env, secret, email, 'register');
  }
  return ok(requestId);
}

async function handleRegisterConfirm(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const secret = requireCodeSecret(env);
  const body = await readJsonObject(request);
  const email = readEmail(body);
  const password = readNewPassword(body);
  const code = readVerificationCode(body);
  const now = Date.now();
  const challenge = await verifyEmailChallenge(
    env,
    secret,
    email,
    'register',
    code,
    now
  );

  const accountId = crypto.randomUUID();
  const passwordHash = await hashPassword(password);
  const session = await newSession(
    env.DB,
    accountId,
    now,
    `EXISTS (SELECT 1 FROM bpp_accounts WHERE account_id = ?5)`,
    accountId
  );
  let results: D1Result[];
  try {
    results = await env.DB.batch([
      challenge.consume,
      env.DB.prepare(
        `INSERT INTO bpp_accounts (account_id, email, password_hash, created_at_ms, updated_at_ms)
         SELECT ?1, ?2, ?3, ?4, ?4 WHERE ${challenge.consumedGuard}`
      ).bind(accountId, email, passwordHash, now, ...challenge.guardBindings),
      session.statement
    ]);
  } catch {
    const existing = await findAccountByEmail(env.DB, email).catch(() => null);
    if (existing !== null) {
      throw apiError(
        'email_already_registered',
        'A BPP Account already uses this email'
      );
    }
    throw apiError('storage_unavailable', 'Failed to create account');
  }
  if ((results[1]?.meta?.changes ?? 0) !== 1) throw invalidVerificationCode();
  return signedIn(email, session.cookie, requestId);
}

async function handleLogin(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const body = await readJsonObject(request);
  const email = readEmail(body);
  const password = readPassword(body);
  // Before the per-email limiter, so requests without a solved check cannot
  // spend another player's login quota.
  await verifyTurnstile(request, env, body, 'login');
  // Counted for unknown emails too, so 429 never tells which emails exist.
  await enforceRateLimit(env.LOGIN_EMAIL_RATE_LIMITER, email);

  const account = await findAccountByEmail(env.DB, email);
  const valid = await verifyPassword(password, account?.password_hash ?? null);
  if (account === null || !valid) {
    throw apiError('invalid_credentials', 'Email or password is wrong');
  }
  // The session is created only while the verified hash is still current, so a
  // password reset that lands during verification is never undone by this login.
  const session = await newSession(
    env.DB,
    account.account_id,
    Date.now(),
    `EXISTS (SELECT 1 FROM bpp_accounts WHERE account_id = ?2 AND password_hash = ?5)`,
    account.password_hash
  );
  let inserted: D1Result;
  try {
    inserted = await session.statement.run();
  } catch {
    throw apiError('storage_unavailable', 'Failed to create web session');
  }
  if ((inserted.meta?.changes ?? 0) !== 1) {
    throw apiError('invalid_credentials', 'Email or password is wrong');
  }
  return signedIn(email, session.cookie, requestId);
}

async function handleResetStart(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const secret = requireCodeSecret(env);
  const body = await readJsonObject(request);
  const email = readEmail(body);
  await verifyTurnstile(request, env, body, 'reset');
  if ((await findAccountByEmail(env.DB, email)) !== null) {
    await sendEmailChallenge(env, secret, email, 'reset');
  }
  return ok(requestId);
}

async function handleResetConfirm(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const secret = requireCodeSecret(env);
  const body = await readJsonObject(request);
  const email = readEmail(body);
  const password = readNewPassword(body);
  const code = readVerificationCode(body);
  const now = Date.now();
  const challenge = await verifyEmailChallenge(
    env,
    secret,
    email,
    'reset',
    code,
    now
  );

  const account = await findAccountByEmail(env.DB, email);
  if (account === null) throw invalidVerificationCode();
  const passwordHash = await hashPassword(password);
  const session = await newSession(
    env.DB,
    account.account_id,
    now,
    challenge.consumedGuard,
    ...challenge.guardBindings
  );
  let results: D1Result[];
  try {
    results = await env.DB.batch([
      challenge.consume,
      env.DB.prepare(
        `UPDATE bpp_accounts SET password_hash = ?1, updated_at_ms = ?2
         WHERE account_id = ?3 AND ${challenge.consumedGuard}`
      ).bind(
        passwordHash,
        now,
        account.account_id,
        null,
        ...challenge.guardBindings
      ),
      env.DB.prepare(
        `DELETE FROM bpp_web_sessions
         WHERE account_id = ?1 AND ${challenge.consumedGuard}`
      ).bind(account.account_id, null, null, null, ...challenge.guardBindings),
      session.statement
    ]);
  } catch {
    throw apiError('storage_unavailable', 'Failed to reset password');
  }
  if ((results[1]?.meta?.changes ?? 0) !== 1) throw invalidVerificationCode();
  return signedIn(email, session.cookie, requestId);
}

async function handleLogout(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const guard = readExpectedSessionGuard(await readOptionalJsonObject(request));
  const token = readSessionCookie(request);
  if (token !== null) {
    const sessionHash = await sha256Hex(token);
    if (guard.expectedEmail !== undefined) {
      let row: { email: string; expires_at_ms: number } | null;
      try {
        row = await env.DB.prepare(
          `SELECT a.email, s.expires_at_ms
           FROM bpp_web_sessions AS s
           JOIN bpp_accounts AS a ON a.account_id = s.account_id
           WHERE s.session_hash = ?1`
        )
          .bind(sessionHash)
          .first();
      } catch {
        throw apiError('storage_unavailable', 'Session storage is unavailable');
      }
      if (
        row !== null &&
        row.expires_at_ms >= Date.now() &&
        row.email !== guard.expectedEmail
      ) {
        throw apiError(
          'account_mismatch',
          'Signed-in account does not match the requested account'
        );
      }
    }
    try {
      await env.DB.prepare(
        `DELETE FROM bpp_web_sessions WHERE session_hash = ?1`
      )
        .bind(sessionHash)
        .run();
    } catch {
      throw apiError('storage_unavailable', 'Failed to revoke session', {
        headers: { 'Set-Cookie': buildSessionCookie(null) }
      });
    }
  }
  return ok(requestId, { 'Set-Cookie': buildSessionCookie(null) });
}

async function handleGetMe(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  const session = await authenticateWebSession(request, env.DB);
  const body: WebMeResponse = {
    email: session.email,
    game:
      session.gameAccountId === null || session.linkedAtMs === null
        ? null
        : {
            user_name: session.gameUserName,
            linked_at_ms: session.linkedAtMs,
            can_upgrade_sdk: isLegacyUuid(session.gameAccountId)
          }
  };
  return jsonResponse(body, { status: 200, requestId });
}

function uploaderPredicate(count: number, startParam: number): string {
  if (count === 1) return `uploader_account_id = ?${startParam}`;
  const placeholders = Array.from(
    { length: count },
    (_, index) => `?${startParam + index}`
  ).join(', ');
  return `uploader_account_id IN (${placeholders})`;
}

const RECORD_COLUMNS = `run_id, hero, victories, losses, prestige, final_player_rank,
  final_player_rating, final_player_rating_delta, final_player_peak_rating, ended_at_ms`;

// Far above what one player uploads in 8 days, so it only bounds the read when
// someone floods Bundles that claim another player's id.
const RECORDS_LIMIT = 1000;

function recordWindowStart(): number {
  return Date.now() - R2_RETENTION_MS;
}

async function handleListRuns(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  const session = await authenticateWebSession(request, env.DB);
  const gameAccountIds = session.linkedGameAccountIds;
  let runs: AccountRecord[] = [];
  if (gameAccountIds.length > 0) {
    const idCount = gameAccountIds.length;
    const sinceParam = idCount + 1;
    const limitParam = idCount + 2;
    try {
      runs = (
        await env.DB.prepare(
          `SELECT ${RECORD_COLUMNS}
           FROM bundles INDEXED BY idx_bundles_uploader_stored
           WHERE ${uploaderPredicate(idCount, 1)}
             AND stored_at_ms >= ?${sinceParam}
             AND ended_at_ms IS NOT NULL
           ORDER BY stored_at_ms DESC, bundle_id DESC
           LIMIT ?${limitParam}`
        )
          .bind(...gameAccountIds, recordWindowStart(), RECORDS_LIMIT)
          .all<AccountRecord>()
      ).results;
    } catch {
      throw apiError('storage_unavailable', 'Records query failed');
    }
  }
  return jsonResponse({ runs }, { status: 200, requestId });
}

async function handleGetReviewAchievements(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const session = await authenticateWebSession(request, env.DB);
  const gameAccountIds = session.linkedGameAccountIds;
  if (gameAccountIds.length === 0) {
    return jsonResponse(
      { totalReviewed: 0, titles: {}, badges: {} },
      { status: 200, requestId }
    );
  }
  const idCount = gameAccountIds.length;
  const sinceParam = idCount + 1;
  let runIds: string[];
  try {
    const { results } = await env.DB.prepare(
      `SELECT run_id FROM bundles INDEXED BY idx_bundles_uploader_stored
       WHERE ${uploaderPredicate(idCount, 1)}
         AND stored_at_ms >= ?${sinceParam}
         AND ended_at_ms IS NOT NULL
       ORDER BY stored_at_ms DESC, bundle_id DESC LIMIT ?${sinceParam + 1}`
    )
      .bind(...gameAccountIds, recordWindowStart(), RECORDS_LIMIT)
      .all<{ run_id: string }>();
    runIds = results.map(({ run_id }) => run_id);
  } catch {
    throw apiError('storage_unavailable', 'Records query failed');
  }
  const achievements = await readAccountReviewAchievements(
    env.REVIEWS_DB,
    session.accountId,
    runIds
  );
  return jsonResponse(achievements, { status: 200, requestId });
}

function runNotFound(): HttpError {
  return apiError('not_found', 'Run not found');
}

type RecordRow = AccountRecord & {
  days: number | null;
  object_key: string;
  run_offset: number;
  run_length: number;
};

async function findOwnedRun(
  db: D1Database,
  session: WebSession,
  runId: string,
  includeShareDays = false
): Promise<RecordRow> {
  const gameAccountIds = session.linkedGameAccountIds;
  if (gameAccountIds.length === 0) throw runNotFound();
  const idCount = gameAccountIds.length;
  const sinceParam = idCount + 1;
  const runIdParam = idCount + 2;
  let row: RecordRow | null;
  try {
    row = await db
      .prepare(
        `SELECT ${RECORD_COLUMNS}, object_key, run_offset, run_length,
                ${
                  includeShareDays
                    ? `(SELECT MAX(g.day) FROM ghost_battle_summaries g
                 WHERE g.bundle_id = bundles.bundle_id AND g.is_final_battle = 1)`
                    : 'NULL'
                } AS days
         FROM bundles
         WHERE run_id = ?${runIdParam}
           AND ${uploaderPredicate(idCount, 1)}
           AND stored_at_ms >= ?${sinceParam}
           AND ended_at_ms IS NOT NULL`
      )
      .bind(...gameAccountIds, recordWindowStart(), runId)
      .first<RecordRow>();
  } catch {
    throw apiError('storage_unavailable', 'Records query failed');
  }
  if (row === null) throw runNotFound();
  return row;
}

async function handleGetRun(
  request: Request,
  env: Env,
  requestId: string,
  runId: string
): Promise<Response> {
  const session = await authenticateWebSession(request, env.DB);
  const row = await findOwnedRun(env.DB, session, runId);
  const run: AccountRecord = {
    run_id: row.run_id,
    hero: row.hero,
    victories: row.victories,
    losses: row.losses,
    prestige: row.prestige,
    final_player_rank: row.final_player_rank,
    final_player_rating: row.final_player_rating,
    final_player_rating_delta: row.final_player_rating_delta,
    final_player_peak_rating: row.final_player_peak_rating,
    ended_at_ms: row.ended_at_ms
  };
  return jsonResponse({ run }, { status: 200, requestId });
}

async function handleGetRunPayload(
  request: Request,
  env: Env,
  requestId: string,
  runId: string
): Promise<Response> {
  const session = await authenticateWebSession(request, env.DB);
  await enforceRateLimit(env.WEB_READ_RATE_LIMITER, session.accountId);
  const row = await findOwnedRun(env.DB, session, runId);
  let object: R2ObjectBody | null;
  try {
    object = await env.BUNDLE_BUCKET.get(row.object_key, {
      range: { offset: row.run_offset, length: row.run_length }
    });
  } catch {
    throw apiError('storage_unavailable', 'Bundle storage is unavailable');
  }
  if (object === null) throw runNotFound();
  return new Response(object.body, {
    status: 200,
    headers: {
      'Content-Type': RUN_CONTENT_TYPE,
      'X-Content-Type-Options': 'nosniff',
      'Referrer-Policy': 'no-referrer',
      'Content-Length': String(row.run_length),
      'Cache-Control': RUN_DETAIL_CACHE_CONTROL,
      'X-Request-Id': requestId
    }
  });
}

/** The encounter-choice review of one of the session's records. */
async function handleGetRunReview(
  request: Request,
  env: Env,
  requestId: string,
  runId: string
): Promise<Response> {
  const session = await authenticateWebSession(request, env.DB);
  await enforceRateLimit(env.WEB_READ_RATE_LIMITER, session.accountId);
  await findOwnedRun(env.DB, session, runId);
  const review = await loadRunReview(env.REVIEWS_DB, runId);
  if (review === null) throw apiError('not_found', 'Run review not found');
  await syncAccountReviewAchievements(env.REVIEWS_DB, session.accountId, [
    runId
  ]).catch(() =>
    logError('d1.review_achievements.sync_failed', { request_id: requestId })
  );
  return jsonResponse(review, { status: 200, requestId });
}

async function handleShareRunReview(
  request: Request,
  env: Env,
  requestId: string,
  runId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const session = await authenticateWebSession(request, env.DB);
  const record = await findOwnedRun(env.DB, session, runId, true);
  const share = await mintReviewShare(
    env.REVIEWS_DB,
    session.accountId,
    record
  );
  if (share === null) throw apiError('not_found', 'Run review not found');
  return jsonResponse(share, { status: 200, requestId });
}

async function handleSharedReview(
  request: Request,
  env: Env,
  requestId: string,
  shareId: string
): Promise<Response> {
  await enforceRateLimit(
    env.SHARED_REVIEW_RATE_LIMITER,
    clientRateLimitKey(request)
  );
  const review = await loadSharedReview(env.REVIEWS_DB, shareId);
  const now = Date.now();
  if (review === null || review.expiresAtMs <= now)
    throw apiError('not_found', 'Shared review not found');
  const maxAge = Math.min(300, Math.floor((review.expiresAtMs - now) / 1000));
  const response = jsonResponse(review, { status: 200, requestId });
  response.headers.set('Cache-Control', `public, max-age=${maxAge}`);
  return response;
}

async function handleBindCode(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const secret = requireCodeSecret(env);
  const session = await authenticateWebSession(request, env.DB);
  const guard = readExpectedSessionGuard(await readOptionalJsonObject(request));
  assertExpectedSession(session, guard);
  if (session.gameAccountId !== null && !isLegacyUuid(session.gameAccountId)) {
    throw apiError(
      'game_account_already_bound',
      'This BPP Account is already linked to a game account'
    );
  }
  const now = Date.now();
  const code = generateBindCode();
  const expiresAtMs = now + BIND_CODE_TTL_MS;
  let result: D1Result;
  try {
    const statement =
      guard.expectedLinkedAtMs !== undefined
        ? env.DB.prepare(
            `INSERT INTO bpp_bind_codes (code_hash, account_id, created_at_ms, expires_at_ms)
             SELECT ?1, account_id, ?3, ?4
             FROM bpp_accounts
             WHERE account_id = ?2
               AND linked_at_ms IS ?5
               AND game_account_id IS ?6
             ON CONFLICT(account_id) DO UPDATE SET
               code_hash = excluded.code_hash,
               created_at_ms = excluded.created_at_ms,
               expires_at_ms = excluded.expires_at_ms`
          ).bind(
            await hmacBindCode(secret, code),
            session.accountId,
            now,
            expiresAtMs,
            guard.expectedLinkedAtMs,
            session.gameAccountId
          )
        : env.DB.prepare(
            `INSERT INTO bpp_bind_codes (code_hash, account_id, created_at_ms, expires_at_ms)
             VALUES (?1, ?2, ?3, ?4)
             ON CONFLICT(account_id) DO UPDATE SET
               code_hash = excluded.code_hash,
               created_at_ms = excluded.created_at_ms,
               expires_at_ms = excluded.expires_at_ms`
          ).bind(
            await hmacBindCode(secret, code),
            session.accountId,
            now,
            expiresAtMs
          );
    result = await statement.run();
  } catch {
    throw apiError('storage_unavailable', 'Failed to store Bind Code');
  }
  if (
    guard.expectedLinkedAtMs !== undefined &&
    (result.meta?.changes ?? 0) !== 1
  ) {
    throw apiError('account_mismatch', 'Account link state has changed');
  }
  return jsonResponse(
    { code, expires_at_ms: expiresAtMs },
    { status: 200, requestId }
  );
}

async function handleUnlink(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const session = await authenticateWebSession(request, env.DB);
  const guard = readExpectedSessionGuard(await readOptionalJsonObject(request));
  assertExpectedSession(session, guard);
  let results: D1Result[];
  const now = Date.now();
  try {
    results =
      guard.expectedLinkedAtMs !== undefined
        ? await env.DB.batch([
            ...buildRevokePushStatementsForWebAccount(
              env.DB,
              session.accountId,
              now,
              {
                expectedLinkedAtMs: guard.expectedLinkedAtMs,
                expectedGameAccountId: session.gameAccountId
              }
            ),
            env.DB.prepare(
              `DELETE FROM bpp_bind_codes
               WHERE account_id = ?1
                 AND EXISTS (
                   SELECT 1 FROM bpp_accounts
                   WHERE account_id = ?1
                     AND linked_at_ms IS ?2
                     AND game_account_id IS ?3
                 )`
            ).bind(
              session.accountId,
              guard.expectedLinkedAtMs,
              session.gameAccountId
            ),
            env.DB.prepare(
              `DELETE FROM bpp_account_game_identities
               WHERE account_id = ?1
                 AND EXISTS (
                   SELECT 1 FROM bpp_accounts
                   WHERE account_id = ?1
                     AND linked_at_ms IS ?2
                     AND game_account_id IS ?3
                 )`
            ).bind(
              session.accountId,
              guard.expectedLinkedAtMs,
              session.gameAccountId
            ),
            env.DB.prepare(
              `UPDATE bpp_accounts
               SET game_account_id = NULL, game_user_name = NULL, linked_at_ms = NULL, updated_at_ms = ?2
               WHERE account_id = ?1
                 AND linked_at_ms IS ?3
                 AND game_account_id IS ?4`
            ).bind(
              session.accountId,
              now,
              guard.expectedLinkedAtMs,
              session.gameAccountId
            )
          ])
        : await env.DB.batch([
            ...buildRevokePushStatementsForWebAccount(
              env.DB,
              session.accountId,
              now
            ),
            env.DB.prepare(
              `DELETE FROM bpp_bind_codes WHERE account_id = ?1`
            ).bind(session.accountId),
            env.DB.prepare(
              `DELETE FROM bpp_account_game_identities WHERE account_id = ?1`
            ).bind(session.accountId),
            env.DB.prepare(
              `UPDATE bpp_accounts
               SET game_account_id = NULL, game_user_name = NULL, linked_at_ms = NULL, updated_at_ms = ?2
               WHERE account_id = ?1`
            ).bind(session.accountId, now)
          ]);
  } catch {
    throw apiError('storage_unavailable', 'Failed to unlink game account');
  }
  if (
    guard.expectedLinkedAtMs !== undefined &&
    (results.at(-1)?.meta?.changes ?? 0) < 1
  ) {
    throw apiError('account_mismatch', 'Account link state has changed');
  }
  return ok(requestId);
}

async function handleDeleteAccount(
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  await enforceAccountRateLimit(request, env);
  const session = await authenticateWebSession(request, env.DB);
  const body = await readJsonObject(request);
  const guard = readExpectedSessionGuard(body);
  assertExpectedSession(session, guard);
  const password = readPassword(body);
  await enforceRateLimit(
    env.LOGIN_EMAIL_RATE_LIMITER,
    `delete:${session.email}`
  );
  const account = await findAccountByEmail(env.DB, session.email);
  if (
    account === null ||
    !(await verifyPassword(password, account.password_hash))
  ) {
    throw apiError('invalid_credentials', 'Email or password is wrong');
  }
  const now = Date.now();
  let results: D1Result[];
  try {
    results =
      guard.expectedLinkedAtMs !== undefined
        ? await env.DB.batch([
            ...buildRevokePushStatementsForWebAccount(
              env.DB,
              session.accountId,
              now,
              {
                expectedLinkedAtMs: guard.expectedLinkedAtMs,
                expectedGameAccountId: session.gameAccountId
              }
            ),
            env.DB.prepare(
              `DELETE FROM bpp_email_challenges
               WHERE email = ?1
                 AND EXISTS (
                   SELECT 1 FROM bpp_accounts
                   WHERE account_id = ?2
                     AND linked_at_ms IS ?3
                     AND game_account_id IS ?4
                 )`
            ).bind(
              session.email,
              session.accountId,
              guard.expectedLinkedAtMs,
              session.gameAccountId
            ),
            env.DB.prepare(
              `DELETE FROM bpp_accounts
               WHERE account_id = ?1
                 AND linked_at_ms IS ?2
                 AND game_account_id IS ?3`
            ).bind(
              session.accountId,
              guard.expectedLinkedAtMs,
              session.gameAccountId
            )
          ])
        : await env.DB.batch([
            ...buildRevokePushStatementsForWebAccount(
              env.DB,
              session.accountId,
              now
            ),
            env.DB.prepare(
              `DELETE FROM bpp_email_challenges WHERE email = ?1`
            ).bind(session.email),
            env.DB.prepare(
              `DELETE FROM bpp_accounts WHERE account_id = ?1`
            ).bind(session.accountId)
          ]);
  } catch {
    throw apiError('storage_unavailable', 'Failed to delete account');
  }
  if (
    guard.expectedLinkedAtMs !== undefined &&
    (results.at(-1)?.meta?.changes ?? 0) < 1
  ) {
    throw apiError('account_mismatch', 'Account link state has changed');
  }
  try {
    await env.REVIEWS_DB.batch([
      env.REVIEWS_DB.prepare(
        'DELETE FROM review_shares WHERE owner_account_id = ?1'
      ).bind(session.accountId),
      env.REVIEWS_DB.prepare(
        'DELETE FROM account_review_achievements WHERE account_id = ?1'
      ).bind(session.accountId),
      env.REVIEWS_DB.prepare(
        'DELETE FROM account_review_achievement_runs WHERE account_id = ?1'
      ).bind(session.accountId)
    ]);
  } catch {
    throw apiError(
      'storage_unavailable',
      'Failed to delete account review data',
      {
        headers: { 'Set-Cookie': buildSessionCookie(null) }
      }
    );
  }
  return ok(requestId, { 'Set-Cookie': buildSessionCookie(null) });
}

type WebRoute =
  | { name: 'register_start' | 'register_confirm' | 'login' }
  | { name: 'reset_start' | 'reset_confirm' | 'logout' | 'me' }
  | {
      name:
        | 'runs'
        | 'review_achievements'
        | 'bind_code'
        | 'unlink'
        | 'account_delete';
    }
  | {
      name: 'run' | 'run_payload' | 'run_review' | 'share_review';
      runId: string;
    }
  | { name: 'shared_review'; shareId: string };

const STATIC_ROUTES = new Map<string, [WebRoute['name'], 'GET' | 'POST']>([
  ['/api/register/start', ['register_start', 'POST']],
  ['/api/register/confirm', ['register_confirm', 'POST']],
  ['/api/login', ['login', 'POST']],
  ['/api/password/reset/start', ['reset_start', 'POST']],
  ['/api/password/reset/confirm', ['reset_confirm', 'POST']],
  ['/api/logout', ['logout', 'POST']],
  ['/api/me', ['me', 'GET']],
  ['/api/runs', ['runs', 'GET']],
  ['/api/reviews/achievements', ['review_achievements', 'GET']],
  ['/api/bind-code', ['bind_code', 'POST']],
  ['/api/unlink', ['unlink', 'POST']],
  ['/api/account/delete', ['account_delete', 'POST']]
]);

const RUN_PATH = /^\/api\/runs\/([^/]+)(\/payload|\/review|\/review\/share)?$/;
const SHARED_PREFIX = '/api/reviews/shared/';

function resolveRoute(
  pathname: string
): { route: WebRoute; method: 'GET' | 'POST' } | null {
  const fixed = STATIC_ROUTES.get(pathname);
  if (fixed !== undefined) {
    return { route: { name: fixed[0] } as WebRoute, method: fixed[1] };
  }
  if (pathname.startsWith(SHARED_PREFIX)) {
    const id = ReviewShareId.safeParse(pathname.slice(SHARED_PREFIX.length));
    return id.success
      ? { route: { name: 'shared_review', shareId: id.data }, method: 'GET' }
      : null;
  }
  const match = RUN_PATH.exec(pathname);
  if (match === null) return null;
  let runId: string;
  try {
    runId = decodeURIComponent(match[1]);
  } catch {
    return null;
  }
  if (!validIdentifier(runId)) return null;
  if (match[2] === '/review/share')
    return { route: { name: 'share_review', runId }, method: 'POST' };
  const name =
    match[2] === undefined
      ? 'run'
      : match[2] === '/payload'
        ? 'run_payload'
        : 'run_review';
  return { route: { name, runId }, method: 'GET' };
}

async function dispatch(
  route: WebRoute,
  request: Request,
  env: Env,
  requestId: string
): Promise<Response> {
  switch (route.name) {
    case 'register_start':
      return handleRegisterStart(request, env, requestId);
    case 'register_confirm':
      return handleRegisterConfirm(request, env, requestId);
    case 'login':
      return handleLogin(request, env, requestId);
    case 'reset_start':
      return handleResetStart(request, env, requestId);
    case 'reset_confirm':
      return handleResetConfirm(request, env, requestId);
    case 'logout':
      return handleLogout(request, env, requestId);
    case 'me':
      return handleGetMe(request, env, requestId);
    case 'runs':
      return handleListRuns(request, env, requestId);
    case 'review_achievements':
      return handleGetReviewAchievements(request, env, requestId);
    case 'run':
      return handleGetRun(request, env, requestId, route.runId);
    case 'run_payload':
      return handleGetRunPayload(request, env, requestId, route.runId);
    case 'run_review':
      return handleGetRunReview(request, env, requestId, route.runId);
    case 'share_review':
      return handleShareRunReview(request, env, requestId, route.runId);
    case 'shared_review':
      return handleSharedReview(request, env, requestId, route.shareId);
    case 'bind_code':
      return handleBindCode(request, env, requestId);
    case 'unlink':
      return handleUnlink(request, env, requestId);
    case 'account_delete':
      return handleDeleteAccount(request, env, requestId);
  }
}

export async function handleWebApiRequest(
  request: Request,
  env: Env
): Promise<Response> {
  const requestId = request.headers.get('CF-Ray') ?? crypto.randomUUID();
  const url = new URL(request.url);
  const resolved = resolveRoute(url.pathname);
  if (resolved === null) {
    return jsonError(
      { code: 'not_found', message: 'Route not found', retryable: false },
      404,
      requestId
    );
  }
  if (request.method !== resolved.method) {
    return jsonError(
      {
        code: 'method_not_allowed',
        message: 'Method not allowed',
        retryable: false
      },
      405,
      requestId,
      { Allow: resolved.method }
    );
  }

  try {
    if (request.method === 'POST') {
      requireValidPostOrigin(request, url);
    }
    return await dispatch(resolved.route, request, env, requestId);
  } catch (error) {
    if (error instanceof HttpError) {
      if (error.status >= 400) {
        logError('web_api.http_error', {
          request_id: requestId,
          route: url.pathname,
          status: error.status,
          code: error.code
        });
      }
      return jsonError(
        {
          code: error.code,
          message: error.message,
          retryable: error.retryable,
          details: error.details
        },
        error.status,
        requestId,
        error.headers
      );
    }
    logError('web_api.internal_error', {
      request_id: requestId,
      route: url.pathname,
      error_name: error instanceof Error ? error.name : 'unknown',
      reason: 'unclassified_exception'
    });
    return jsonError(
      {
        code: 'internal_error',
        message: 'An internal error occurred',
        retryable: true
      },
      500,
      requestId
    );
  }
}
