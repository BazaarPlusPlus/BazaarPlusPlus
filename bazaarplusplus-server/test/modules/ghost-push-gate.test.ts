import { createScheduledController, env } from 'cloudflare:test';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ValidatedBattleProjection } from '../../src/bundle/manifest';
import type { Env } from '../../src/env';
import worker from '../../src/index';
import { requireCodeSecret } from '../../src/modules/account-service';
import { sha256Hex } from '../../src/modules/account-crypto';
import { verifyOptionalUploadSession } from '../../src/modules/ghost-push-gate';
import { signGhostSessionToken } from '../../src/modules/ghost-session';
import { generateTestApnsKey } from '../fixtures/apns';
import {
  bundleData,
  FIXTURE_CREATED_AT_MS as NOW,
  makeBundleFixture,
  uploadRequest
} from '../fixtures/bundle';

const origin = 'https://mod-api-v6.bazaarplusplus.com';
const uploader = 'uploader-31';
const receiver = 'receiver-87';
const zero = '00000000-0000-0000-0000-000000000000';
let template: ValidatedBattleProjection;
let token: string;

async function session(
  id: string,
  time = NOW,
  secret = env.ACCOUNT_CODE_SECRET!
) {
  return (await signGhostSessionToken(secret, id, time)).sessionToken;
}

async function seed(ids: string[]) {
  await env.DB.prepare(
    'INSERT INTO bundle_uploaders (player_account_id) SELECT value FROM json_each(?1)'
  )
    .bind(JSON.stringify(ids))
    .run();
}

beforeEach(async () => {
  vi.spyOn(Date, 'now').mockReturnValue(NOW);
  await seed([receiver]);
  template = (
    await bundleData({
      uploaderAccountId: uploader,
      opponentAccountId: receiver
    })
  ).descriptor.battles[0];
  token = await session(uploader);
});
afterEach(async () => {
  vi.restoreAllMocks();
  await env.DB.batch([
    env.DB.prepare('DROP TRIGGER IF EXISTS fail_enqueue'),
    env.DB.prepare('DELETE FROM ghost_inbox'),
    env.DB.prepare('DELETE FROM push_grants'),
    env.DB.prepare('DELETE FROM bundles'),
    env.DB.prepare('DELETE FROM bundle_uploaders')
  ]);
  const { objects } = await env.BUNDLE_BUCKET.list();
  if (objects.length) await env.BUNDLE_BUCKET.delete(objects.map((o) => o.key));
});

function battle(
  id: string,
  opponent = receiver,
  recorded = NOW - 1000,
  day = 9,
  hour = 7
) {
  return {
    ...template,
    battle_id: id,
    opponent: { ...template.opponent, account_id: opponent },
    recorded_at_ms: recorded,
    day,
    hour
  };
}

async function upload(
  n: number,
  battles: ValidatedBattleProjection[],
  auth: string | null = token,
  bindings: Env = env
) {
  const fixture = await makeBundleFixture({
    bundleId: '01J' + String(n).padStart(23, '0'),
    runId: 'run-' + n,
    uploaderAccountId: uploader,
    battles
  });
  fixture.headers.set('CF-Connecting-IP', `192.0.2.${n}`);
  if (auth !== null) fixture.headers.set('Authorization', 'Bearer ' + auth);
  return worker.fetch(uploadRequest(fixture.body, fixture.headers), bindings);
}

async function entries() {
  return (
    await env.DB.prepare(
      'SELECT battle_id, delivery_state, locator FROM ghost_inbox ORDER BY seq'
    ).all<{ battle_id: string; delivery_state: string; locator: string }>()
  ).results;
}

test('persists verified upload telemetry with a whitespace-padded secret', async () => {
  const bindings = {
    ...env,
    ACCOUNT_CODE_SECRET: '  ' + env.ACCOUNT_CODE_SECRET + '\n'
  };
  const secret = requireCodeSecret(bindings);
  expect(secret).toBe(env.ACCOUNT_CODE_SECRET);
  const credential = await session(uploader, NOW, secret);
  expect(credential).toMatch(/^bppg1\./);
  const logs = vi.spyOn(console, 'log').mockImplementation(() => undefined);
  expect(
    (await upload(31, [battle('verified')], credential, bindings)).status
  ).toBe(201);
  expect(
    await env.DB.prepare('SELECT uploader_verified FROM bundles').first()
  ).toEqual({ uploader_verified: 1 });
  expect(
    logs.mock.calls.map(([line]) => JSON.parse(line as string))
  ).toContainEqual(
    expect.objectContaining({ event: 'bundle.ingest', uploader_verified: true })
  );
});

test.each([
  { mode: 'missing', credential: () => null, reason: 'unauthenticated' },
  {
    mode: 'forged',
    credential: () => session(uploader, NOW, 'different-secret'),
    reason: 'invalid_session'
  },
  {
    mode: 'expired',
    credential: () => session(uploader, NOW - 43_200_001),
    reason: 'invalid_session'
  },
  {
    mode: 'wrong account',
    credential: () => session(receiver),
    reason: 'account_mismatch'
  },
  {
    mode: 'blank secret',
    credential: () => token,
    reason: 'secret_unconfigured'
  }
])(
  'stores and projects with $mode credentials but skips notifications',
  async ({ mode, credential, reason }) => {
    const auth = await credential();
    const logs = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const res = await upload(
      1,
      [battle('first')],
      auth,
      mode === 'blank secret' ? { ...env, ACCOUNT_CODE_SECRET: '  ' } : env
    );
    expect(res.status).toBe(201);
    expect(
      await env.DB.prepare('SELECT uploader_verified FROM bundles').first()
    ).toEqual({ uploader_verified: 0 });
    expect(
      logs.mock.calls.map(([line]) => JSON.parse(line as string))
    ).toContainEqual(
      expect.objectContaining({
        event: 'bundle.ingest',
        uploader_verified: false
      })
    );
    expect(await res.json()).toMatchObject({ outcome: 'stored' });
    expect(
      await env.DB.prepare('SELECT battle_id FROM ghost_battle_summaries')
        .all()
        .then((r) => r.results)
    ).toEqual([{ battle_id: 'first' }]);
    expect((await upload(1, [battle('first')], auth)).status).toBe(200);
    expect(await entries()).toEqual([]);
    const gate = logs.mock.calls
      .map(([line]) => JSON.parse(line as string))
      .filter((row) => row.event === 'ghost.push.gate');
    expect(gate).toEqual([
      {
        event: 'ghost.push.gate',
        request_id: expect.any(String),
        bundle_id: '01J00000000000000000000001',
        verified: false,
        reason
      }
    ]);
  }
);

test('rejects a signed zero identity and handles absent signing configuration', async () => {
  const req = new Request(origin, {
    headers: { Authorization: 'Bearer ' + (await session(zero)) }
  });
  expect(await verifyOptionalUploadSession(req, env, zero, NOW)).toEqual({
    verified: false,
    reason: 'invalid_session'
  });
  expect(
    await verifyOptionalUploadSession(
      req,
      { ...env, ACCOUNT_CODE_SECRET: undefined },
      zero,
      NOW
    )
  ).toEqual({ verified: false, reason: 'secret_unconfigured' });
});

function post(path: string, body: unknown, auth?: string) {
  return new Request(origin + path, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      ...(auth && { Authorization: 'Bearer ' + auth })
    },
    body: JSON.stringify(body)
  });
}

function tick(bindings: Env) {
  return worker.scheduled(
    createScheduledController({ cron: '* * * * *', scheduledTime: NOW }),
    bindings
  );
}

test('registers, mints, uploads, dispatches only a locator and resolves a presigned replay', async () => {
  const bindings = {
    ...env,
    APNS_PUSH_ENABLED: 'true',
    APNS_TEAM_ID: 'TESTTEAM01',
    APNS_KEY_ID: 'KEY1234567',
    APNS_PRIVATE_KEY_P8: (await generateTestApnsKey()).privateKeyPem,
    APNS_ENVIRONMENT: 'production'
  } satisfies Env;
  const official = (id: string) => Response.json({ id, userName: 'Player' });
  const fetchSpy = vi
    .spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(official(receiver))
    .mockResolvedValueOnce(official(uploader))
    .mockResolvedValueOnce(new Response(null, { status: 200 }));
  const claim = (id: string) => ({
    game_account_id: id,
    game_token: 'test-credential',
    platform: 'Steam',
    flavor: 'Paid'
  });
  const device = 'ab'.repeat(32);
  const reg = await worker.fetch(
    post('/push/register', {
      ...claim(receiver),
      installation_id: 'installation-1234',
      apns_token: device,
      revoke_hash: await sha256Hex('test-revoke-secret')
    }),
    bindings
  );
  expect(reg.status).toBe(200);
  const minted = await worker.fetch(
    post('/ghost-battles/session', claim(uploader)),
    bindings
  );
  expect(minted.status).toBe(200);
  const { session_token } = await minted.json<{ session_token: string }>();
  expect(session_token).toMatch(/^bppg1\./);
  expect(
    (await upload(1, [battle('fresh')], session_token, bindings)).status
  ).toBe(201);
  const rows = await entries();
  expect(rows).toEqual([
    {
      battle_id: 'fresh',
      delivery_state: 'pending',
      locator: expect.stringMatching(/^[A-Za-z0-9_-]{22}$/)
    }
  ]);
  const id = rows[0].locator;
  await tick(bindings);
  expect(fetchSpy).toHaveBeenCalledTimes(3);
  const [url, init] = fetchSpy.mock.calls[2];
  expect(url).toBe('https://api.push.apple.com/3/device/' + device);
  expect(JSON.parse(init?.body as string)).toEqual({
    aps: {
      alert: {
        'title-loc-key': 'New Ghost Battle',
        'loc-key': 'A player faced your ghost board. Tap to watch the replay.'
      }
    },
    v: 1,
    id
  });
  const resolved = await worker.fetch(
    post('/ghost-battles/resolve', { id }, await session(receiver)),
    bindings
  );
  expect(resolved.status).toBe(200);
  const { battle: replay } = await resolved.json<{
    battle: { download_url: string };
  }>();
  const signed = new URL(replay.download_url);
  expect(signed.hostname).toMatch(/\.r2\.cloudflarestorage\.com$/);
  expect(signed.searchParams.get('X-Amz-Signature')).toMatch(/^[a-f0-9]{64}$/);
});

test('without a grant a retry leaves one inbox-only entry and no dispatch', async () => {
  const spy = vi.spyOn(globalThis, 'fetch');
  expect((await upload(1, [battle('solo')])).status).toBe(201);
  expect((await upload(1, [battle('solo')])).status).toBe(200);
  const rows = await entries();
  expect(rows).toEqual([
    { battle_id: 'solo', delivery_state: 'none', locator: expect.any(String) }
  ]);
  const inbox = await worker.fetch(
    new Request(origin + '/ghost-battles/inbox', {
      headers: { Authorization: 'Bearer ' + (await session(receiver)) }
    }),
    env
  );
  expect(await inbox.json()).toMatchObject({
    items: [{ id: rows[0].locator }]
  });
  await tick({ ...env, APNS_PUSH_ENABLED: 'true' });
  expect(spy).not.toHaveBeenCalled();
});

test('ranks each opponent by day, hour, time and ID before applying cooldown', async () => {
  const battles = [
    battle('lower-day', receiver, NOW, 8, 21),
    battle('lower-hour', receiver, NOW, 9, 6),
    battle('z'),
    battle('a'),
    battle('older', receiver, NOW - 2000)
  ];
  expect((await upload(1, battles)).status).toBe(201);
  expect((await entries()).map((r) => r.battle_id)).toEqual(['z']);
});

test('only first-write IDs compete for an opponent', async () => {
  expect((await upload(1, [battle('old')], null)).status).toBe(201);
  expect(
    (await upload(2, [battle('old', receiver, NOW, 12), battle('new')])).status
  ).toBe(201);
  expect((await entries()).map((r) => r.battle_id)).toEqual(['new']);
});

test('caps at 15 by recording time then descending ID', async () => {
  const ids = Array.from({ length: 17 }, (_, i) => String(10 + i));
  await seed(ids);
  expect(
    (
      await upload(
        1,
        ids.map((id) => battle(id, id, id === '10' ? NOW : NOW - 100))
      )
    ).status
  ).toBe(201);
  expect((await entries()).map((r) => r.battle_id)).toEqual([
    '10',
    '26',
    '25',
    '24',
    '23',
    '22',
    '21',
    '20',
    '19',
    '18',
    '17',
    '16',
    '15',
    '14',
    '13'
  ]);
});

test('suppresses the pair for six hours across bundles', async () => {
  expect((await upload(1, [battle('first')])).status).toBe(201);
  vi.mocked(Date.now).mockReturnValue(NOW + 21_599_999);
  expect((await upload(2, [battle('early')])).status).toBe(201);
  expect((await entries()).map((r) => r.battle_id)).toEqual(['first']);
  vi.mocked(Date.now).mockReturnValue(NOW + 21_600_001);
  expect((await upload(3, [battle('later')])).status).toBe(201);
  expect((await entries()).map((r) => r.battle_id)).toEqual(['first', 'later']);
});

test('skips self, zero, future and expired battles and allows five minutes of skew', async () => {
  await seed(['future', 'expired']);
  expect(
    (
      await upload(1, [
        battle('self', uploader),
        battle('zero', zero),
        battle('future', 'future', NOW + 600_000),
        battle('expired', 'expired', NOW - 432_000_000),
        battle('edge', receiver, NOW + 300_000)
      ])
    ).status
  ).toBe(201);
  expect((await entries()).map((r) => r.battle_id)).toEqual(['edge']);
});

test('D1 enqueue failure preserves the committed 201 receipt', async () => {
  await env.DB.prepare(
    "CREATE TRIGGER fail_enqueue BEFORE INSERT ON ghost_inbox BEGIN SELECT RAISE(ABORT, 'enqueue failure'); END"
  ).run();
  const error = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  const res = await upload(1, [battle('durable')]);
  expect(res.status).toBe(201);
  expect(await res.json()).toMatchObject({ outcome: 'stored' });
  expect(error.mock.calls.flat().join(' ')).toContain(
    'ghost.push.enqueue_failed'
  );
  expect(await entries()).toEqual([]);
  expect((await upload(1, [battle('durable')])).status).toBe(200);
});
