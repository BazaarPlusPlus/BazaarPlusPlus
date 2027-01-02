import { env } from 'cloudflare:test';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';

import worker from '../../src/index';
import {
  FIXTURE_CREATED_AT_MS,
  makeBundleFixture,
  uploadRequest
} from '../fixtures/bundle';
import { ghostHeaders } from '../fixtures/ghost';

beforeEach(() => {
  vi.spyOn(Date, 'now').mockReturnValue(FIXTURE_CREATED_AT_MS);
});

afterEach(() => vi.restoreAllMocks());

describe('POST /bundles', () => {
  test.each([
    [253_402_300_800_000, FIXTURE_CREATED_AT_MS, 'manifest_schema_invalid'],
    [
      FIXTURE_CREATED_AT_MS + 16 * 60_000,
      FIXTURE_CREATED_AT_MS,
      'bundle_in_future'
    ],
    [
      FIXTURE_CREATED_AT_MS,
      FIXTURE_CREATED_AT_MS + 16 * 60_000,
      'battle_in_future'
    ]
  ] as const)(
    'rejects %s / %s before storage (%s)',
    async (createdAtMs, recordedAtMs, reason) => {
      const fixture = await makeBundleFixture({ createdAtMs, recordedAtMs });
      const put = vi.spyOn(env.BUNDLE_BUCKET, 'put');
      const prepare = vi.spyOn(env.DB, 'prepare');
      const res = await worker.fetch(
        uploadRequest(fixture.body, fixture.headers),
        env
      );
      expect(res.status).toBe(422);
      expect(await res.json()).toMatchObject({
        error: { code: 'invalid_bundle', details: { reason } }
      });
      expect(put).not.toHaveBeenCalled();
      expect(prepare).not.toHaveBeenCalled();
      expect((await env.BUNDLE_BUCKET.list()).objects).toEqual([]);
      expect(
        await env.DB.prepare('SELECT bundle_id FROM bundles').first()
      ).toBeNull();
    }
  );

  test('year 10000 leaves both listings usable after a five-minute skew upload', async () => {
    const origin = 'https://mod-api-v6.bazaarplusplus.com';
    for (const [createdAtMs, status] of [
      [253_402_300_800_000, 422],
      [FIXTURE_CREATED_AT_MS + 300_000, 201]
    ] as const) {
      const fixture = await makeBundleFixture({ createdAtMs });
      expect(
        (await worker.fetch(uploadRequest(fixture.body, fixture.headers), env))
          .status
      ).toBe(status);
    }
    vi.mocked(Date.now).mockReturnValue(FIXTURE_CREATED_AT_MS + 120_000);
    const list = await worker.fetch(
      new Request(
        origin + '/bundles?available_from_ms=' + (FIXTURE_CREATED_AT_MS - 1000),
        { headers: { Authorization: 'Bearer ' + env.BUNDLE_SYNC_TOKEN } }
      ),
      env
    );
    expect(list.status).toBe(200);
    expect(await list.text()).toContain('01J00000000000000000000001');
    const ghost = await worker.fetch(
      new Request(
        origin + '/ghost-battles?player_account_id=account-uploader',
        { headers: await ghostHeaders('account-uploader') }
      ),
      env
    );
    expect(ghost.status).toBe(200);
    expect(await ghost.text()).toContain('battle-001');
  });
});
