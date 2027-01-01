import { env } from 'cloudflare:test';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

import type { Env } from '../../src/env';
import worker from '../../src/index';
import {
  hashPassword,
  hmacBindCode,
  sha256Hex
} from '../../src/modules/account-crypto';
import { encodePollCursor } from '../../src/modules/ghost-poll';
import { enqueueGhostNotification } from '../../src/modules/ghost-push';
import { signGhostSessionToken } from '../../src/modules/ghost-session';
import { handleWebApiRequest } from '../../src/modules/web-account-api';

const ORIGIN = 'https://mod-api-v6.bazaarplusplus.com';
const SITE_ORIGIN = 'https://bazaarplusplus.com';
const NOW = 1_785_628_800_000;
const THIRTY_DAYS_MS = 30 * 24 * 60 * 60 * 1000;
const FIVE_DAYS_MS = 5 * 24 * 60 * 60 * 1000;

function baseEnv(overrides: Partial<Env> = {}): Env {
  return {
    ...env,
    ACCOUNT_RATE_LIMITER: { limit: async () => ({ success: true }) },
    PUSH_RATE_LIMITER: { limit: async () => ({ success: true }) },
    GHOST_INBOX_RATE_LIMITER: { limit: async () => ({ success: true }) },
    BUNDLE_UPLOAD_RATE_LIMITER: { limit: async () => ({ success: true }) },
    ...overrides
  };
}

function sdkOfficialOk(id: string, username = 'AndroidPlayer'): Response {
  return new Response(
    JSON.stringify({ id, player: { profile: { username } } }),
    {
      status: 200,
      headers: { 'Content-Type': 'application/json' }
    }
  );
}

function legacyOfficialOk(id: string, userName = 'LegacyPlayer'): Response {
  return new Response(JSON.stringify({ id, userName }), {
    status: 200,
    headers: { 'Content-Type': 'application/json' }
  });
}

function sdkClaim(accountId: string) {
  return {
    auth_provider: 'sdk' as const,
    game_token: 'sdk-game-token',
    game_account_id: accountId
  };
}

function jsonRequest(
  path: string,
  method: 'POST' | 'DELETE',
  body: unknown,
  headers: Record<string, string> = {}
): Request {
  return new Request(`${ORIGIN}${path}`, {
    method,
    headers: { 'Content-Type': 'application/json', ...headers },
    body: JSON.stringify(body)
  });
}

async function seedBattle(options: {
  bundleId: string;
  uploaderAccountId: string;
  battleId: string;
  opponentAccountId: string;
  recordedAtMs?: number;
  storedAtMs?: number;
}) {
  const recordedAtMs = options.recordedAtMs ?? NOW - 60_000;
  const storedAtMs = options.storedAtMs ?? NOW - 30_000;
  await env.DB.batch([
    env.DB.prepare(
      `INSERT OR IGNORE INTO bundles (
         bundle_id, run_id, uploader_account_id, object_key, bundle_sha256,
         object_bytes, client_created_at_ms, stored_at_ms, available_at_ms, has_screenshot
       ) VALUES (?1, ?2, ?3, ?4, ?5, 1024, ?6, ?7, ?7, 0)`
    ).bind(
      options.bundleId,
      `run-${options.bundleId}`,
      options.uploaderAccountId,
      `bundles/2026-08-02/${options.bundleId}.bundle`,
      'a'.repeat(64),
      recordedAtMs,
      storedAtMs
    ),
    env.DB.prepare(
      `INSERT INTO ghost_battle_summaries (
         uploader_account_id, battle_id, bundle_id, opponent_account_id,
         recorded_at_ms, day, hour, result, winner_combatant_id, player_display_name, object_key
       ) VALUES (?1, ?2, ?3, ?4, ?5, 5, 1, 'win', 'Player', 'Uploader', ?6)`
    ).bind(
      options.uploaderAccountId,
      options.battleId,
      options.bundleId,
      options.opponentAccountId,
      recordedAtMs,
      `bundles/2026-08-02/${options.bundleId}.bundle`
    )
  ]);
}

async function resetTables() {
  await env.DB.batch([
    env.DB.prepare(`DELETE FROM ghost_inbox`),
    env.DB.prepare(`DELETE FROM ghost_poll_grants`),
    env.DB.prepare(`DELETE FROM push_grants`),
    env.DB.prepare(`DELETE FROM ghost_battle_summaries`),
    env.DB.prepare(`DELETE FROM bundles`),
    env.DB.prepare(`DELETE FROM bpp_web_sessions`),
    env.DB.prepare(`DELETE FROM bpp_bind_codes`),
    env.DB.prepare(`DELETE FROM bpp_account_game_identities`),
    env.DB.prepare(`DELETE FROM bpp_email_challenges`),
    env.DB.prepare(`DELETE FROM bpp_accounts`)
  ]);
}

beforeEach(async () => {
  vi.useFakeTimers();
  vi.setSystemTime(NOW);
  await resetTables();
  vi.spyOn(console, 'log').mockImplementation(() => undefined);
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  vi.restoreAllMocks();
  vi.useRealTimers();
});

describe('ghost poll grants & bounded polling', () => {
  test('registers poll grant with initial_cursor anchored at MAX(seq), stores only token_hash, and polls only newer battles', async () => {
    const accountId = '900000000000000101';
    const revokeSecret = 'r'.repeat(40);
    const revokeHash = await sha256Hex(revokeSecret);

    // Seed an older battle before the user enables notifications.
    await seedBattle({
      bundleId: '01J00000000000000000001001',
      uploaderAccountId: 'uploader-old',
      battleId: 'battle-before-enable',
      opponentAccountId: accountId
    });
    const oldEnqueued = await enqueueGhostNotification(
      env.DB,
      {
        source: 'bundle_ingest',
        eventKey: 'ev-before-enable',
        uploaderAccountId: 'uploader-old',
        battleId: 'battle-before-enable',
        bundleId: '01J00000000000000000001001'
      },
      NOW - 10_000
    );
    expect(oldEnqueued.status).toBe('enqueued');

    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      sdkOfficialOk(accountId)
    );
    const regRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: 'iAndroidInstall0000001',
        revoke_hash: revokeHash
      }),
      baseEnv()
    );
    expect(regRes.status).toBe(200);
    expect(regRes.headers.get('cache-control')).toBe('no-store');
    const reg = await regRes.json<{
      poll_token: string;
      generation: string;
      registration_version: number;
      expires_at_ms: number;
      poll_interval_seconds: number;
      initial_cursor: string;
    }>();
    expect(reg.poll_token).toMatch(/^bppp1\.[A-Za-z0-9_-]{43}$/);
    expect(reg.generation).toMatch(/^[A-Za-z0-9_-]{22}$/);
    expect(reg.registration_version).toBe(1);
    expect(reg.expires_at_ms).toBe(NOW + THIRTY_DAYS_MS);
    expect(reg.poll_interval_seconds).toBe(900);

    // Server stores only SHA-256 hash of poll_token, never plaintext.
    const stored = await env.DB.prepare(
      `SELECT token_hash, revoke_hash, generation, registration_version
       FROM ghost_poll_grants WHERE account_id = ?1`
    )
      .bind(accountId)
      .first<{
        token_hash: string;
        revoke_hash: string;
        generation: string;
        registration_version: number;
      }>();
    expect(stored?.token_hash).toBe(await sha256Hex(reg.poll_token));
    expect(stored?.token_hash).not.toBe(reg.poll_token);
    expect(stored?.revoke_hash).toBe(revokeHash);

    // Immediate poll with initial_cursor sees zero historical backfill.
    const emptyRes = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(emptyRes.status).toBe(200);
    expect(await emptyRes.json()).toEqual({
      latest: null,
      next_cursor: reg.initial_cursor,
      has_more: false
    });

    // Two new battles arrive after enabling; single poll returns the newest one.
    await seedBattle({
      bundleId: '01J00000000000000000001002',
      uploaderAccountId: 'uploader-new',
      battleId: 'battle-after-enable-1',
      opponentAccountId: accountId
    });
    const firstNew = await enqueueGhostNotification(
      env.DB,
      {
        source: 'bundle_ingest',
        eventKey: 'ev-after-enable-1',
        uploaderAccountId: 'uploader-new',
        battleId: 'battle-after-enable-1',
        bundleId: '01J00000000000000000001002'
      },
      NOW + 1000
    );
    expect(firstNew.status).toBe('enqueued');

    await seedBattle({
      bundleId: '01J00000000000000000001009',
      uploaderAccountId: 'uploader-new-2',
      battleId: 'battle-after-enable-2',
      opponentAccountId: accountId
    });
    const newEnqueued = await enqueueGhostNotification(
      env.DB,
      {
        source: 'bundle_ingest',
        eventKey: 'ev-after-enable-2',
        uploaderAccountId: 'uploader-new-2',
        battleId: 'battle-after-enable-2',
        bundleId: '01J00000000000000000001009'
      },
      NOW + 2000
    );
    expect(newEnqueued.status).toBe('enqueued');
    if (newEnqueued.status !== 'enqueued') throw new Error('expected enqueued');

    const pollRes = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(pollRes.status).toBe(200);
    const pollBody = await pollRes.json<{
      latest: {
        id: string;
        seq: number;
        created_at_ms: number;
        expires_at_ms: number;
      } | null;
      next_cursor: string;
      has_more: boolean;
    }>();
    expect(pollBody.has_more).toBe(false);
    expect(pollBody.latest).not.toBeNull();
    expect(pollBody.latest!.id).toBe(newEnqueued.locator);
    expect(pollBody.latest!.seq).toBe(newEnqueued.seq);
    expect(pollBody.next_cursor).not.toBe(reg.initial_cursor);
    // Ensure response carries zero PII / battle summary / download URL fields.
    expect(Object.keys(pollBody.latest!).sort()).toEqual([
      'created_at_ms',
      'expires_at_ms',
      'id',
      'seq'
    ]);

    // Polling again with next_cursor is empty.
    const caughtUp = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(pollBody.next_cursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(caughtUp.status).toBe(200);
    expect(await caughtUp.json()).toEqual({
      latest: null,
      next_cursor: pollBody.next_cursor,
      has_more: false
    });
  });

  test('empty inbox mints seq=0 cursor that receives the very first item', async () => {
    const accountId = '900000000000000102';
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      sdkOfficialOk(accountId)
    );
    const regRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: 'iAndroidEmpty000000001',
        revoke_hash: await sha256Hex('s'.repeat(40))
      }),
      baseEnv()
    );
    expect(regRes.status).toBe(200);
    const reg = await regRes.json<{
      poll_token: string;
      initial_cursor: string;
    }>();
    expect(reg.initial_cursor.startsWith('p1.0.')).toBe(true);

    await seedBattle({
      bundleId: '01J00000000000000000001003',
      uploaderAccountId: 'uploader-1',
      battleId: 'battle-first',
      opponentAccountId: accountId
    });
    const enq = await enqueueGhostNotification(
      env.DB,
      {
        source: 'bundle_ingest',
        eventKey: 'ev-first',
        uploaderAccountId: 'uploader-1',
        battleId: 'battle-first',
        bundleId: '01J00000000000000000001003'
      },
      NOW + 100
    );
    expect(enq.status).toBe('enqueued');

    const pollRes = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(pollRes.status).toBe(200);
    const body = await pollRes.json<{ latest: { id: string } | null }>();
    expect(body.latest).not.toBeNull();
    if (enq.status === 'enqueued') {
      expect(body.latest!.id).toBe(enq.locator);
    }
  });

  test('enforces strict scope isolation: bppp1 token rejected on upload, ghost endpoints, and game_token fields', async () => {
    const accountId = '900000000000000103';
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      sdkOfficialOk(accountId)
    );
    const regRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: 'iAndroidScope000000001',
        revoke_hash: await sha256Hex('z'.repeat(40))
      }),
      baseEnv()
    );
    const reg = await regRes.json<{ poll_token: string }>();

    // 1. Rejected on POST /bundles before reading body.
    const uploadRes = await worker.fetch(
      new Request(`${ORIGIN}/bundles`, {
        method: 'POST',
        headers: {
          Authorization: `Bearer ${reg.poll_token}`,
          'Content-Type': 'text/plain'
        },
        body: 'anything'
      }),
      baseEnv()
    );
    expect(uploadRes.status).toBe(401);
    expect(await uploadRes.json()).toMatchObject({
      error: { code: 'unauthorized' }
    });

    // 2. Rejected on GET /ghost-battles, GET /ghost-battles/inbox, POST /ghost-battles/resolve.
    for (const req of [
      new Request(`${ORIGIN}/ghost-battles`, {
        headers: { Authorization: `Bearer ${reg.poll_token}` }
      }),
      new Request(`${ORIGIN}/ghost-battles/inbox`, {
        headers: { Authorization: `Bearer ${reg.poll_token}` }
      }),
      new Request(`${ORIGIN}/ghost-battles/resolve`, {
        method: 'POST',
        headers: {
          Authorization: `Bearer ${reg.poll_token}`,
          'Content-Type': 'application/json'
        },
        body: JSON.stringify({ id: 'A'.repeat(22) })
      })
    ]) {
      const res = await worker.fetch(req, baseEnv());
      expect(res.status).toBe(401);
    }

    // 3. Rejected locally in game_token without calling official API.
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    fetchSpy.mockClear();
    const sessionRes = await worker.fetch(
      jsonRequest('/ghost-battles/session', 'POST', {
        auth_provider: 'sdk',
        game_token: reg.poll_token,
        game_account_id: accountId
      }),
      baseEnv()
    );
    expect(sessionRes.status).toBe(400);
    expect(fetchSpy).not.toHaveBeenCalled();

    // 4. Ordinary bppg1 session token is rejected on GET /ghost-battles/inbox/poll.
    const { sessionToken } = await signGhostSessionToken(
      env.ACCOUNT_CODE_SECRET!,
      accountId,
      NOW
    );
    const crossTokenRes = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=p1.0.${'A'.repeat(43)}`,
        {
          headers: { Authorization: `Bearer ${sessionToken}` }
        }
      ),
      baseEnv()
    );
    expect(crossTokenRes.status).toBe(401);
  });

  test('validates signed cursor, rejects missing/tampered/cross-account/cross-generation cursors, and enforces token rate limit', async () => {
    const accountId = '900000000000000104';
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      sdkOfficialOk(accountId)
    );
    const reg = await (
      await worker.fetch(
        jsonRequest('/push/poll/register', 'POST', {
          ...sdkClaim(accountId),
          installation_id: 'iAndroidCursor00000001',
          revoke_hash: await sha256Hex('c'.repeat(40))
        }),
        baseEnv()
      )
    ).json<{
      poll_token: string;
      generation: string;
      initial_cursor: string;
    }>();

    // Missing after -> 400 invalid_query.
    const missingAfter = await worker.fetch(
      new Request(`${ORIGIN}/ghost-battles/inbox/poll`, {
        headers: { Authorization: `Bearer ${reg.poll_token}` }
      }),
      baseEnv()
    );
    expect(missingAfter.status).toBe(400);

    // Wrong generation cursor -> 400 invalid_query (not 401 so device doesn't wipe grant).
    const otherGenCursor = await encodePollCursor(
      env.ACCOUNT_CODE_SECRET!,
      accountId,
      'otherGen00000000000001',
      0
    );
    const wrongGen = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(otherGenCursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(wrongGen.status).toBe(400);

    // Wrong account cursor -> 400 invalid_query.
    const otherAcctCursor = await encodePollCursor(
      env.ACCOUNT_CODE_SECRET!,
      '900000000000000999',
      reg.generation,
      0
    );
    const wrongAcct = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(otherAcctCursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(wrongAcct.status).toBe(400);

    // Unknown query parameter (such as limit) -> 400 invalid_query.
    const unknownParam = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg.initial_cursor)}&limit=20`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(unknownParam.status).toBe(400);

    // Tampered signature byte on the real issued cursor -> 400 invalid_query.
    const lastChar = reg.initial_cursor.slice(-1);
    const tamperedChar = lastChar === 'A' ? 'B' : 'A';
    const tamperedCursor = reg.initial_cursor.slice(0, -1) + tamperedChar;
    const tamperedRes = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(tamperedCursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(tamperedRes.status).toBe(400);

    // Tampered sequence number keeping original signature -> 400 invalid_query.
    const tamperedSeq = reg.initial_cursor.replace(/^p1\.0\./, 'p1.1.');
    const tamperedSeqRes = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(tamperedSeq)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(tamperedSeqRes.status).toBe(400);

    // Per-token rate limit fires before ANY D1 query even when IP limiter allows.
    const seenKeys: string[] = [];
    const prepareSpy = vi.spyOn(env.DB, 'prepare');
    prepareSpy.mockClear();
    const limited = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv({
        GHOST_INBOX_RATE_LIMITER: {
          limit: async ({ key }) => {
            seenKeys.push(key);
            return { success: !key.startsWith('poll-token:') };
          }
        }
      })
    );
    expect(limited.status).toBe(429);
    expect(seenKeys.some((k) => k.startsWith('poll-token:'))).toBe(true);
    expect(prepareSpy).not.toHaveBeenCalled();
    prepareSpy.mockRestore();
  });

  test('renewal preserves generation, rotates poll_token, and stale renewal CAS refuses to recreate revoked grant', async () => {
    const accountId = '900000000000000105';
    const installId = 'iAndroidRenew000000001';
    const secret1 = '1'.repeat(40);
    const secret2 = '2'.repeat(40);
    const secret3 = '3'.repeat(40);

    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId));

    const reg1 = await (
      await worker.fetch(
        jsonRequest('/push/poll/register', 'POST', {
          ...sdkClaim(accountId),
          installation_id: installId,
          revoke_hash: await sha256Hex(secret1)
        }),
        baseEnv()
      )
    ).json<{
      poll_token: string;
      generation: string;
      registration_version: number;
      initial_cursor: string;
    }>();

    // Renew with expected_generation -> preserves generation & cursor!
    const reg2Res = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: installId,
        revoke_hash: await sha256Hex(secret2),
        expected_generation: reg1.generation
      }),
      baseEnv()
    );
    expect(reg2Res.status).toBe(200);
    const reg2 = await reg2Res.json<{
      poll_token: string;
      generation: string;
      registration_version: number;
    }>();
    expect(reg2.generation).toBe(reg1.generation);
    expect(reg2.registration_version).toBe(2);
    expect(reg2.poll_token).not.toBe(reg1.poll_token);

    // Old poll_token immediately fails with 401; new poll_token works with the OLD cursor!
    const oldTokenPoll = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg1.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${reg1.poll_token}` } }
      ),
      baseEnv()
    );
    expect(oldTokenPoll.status).toBe(401);

    const newTokenPoll = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg1.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${reg2.poll_token}` } }
      ),
      baseEnv()
    );
    expect(newTokenPoll.status).toBe(200);

    // Revoke by device secret (with or without generation, including interrupted-registration cleanup) -> 204!
    // First prove an unreceived response can be revoked using ONLY { installation_id, revoke_secret } without generation:
    const wrongSecretNoGen = await worker.fetch(
      jsonRequest('/push/poll/register', 'DELETE', {
        installation_id: installId,
        revoke_secret: secret1
      }),
      baseEnv()
    );
    expect(wrongSecretNoGen.status).toBe(204);
    expect(
      await env.DB.prepare(
        `SELECT account_id FROM ghost_poll_grants WHERE account_id = ?1`
      )
        .bind(accountId)
        .first()
    ).not.toBeNull();

    const delRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'DELETE', {
        installation_id: installId,
        revoke_secret: secret2
      }),
      baseEnv()
    );
    expect(delRes.status).toBe(204);

    const staleRenew = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: installId,
        revoke_hash: await sha256Hex(secret3),
        expected_generation: reg2.generation
      }),
      baseEnv()
    );
    expect(staleRenew.status).toBe(409);
    expect(await staleRenew.json()).toMatchObject({
      error: {
        code: 'push_device_conflict',
        details: { reason: 'stale_renewal' }
      }
    });
    expect(
      await env.DB.prepare(
        `SELECT account_id FROM ghost_poll_grants WHERE account_id = ?1`
      )
        .bind(accountId)
        .first()
    ).toBeNull();

    // Reverse-order commutativity: if DELETE(installation_id, revoke_secret) completes BEFORE an
    // in-flight initial or renewal POST commits on D1, the late POST must be rejected (409) and
    // leave 0 active rows in ghost_poll_grants!
    const preRevokedSecret = 'pre-revoked-secret-0123456789abcdef012345';
    const limit = vi
      .fn()
      .mockResolvedValueOnce({ success: false })
      .mockResolvedValue({ success: true });
    const limited = baseEnv({ ACCOUNT_RATE_LIMITER: { limit } });
    const denied = await worker.fetch(
      jsonRequest(
        '/push/poll/register',
        'DELETE',
        { installation_id: installId, revoke_secret: preRevokedSecret },
        { 'CF-Connecting-IP': '192.0.2.13' }
      ),
      limited
    );
    expect(denied.status).toBe(429);
    expect(limit).toHaveBeenCalledWith({ key: 'poll-revoke:192.0.2.13' });
    const tombstone = async (secret: string) =>
      env.DB.prepare(
        'SELECT 1 FROM ghost_poll_revocations WHERE installation_id=?1 AND revoke_hash=?2'
      )
        .bind(installId, await sha256Hex(secret))
        .first();
    expect(await tombstone(preRevokedSecret)).toBeNull();
    const preDelRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'DELETE', {
        installation_id: installId,
        revoke_secret: preRevokedSecret
      }),
      baseEnv()
    );
    expect(preDelRes.status).toBe(204);
    expect(await tombstone(preRevokedSecret)).not.toBeNull();

    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      sdkOfficialOk(accountId)
    );
    const latePostRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: installId,
        revoke_hash: await sha256Hex(preRevokedSecret)
      }),
      baseEnv()
    );
    expect(latePostRes.status).toBe(409);
    expect(await latePostRes.json()).toMatchObject({
      error: {
        code: 'push_device_conflict',
        details: { reason: 'registration_revoked' }
      }
    });
    expect(
      await env.DB.prepare(
        `SELECT account_id FROM ghost_poll_grants WHERE account_id = ?1`
      )
        .bind(accountId)
        .first()
    ).toBeNull();

    // Also verify reverse-order commutativity on RENEWAL (UPDATE branch):
    // active grant exists -> renewal POST in flight while user disables -> DELETE(newSecret) +
    // DELETE(activeSecret) arrive BEFORE renewal POST commits -> 0 rows survive!
    const activeRenewBaseSecret = 'active-renew-base-secret-0123456789abcdef';
    const inFlightRenewSecret = 'inflight-renew-secret-0123456789abcdef01';
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      sdkOfficialOk(accountId)
    );
    const activeRegRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: installId,
        revoke_hash: await sha256Hex(activeRenewBaseSecret)
      }),
      baseEnv()
    );
    expect(activeRegRes.status).toBe(200);
    const activeReg = await activeRegRes.json<{ generation: string }>();

    // Tombstone the in-flight renewal secret BEFORE renewal POST commits:
    expect(
      (
        await worker.fetch(
          jsonRequest('/push/poll/register', 'DELETE', {
            installation_id: installId,
            revoke_secret: inFlightRenewSecret
          }),
          baseEnv()
        )
      ).status
    ).toBe(204);

    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      sdkOfficialOk(accountId)
    );
    const lateRenewRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: installId,
        revoke_hash: await sha256Hex(inFlightRenewSecret),
        expected_generation: activeReg.generation
      }),
      baseEnv()
    );
    expect(lateRenewRes.status).toBe(409);

    // Revoking the active base secret leaves 0 rows in ghost_poll_grants!
    expect(
      (
        await worker.fetch(
          jsonRequest('/push/poll/register', 'DELETE', {
            installation_id: installId,
            generation: activeReg.generation,
            revoke_secret: activeRenewBaseSecret
          }),
          baseEnv()
        )
      ).status
    ).toBe(204);
    expect(
      await env.DB.prepare(
        `SELECT account_id FROM ghost_poll_grants WHERE account_id = ?1`
      )
        .bind(accountId)
        .first()
    ).toBeNull();
    expect(await tombstone(activeRenewBaseSecret)).toBeNull();
  });

  test('conflict detection distinguishes other_device_active, explicit replace rotates generation, and iOS APNs grant stays untouched', async () => {
    const accountId = '900000000000000106';

    // Seed an active iOS APNs grant for the same account.
    await env.DB.prepare(
      `INSERT INTO push_grants (
         account_id, installation_id, token_hmac, token_cipher,
         registration_version, registered_at_ms, generation, expires_at_ms, revoke_hash
       ) VALUES (?1, 'iIosDevice000000000001', ?2, 'v1.iv.ct', 1, ?3, 'iosGen0000000000000001', ?4, ?5)`
    )
      .bind(
        accountId,
        'a'.repeat(64),
        NOW,
        NOW + THIRTY_DAYS_MS,
        'b'.repeat(64)
      )
      .run();

    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId));

    const regA = await (
      await worker.fetch(
        jsonRequest('/push/poll/register', 'POST', {
          ...sdkClaim(accountId),
          installation_id: 'iAndroidDevA0000000001',
          revoke_hash: await sha256Hex('a'.repeat(40))
        }),
        baseEnv()
      )
    ).json<{ poll_token: string; generation: string }>();

    // Second Android device without replace -> 409 other_device_active.
    const conflict = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: 'iAndroidDevB0000000002',
        revoke_hash: await sha256Hex('b'.repeat(40))
      }),
      baseEnv()
    );
    expect(conflict.status).toBe(409);
    expect(await conflict.json()).toMatchObject({
      error: {
        code: 'push_device_conflict',
        details: { reason: 'other_device_active' }
      }
    });

    // Second Android device with replace: true -> succeeds, rotates generation, invalidates device A.
    const regB = await (
      await worker.fetch(
        jsonRequest('/push/poll/register', 'POST', {
          ...sdkClaim(accountId),
          installation_id: 'iAndroidDevB0000000002',
          revoke_hash: await sha256Hex('b'.repeat(40)),
          replace: true
        }),
        baseEnv()
      )
    ).json<{
      poll_token: string;
      generation: string;
      registration_version: number;
    }>();
    expect(regB.generation).not.toBe(regA.generation);
    expect(regB.registration_version).toBe(2);

    // Revoking poll by game claim leaves iOS push_grants intact.
    const delPoll = await worker.fetch(
      jsonRequest('/push/poll/register', 'DELETE', sdkClaim(accountId)),
      baseEnv()
    );
    expect(delPoll.status).toBe(204);

    const iosStillActive = await env.DB.prepare(
      `SELECT installation_id, generation, registration_version, token_hmac, token_cipher, quota_used
       FROM push_grants WHERE account_id = ?1`
    )
      .bind(accountId)
      .first<{
        installation_id: string | null;
        generation: string;
        registration_version: number;
        token_hmac: string | null;
        token_cipher: string | null;
        quota_used: number;
      }>();
    expect(iosStillActive).toEqual({
      installation_id: 'iIosDevice000000000001',
      generation: 'iosGen0000000000000001',
      registration_version: 1,
      token_hmac: 'a'.repeat(64),
      token_cipher: 'v1.iv.ct',
      quota_used: 0
    });

    // Cross-account active installation collision MUST fail even when replace: true.
    const otherAccount = '900000000000000199';
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(otherAccount));
    const reReg = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: 'iSharedInstall00000001',
        revoke_hash: await sha256Hex('m'.repeat(40))
      }),
      baseEnv()
    );
    expect(reReg.status).toBe(200);
    const stealAttempt = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(otherAccount),
        installation_id: 'iSharedInstall00000001',
        revoke_hash: await sha256Hex('n'.repeat(40)),
        replace: true
      }),
      baseEnv()
    );
    expect(stealAttempt.status).toBe(409);
    expect(await stealAttempt.json()).toMatchObject({
      error: {
        code: 'push_device_conflict',
        details: { reason: 'installation_in_use' }
      }
    });
  });

  test('non-renewal concurrent delete-and-recreate rejects stale writer with 409 concurrent_update', async () => {
    const accountId = '900000000000000198';
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId));

    const regA = await (
      await worker.fetch(
        jsonRequest('/push/poll/register', 'POST', {
          ...sdkClaim(accountId),
          installation_id: 'iRaceDeviceA0000000001',
          revoke_hash: await sha256Hex('a'.repeat(40))
        }),
        baseEnv()
      )
    ).json<{ generation: string; registration_version: number }>();
    expect(regA.registration_version).toBe(1);

    // Intercept the next db.batch() inside registerPollGrant so right after pre-read (seeing version 1 / genA),
    // another request deletes and recreates accountId with Device B (also version 1, new genB).
    const origBatch = env.DB.batch.bind(env.DB);
    let injected = false;
    const raceDb = new Proxy(env.DB, {
      get(target, prop, receiver) {
        if (prop === 'batch') {
          return async (stmts: D1PreparedStatement[]) => {
            if (!injected) {
              injected = true;
              await origBatch([
                target
                  .prepare(
                    `DELETE FROM ghost_poll_grants WHERE account_id = ?1`
                  )
                  .bind(accountId),
                target
                  .prepare(
                    `INSERT INTO ghost_poll_grants (
                       account_id, installation_id, token_hash,
                       registration_version, registered_at_ms, generation, expires_at_ms, revoke_hash
                     ) VALUES (?1, 'iRaceDeviceB0000000002', ?2, 1, ?3, 'genRaceB00000000000002', ?4, ?5)`
                  )
                  .bind(
                    accountId,
                    'e'.repeat(64),
                    NOW + 1,
                    NOW + THIRTY_DAYS_MS,
                    'f'.repeat(64)
                  )
              ]);
            }
            return origBatch(stmts);
          };
        }
        const value = Reflect.get(target, prop, receiver);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });

    const staleRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: 'iRaceDeviceA0000000001',
        revoke_hash: await sha256Hex('x'.repeat(40))
      }),
      baseEnv({ DB: raceDb })
    );
    expect(staleRes.status).toBe(409);
    expect(await staleRes.json()).toMatchObject({
      error: {
        code: 'push_device_conflict',
        details: { reason: 'concurrent_update' }
      }
    });

    // Device B's newly created grant must remain completely intact.
    const surviving = await env.DB.prepare(
      `SELECT installation_id, generation, registration_version, token_hash
       FROM ghost_poll_grants WHERE account_id = ?1`
    )
      .bind(accountId)
      .first<{
        installation_id: string;
        generation: string;
        registration_version: number;
        token_hash: string;
      }>();
    expect(surviving).toEqual({
      installation_id: 'iRaceDeviceB0000000002',
      generation: 'genRaceB00000000000002',
      registration_version: 1,
      token_hash: 'e'.repeat(64)
    });
  });

  test('revokes ghost_poll_grants atomically on web unlink, web account delete, and legacy UUID upgrade', async () => {
    const legacyId = '11111111-1111-4111-8111-111111111111';
    const sdkId = '900000000000000107';
    const bppAccountId = 'bpp-acct-poll-1';
    const sessionToken = 'P'.repeat(43);
    const sessionHash = await sha256Hex(sessionToken);
    const passwordHash = await hashPassword('CorrectHorseBattery99');
    const bindCode = 'ABCD2345';
    const codeHash = await hmacBindCode(env.ACCOUNT_CODE_SECRET!, bindCode);

    await env.DB.batch([
      env.DB.prepare(
        `INSERT INTO bpp_accounts (
           account_id, email, password_hash, game_account_id, game_user_name,
           linked_at_ms, created_at_ms, updated_at_ms
         ) VALUES (?1, 'poll@example.com', ?2, ?3, 'LegacyPlayer', ?4, ?4, ?4)`
      ).bind(bppAccountId, passwordHash, legacyId, NOW - 10_000),
      env.DB.prepare(
        `INSERT INTO bpp_web_sessions (session_hash, account_id, created_at_ms, expires_at_ms)
         VALUES (?1, ?2, ?3, ?4)`
      ).bind(sessionHash, bppAccountId, NOW - 10_000, NOW + THIRTY_DAYS_MS),
      env.DB.prepare(
        `INSERT INTO bpp_bind_codes (code_hash, account_id, created_at_ms, expires_at_ms)
         VALUES (?1, ?2, ?3, ?4)`
      ).bind(codeHash, bppAccountId, NOW - 1000, NOW + 600_000),
      env.DB.prepare(
        `INSERT INTO ghost_poll_grants (
           account_id, installation_id, token_hash,
           registration_version, registered_at_ms, generation, expires_at_ms, revoke_hash
         ) VALUES (?1, 'iLegacyPoll00000000001', ?2, 1, ?3, 'genLegacy0000000000001', ?4, ?5)`
      ).bind(
        legacyId,
        '1'.repeat(64),
        NOW,
        NOW + THIRTY_DAYS_MS,
        '2'.repeat(64)
      )
    ]);

    // 1. Legacy UUID upgrade revokes legacy poll grant atomically.
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(sdkOfficialOk(sdkId));
    const bindRes = await worker.fetch(
      jsonRequest('/account/bind', 'POST', {
        bind_code: bindCode,
        ...sdkClaim(sdkId)
      }),
      baseEnv()
    );
    expect(bindRes.status).toBe(200);
    expect(
      await env.DB.prepare(
        `SELECT account_id FROM ghost_poll_grants WHERE account_id = ?1`
      )
        .bind(legacyId)
        .first()
    ).toBeNull();

    // 2. Register poll grant on upgraded SDK account, then web unlink revokes it.
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(sdkOfficialOk(sdkId));
    const regSdk = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(sdkId),
        installation_id: 'iSdkPoll00000000000001',
        revoke_hash: await sha256Hex('u'.repeat(40))
      }),
      baseEnv()
    );
    expect(regSdk.status).toBe(200);

    const unlinkRes = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/unlink`, {
        method: 'POST',
        headers: {
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${sessionToken}`,
          'Content-Type': 'application/json'
        },
        body: JSON.stringify({})
      }),
      baseEnv()
    );
    expect(unlinkRes.status).toBe(200);
    expect(
      await env.DB.prepare(
        `SELECT account_id FROM ghost_poll_grants WHERE account_id = ?1`
      )
        .bind(sdkId)
        .first()
    ).toBeNull();

    // 3. Re-link and register, verify guarded mismatch preserves grant, then guarded web account delete revokes it.
    await env.DB.prepare(
      `UPDATE bpp_accounts SET game_account_id = ?2, linked_at_ms = ?3 WHERE account_id = ?1`
    )
      .bind(bppAccountId, sdkId, NOW)
      .run();
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(sdkOfficialOk(sdkId));
    const reRegForDelete = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(sdkId),
        installation_id: 'iSdkPoll00000000000002',
        revoke_hash: await sha256Hex('d'.repeat(40))
      }),
      baseEnv()
    );
    expect(reRegForDelete.status).toBe(200);

    // Mismatched expected_linked_at_ms guard must reject 409 and preserve the poll grant.
    const badGuardUnlink = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/unlink`, {
        method: 'POST',
        headers: {
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${sessionToken}`,
          'Content-Type': 'application/json'
        },
        body: JSON.stringify({ expected_linked_at_ms: NOW - 999 })
      }),
      baseEnv()
    );
    expect(badGuardUnlink.status).toBe(409);
    expect(
      await env.DB.prepare(
        `SELECT installation_id FROM ghost_poll_grants WHERE account_id = ?1`
      )
        .bind(sdkId)
        .first<{ installation_id: string }>()
    ).toEqual({ installation_id: 'iSdkPoll00000000000002' });

    const deleteRes = await handleWebApiRequest(
      new Request(`${SITE_ORIGIN}/api/account/delete`, {
        method: 'POST',
        headers: {
          Origin: SITE_ORIGIN,
          Cookie: `__Host-bpp_session=${sessionToken}`,
          'Content-Type': 'application/json'
        },
        body: JSON.stringify({
          password: 'CorrectHorseBattery99',
          expected_linked_at_ms: NOW
        })
      }),
      baseEnv()
    );
    expect(deleteRes.status).toBe(200);
    expect(
      await env.DB.prepare(
        `SELECT account_id FROM ghost_poll_grants WHERE account_id = ?1`
      )
        .bind(sdkId)
        .first()
    ).toBeNull();
  });

  test('bounded 100-row scan skips expired backlog rows and selects the newest live tail row', async () => {
    const accountId = '900000000000000108';
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      sdkOfficialOk(accountId)
    );
    const reg = await (
      await worker.fetch(
        jsonRequest('/push/poll/register', 'POST', {
          ...sdkClaim(accountId),
          installation_id: 'iAndroidPage0000000001',
          revoke_hash: await sha256Hex('p'.repeat(40))
        }),
        baseEnv()
      )
    ).json<{ poll_token: string; initial_cursor: string }>();

    // Insert 105 rows: first 102 expired, last 3 live. Window 1 (100 rows) returns latest=null, has_more=true; window 2 returns newest live row #104.
    await env.DB.prepare(
      `WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n + 1 FROM seq WHERE n < 104)
       INSERT INTO ghost_inbox (
         locator, receiver_account_id, grant_generation,
         uploader_account_id, battle_id, bundle_id,
         source, event_key, created_at_ms, expires_at_ms,
         delivery_state, due_at_ms
       )
       SELECT 'loc_page_' || printf('%013d', n),
              ?1,
              NULL,
              'u1',
              'b' || n,
              '01J00000000000000000002001',
              'test',
              'e' || n,
              ?2,
              CASE WHEN n < 102 THEN ?3 ELSE ?4 END,
              'none',
              NULL
       FROM seq`
    )
      .bind(accountId, NOW - 1000, NOW - 1, NOW + FIVE_DAYS_MS)
      .run();

    const page1 = await (
      await worker.fetch(
        new Request(
          `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg.initial_cursor)}`,
          { headers: { Authorization: `Bearer ${reg.poll_token}` } }
        ),
        baseEnv()
      )
    ).json<{
      latest: { id: string } | null;
      next_cursor: string;
      has_more: boolean;
    }>();
    expect(page1.latest).toBeNull();
    expect(page1.has_more).toBe(true);
    expect(page1.next_cursor).not.toBe(reg.initial_cursor);

    const page2 = await (
      await worker.fetch(
        new Request(
          `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(page1.next_cursor)}`,
          { headers: { Authorization: `Bearer ${reg.poll_token}` } }
        ),
        baseEnv()
      )
    ).json<{
      latest: { id: string } | null;
      next_cursor: string;
      has_more: boolean;
    }>();
    expect(page2.latest?.id).toBe('loc_page_0000000000104');
    expect(page2.has_more).toBe(false);
  });

  test('legacy claim works on POST /push/poll/register and expired token returns 401', async () => {
    const legacyId = '22222222-2222-4222-8222-222222222222';
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      legacyOfficialOk(legacyId)
    );
    const reg = await (
      await worker.fetch(
        jsonRequest('/push/poll/register', 'POST', {
          game_token: 'legacy-token',
          game_account_id: legacyId,
          platform: 'Steam',
          flavor: 'Paid',
          installation_id: 'iLegacyClaim0000000001',
          revoke_hash: await sha256Hex('l'.repeat(40))
        }),
        baseEnv()
      )
    ).json<{ poll_token: string; initial_cursor: string }>();

    vi.setSystemTime(NOW + THIRTY_DAYS_MS + 1);
    const expiredRes = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(reg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${reg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(expiredRes.status).toBe(401);
  });

  test('android and desktop slots coexist independently per account, enforce per-slot single device, and reject cross-slot installation_id reuse', async () => {
    const accountId = '9007199254741888';
    const androidSecret = 'a'.repeat(43);
    const desktopSecret1 = 'd'.repeat(43);
    const desktopSecret2 = 'e'.repeat(43);

    const invalidSlotRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        slot: 'ios',
        installation_id: 'dInvalidSlot00000000001',
        revoke_hash: await sha256Hex(desktopSecret1)
      }),
      baseEnv()
    );
    expect(invalidSlotRes.status).toBe(400);
    expect(
      (await invalidSlotRes.json<{ error: { details?: { field?: string } } }>())
        .error.details?.field
    ).toBe('slot');

    const otherAccountId = '9007199254741899';
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId))
      .mockResolvedValueOnce(sdkOfficialOk(otherAccountId))
      .mockResolvedValueOnce(sdkOfficialOk(accountId));

    // 1. Default omitted slot registers into the 'android' slot.
    const androidRegRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: 'aPhoneSlot000000000001',
        revoke_hash: await sha256Hex(androidSecret)
      }),
      baseEnv()
    );
    expect(androidRegRes.status).toBe(200);
    const androidReg = await androidRegRes.json<{
      poll_token: string;
      initial_cursor: string;
      generation: string;
    }>();

    // 2. Same installation_id cannot be reused across the desktop slot while active.
    const crossSlotCollision = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        slot: 'desktop',
        installation_id: 'aPhoneSlot000000000001',
        revoke_hash: await sha256Hex(desktopSecret1),
        replace: true
      }),
      baseEnv()
    );
    expect(crossSlotCollision.status).toBe(409);
    expect(
      (
        await crossSlotCollision.json<{
          error: { details?: { reason?: string } };
        }>()
      ).error.details?.reason
    ).toBe('installation_in_use');

    // 3. Distinct desktop installation coexists with android without replace=true.
    const desktopRegRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        slot: 'desktop',
        installation_id: 'dDesktopTray0000000001',
        revoke_hash: await sha256Hex(desktopSecret1)
      }),
      baseEnv()
    );
    expect(desktopRegRes.status).toBe(200);
    const desktopReg = await desktopRegRes.json<{
      poll_token: string;
      initial_cursor: string;
      generation: string;
    }>();
    expect(desktopReg.generation).not.toBe(androidReg.generation);

    // 4. A second desktop PC hits 409 other_device_active without replace=true, then replaces desktop while keeping android alive.
    const desktopConflict = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        slot: 'desktop',
        installation_id: 'dDesktopTray0000000002',
        revoke_hash: await sha256Hex(desktopSecret2)
      }),
      baseEnv()
    );
    expect(desktopConflict.status).toBe(409);
    expect(
      (
        await desktopConflict.json<{
          error: { details?: { reason?: string } };
        }>()
      ).error.details?.reason
    ).toBe('other_device_active');

    const desktopReplaceRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        slot: 'desktop',
        installation_id: 'dDesktopTray0000000002',
        revoke_hash: await sha256Hex(desktopSecret2),
        replace: true
      }),
      baseEnv()
    );
    expect(desktopReplaceRes.status).toBe(200);
    const desktopReplaced = await desktopReplaceRes.json<{
      poll_token: string;
      initial_cursor: string;
    }>();

    // Seed a new battle and confirm BOTH Android and replaced Desktop poll tokens read it independently!
    await seedBattle({
      bundleId: '01J00000000000000000000991',
      uploaderAccountId: '9007199254741889',
      battleId: 'battle-coexist-1',
      opponentAccountId: accountId
    });
    const enq = await enqueueGhostNotification(
      env.DB,
      {
        source: 'test',
        eventKey: 'ev-coexist-1',
        uploaderAccountId: '9007199254741889',
        battleId: 'battle-coexist-1',
        bundleId: '01J00000000000000000000991'
      },
      NOW
    );
    expect(enq.status).toBe('enqueued');

    const oldDesktopPoll = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(desktopReg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${desktopReg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(oldDesktopPoll.status).toBe(401);

    const newDesktopPoll = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(desktopReplaced.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${desktopReplaced.poll_token}` } }
      ),
      baseEnv()
    );
    expect(newDesktopPoll.status).toBe(200);
    expect(
      (await newDesktopPoll.json<{ latest: { id: string } | null }>()).latest
        ?.id
    ).toBe(enq.status === 'enqueued' ? enq.locator : '');

    const androidPoll = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(androidReg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${androidReg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(androidPoll.status).toBe(200);
    expect(
      (await androidPoll.json<{ latest: { id: string } | null }>()).latest?.id
    ).toBe(enq.status === 'enqueued' ? enq.locator : '');

    // 5. Slot-scoped game-claim DELETE revokes desktop without disturbing android.
    const slotRevoke = await worker.fetch(
      jsonRequest('/push/poll/register', 'DELETE', {
        ...sdkClaim(accountId),
        slot: 'desktop'
      }),
      baseEnv()
    );
    expect(slotRevoke.status).toBe(204);

    const desktopAfterRevoke = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(desktopReplaced.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${desktopReplaced.poll_token}` } }
      ),
      baseEnv()
    );
    expect(desktopAfterRevoke.status).toBe(401);

    const androidStillAlive = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(androidReg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${androidReg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(androidStillAlive.status).toBe(200);

    // 6. Account-level game-claim DELETE with omitted `slot` revokes all slots for that account
    //    (matching docs/api-reference.md) without affecting another account's active grant.
    const desktopReRegRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(accountId),
        installation_id: 'd' + '2'.repeat(32),
        revoke_hash: await sha256Hex('desktop-secret-3-0123456789abcdef'),
        slot: 'desktop'
      }),
      baseEnv()
    );
    expect(desktopReRegRes.status).toBe(200);
    const desktopReReg = await desktopReRegRes.json<{
      poll_token: string;
      initial_cursor: string;
    }>();

    const otherAndroidRes = await worker.fetch(
      jsonRequest('/push/poll/register', 'POST', {
        ...sdkClaim(otherAccountId),
        installation_id: 'a' + '9'.repeat(32),
        revoke_hash: await sha256Hex('other-android-secret-0123456789ab')
      }),
      baseEnv()
    );
    expect(otherAndroidRes.status).toBe(200);
    const otherAndroid = await otherAndroidRes.json<{
      poll_token: string;
      initial_cursor: string;
    }>();

    const allSlotsRevoke = await worker.fetch(
      jsonRequest('/push/poll/register', 'DELETE', {
        ...sdkClaim(accountId)
      }),
      baseEnv()
    );
    expect(allSlotsRevoke.status).toBe(204);

    const desktopAfterAllRevoke = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(desktopReReg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${desktopReReg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(desktopAfterAllRevoke.status).toBe(401);

    const androidAfterAllRevoke = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(androidReg.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${androidReg.poll_token}` } }
      ),
      baseEnv()
    );
    expect(androidAfterAllRevoke.status).toBe(401);

    const otherAndroidStillAlive = await worker.fetch(
      new Request(
        `${ORIGIN}/ghost-battles/inbox/poll?after=${encodeURIComponent(otherAndroid.initial_cursor)}`,
        { headers: { Authorization: `Bearer ${otherAndroid.poll_token}` } }
      ),
      baseEnv()
    );
    expect(otherAndroidStillAlive.status).toBe(200);
  });
});
