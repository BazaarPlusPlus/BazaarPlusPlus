import { afterEach, describe, expect, test, vi } from 'vitest';

import { verifyOfficialGameAccount } from '../../src/modules/game-account-verifier';

const gameToken = 'sensitive-game-token';
const id = '829314057693184207';
const username = 'sensitive-player-name';
const body = JSON.stringify({ id, username });
const headers = { 'X-Trace': 'sensitive-header' };

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

describe.each(['sdk', 'legacy'] as const)('%s verification', (authProvider) => {
  async function checkFailure(
    response: Response | Error,
    reason: string,
    upstreamStatus?: number,
    flags?: { has_id: boolean; has_username: boolean }
  ) {
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    vi.stubGlobal('fetch', async () => {
      if (response instanceof Error) throw response;
      return response;
    });
    await expect(
      verifyOfficialGameAccount({
        authProvider,
        gameToken,
        platform: 'sensitive-platform',
        flavor: 'sensitive-flavor'
      })
    ).rejects.toMatchObject(
      reason === 'token_rejected'
        ? { code: 'game_token_rejected', status: 401 }
        : { code: 'game_api_unavailable', status: 502 }
    );

    expect(log.mock.calls).toEqual([[expect.any(String)]]);
    const event = JSON.parse(log.mock.calls[0][0] as string);
    expect(event).toStrictEqual({
      event: 'game_api.verify_failed',
      auth_provider: authProvider,
      reason,
      ...(upstreamStatus === undefined
        ? {}
        : { upstream_status: upstreamStatus }),
      duration_ms: expect.any(Number),
      ...flags
    });
    expect(Number.isInteger(event.duration_ms)).toBe(true);
    expect(event.duration_ms).toBeGreaterThanOrEqual(0);
    for (const secret of [gameToken, id, username, headers['X-Trace']]) {
      expect(JSON.stringify(log.mock.calls)).not.toContain(secret);
    }
  }

  test('network failure omits status and exception details', async () => {
    await checkFailure(new Error(gameToken + body), 'timeout_or_network');
  });

  test.each([401, 403])('rejected token (%i)', async (status) => {
    await checkFailure(
      new Response(body, { status, headers }),
      'token_rejected',
      status
    );
  });

  test('unexpected status', async () => {
    await checkFailure(
      new Response(body, { status: 503, headers }),
      'unexpected_status',
      503
    );
  });

  test('oversized response', async () => {
    await checkFailure(
      new Response(body.repeat(2000)),
      'body_read_failed',
      200
    );
  });

  test('malformed JSON', async () => {
    await checkFailure(new Response(body + '!'), 'invalid_json', 200);
  });

  test('non-object payload', async () => {
    await checkFailure(new Response('[' + body + ']'), 'invalid_payload', 200);
  });

  test('missing username', async () => {
    await checkFailure(
      new Response(body),
      'missing_identity',
      200,
      authProvider === 'sdk' ? { has_id: true, has_username: false } : undefined
    );
  });

  test('missing ID', async () => {
    await checkFailure(
      Response.json({ userName: username, player: { profile: { username } } }),
      'missing_identity',
      200,
      authProvider === 'sdk' ? { has_id: false, has_username: true } : undefined
    );
  });
});
