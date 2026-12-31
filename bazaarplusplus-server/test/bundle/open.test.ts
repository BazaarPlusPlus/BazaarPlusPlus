import { describe, expect, test, vi } from 'vitest';

import checksums from '../../contracts/v6/fixtures/checksums.json';
import runOnlyBase64 from '../../contracts/v6/fixtures/run-only.bundle.b64?raw';
import manifest from '../../contracts/v6/fixtures/run-only.manifest.json';
import segmentMismatchBase64 from '../../contracts/v6/fixtures/segment-digest-mismatch.bundle.b64?raw';
import { openBundle } from '../../src/bundle/open';
import {
  decodeBase64,
  makeBundleFixture,
  sealBundle,
  stream
} from '../fixtures/bundle';

async function rejection(promise: Promise<unknown>): Promise<unknown> {
  return promise.then(
    () => undefined,
    (error: unknown) => error
  );
}

describe('openBundle', () => {
  test('rejects year 10000 before exposing an unsigned object key', async () => {
    const { body } = await makeBundleFixture({
      createdAtMs: 253_402_300_800_000
    });
    await expect(
      openBundle(stream(body), body.byteLength, null)
    ).rejects.toMatchObject({
      code: 'invalid_bundle',
      details: { reason: 'manifest_schema_invalid' }
    });
  });

  test("cancels the source and rejects the digest with the caller's reason", async () => {
    const bytes = decodeBase64(runOnlyBase64);
    const manifestEnd = 16 + new DataView(bytes.buffer).getUint32(12, false);
    const cancel = vi.fn();
    const source = new ReadableStream({
      type: 'bytes',
      start(controller) {
        controller.enqueue(bytes.slice(0, manifestEnd + 1));
      },
      cancel
    });
    const opened = await openBundle(source, bytes.byteLength, null);
    const reason = new Error('upload no longer needed');

    await opened.body.cancel(reason);

    await expect(opened.digest).rejects.toBe(reason);
    expect(cancel).toHaveBeenCalledExactlyOnceWith(reason);
  });

  test('rejects body and digest with the original source failure', async () => {
    const bytes = decodeBase64(runOnlyBase64);
    const manifestEnd = 16 + new DataView(bytes.buffer).getUint32(12, false);
    const reason = new Error('upload disconnected');
    const source = new ReadableStream({
      type: 'bytes',
      start(controller) {
        controller.enqueue(bytes.slice(0, manifestEnd + 1));
      },
      pull(controller) {
        controller.error(reason);
      }
    });
    const opened = await openBundle(source, bytes.byteLength, null);
    const [bodyError, digestError] = await Promise.all([
      rejection(opened.body.pipeTo(new WritableStream<Uint8Array>())),
      rejection(opened.digest)
    ]);

    expect(bodyError).toBe(reason);
    expect(digestError).toBe(reason);
  });

  test.each([
    [1_048_576, 'undeclared_trailing_bytes'],
    [-1, 'segment_out_of_bounds']
  ])(
    'rejects a declared length difference of %i before reading payload bytes',
    async (difference, reason) => {
      const bytes = decodeBase64(runOnlyBase64);
      const manifestEnd = 16 + new DataView(bytes.buffer).getUint32(12, false);
      const pull = vi.fn(() => {
        throw new Error('payload must not be read');
      });
      const cancel = vi.fn();
      const source = new ReadableStream(
        {
          type: 'bytes',
          start(controller) {
            controller.enqueue(bytes.slice(0, manifestEnd));
          },
          pull,
          cancel
        },
        { highWaterMark: 0 }
      );
      await expect(
        openBundle(source, bytes.byteLength + difference, null)
      ).rejects.toMatchObject({
        status: 422,
        details: { reason }
      });
      expect(pull).not.toHaveBeenCalled();
      expect(cancel).toHaveBeenCalledOnce();
    }
  );
  test('rejects body and digest with the same segment mismatch error', async () => {
    const bytes = decodeBase64(segmentMismatchBase64);
    const opened = await openBundle(stream(bytes), bytes.byteLength, null);
    const [bodyError, digestError] = await Promise.all([
      rejection(opened.body.pipeTo(new WritableStream<Uint8Array>())),
      rejection(opened.digest)
    ]);

    expect(bodyError).toBe(digestError);
    expect(bodyError).toMatchObject({
      status: 422,
      code: 'segment_digest_mismatch',
      message: 'A Bundle segment digest does not match its manifest',
      retryable: false,
      details: undefined
    });
  });

  test('opens and validates the canonical Run-only Bundle', async () => {
    const bytes = decodeBase64(runOnlyBase64);
    const golden = checksums['run-only.bundle.b64'];
    const opened = await openBundle(
      stream(bytes),
      bytes.byteLength,
      golden.sha256
    );

    expect(opened.descriptor).toMatchObject({
      bundleId: manifest.bundle_id,
      runId: manifest.run.run_id,
      uploaderAccountId: manifest.run.player_account_id,
      createdAtMs: manifest.created_at_ms,
      manifestBytes: golden.manifest_bytes,
      objectBytes: golden.decoded_bytes,
      objectKey: `bundles/2026-08-02/${manifest.bundle_id}.bundle`,
      run: {
        offset: manifest.run.payload.offset,
        length: manifest.run.payload.length,
        sha256: manifest.run.payload.sha256
      },
      screenshot: null,
      battles: []
    });
    await expect(
      opened.body.pipeTo(new WritableStream<Uint8Array>())
    ).resolves.toBeUndefined();
    await expect(opened.digest).resolves.toBe(golden.sha256);
  });

  test.each([
    { bundler_version: null, platform: null },
    { bundler_version: '6.5.0', platform: 'desktop' },
    { platform: 'android' },
    { bundler_version: 'v'.repeat(256) }
  ])('opens a Bundle with sealing host provenance %#', async (provenance) => {
    const run = new Uint8Array([1, 2, 3]);
    const { manifest } = await makeBundleFixture({ runBytes: run });
    const { body } = await sealBundle({ ...manifest, ...provenance }, run);
    const opened = await openBundle(stream(body), body.byteLength, null);
    await opened.body.pipeTo(new WritableStream<Uint8Array>());
    await expect(opened.digest).resolves.toMatch(/^[0-9a-f]{64}$/);
  });

  test.each(['961', 961.5, Number.MAX_SAFE_INTEGER + 1])(
    'rejects invalid season peak %s even as the only Run fact',
    async (peak) => {
      const { body } = await makeBundleFixture({
        runProjection: { final_player_peak_rating: peak }
      });
      await expect(
        openBundle(stream(body), body.byteLength, null)
      ).rejects.toMatchObject({
        code: 'invalid_bundle',
        details: { reason: 'manifest_schema_invalid' }
      });
    }
  );

  test.each(['bundler_version', 'platform'])(
    'rejects invalid %s',
    async (field) => {
      const run = new Uint8Array([1, 2, 3]);
      const { manifest } = await makeBundleFixture({ runBytes: run });
      for (const value of [123, {}, 'x'.repeat(257)]) {
        const { body } = await sealBundle({ ...manifest, [field]: value }, run);
        await expect(
          openBundle(stream(body), body.byteLength, null)
        ).rejects.toMatchObject({
          code: 'invalid_bundle',
          details: { reason: 'manifest_schema_invalid' }
        });
      }
    }
  );

  test.each(['winner_combatant_id', 'loser_combatant_id'])(
    'rejects a Battle whose %s is null or missing',
    async (field) => {
      const { manifest } = await makeBundleFixture();
      const run = new Uint8Array([0x1f, 0x8b, 0x08, 0, 5, 4, 3, 2, 1]);
      const projection = (
        manifest.run as { projection: { battles: Record<string, unknown>[] } }
      ).projection;
      for (const mutate of [
        (battle: Record<string, unknown>) => {
          battle[field] = null;
        },
        (battle: Record<string, unknown>) => {
          delete battle[field];
        }
      ]) {
        const battle = structuredClone(projection.battles[0]);
        mutate(battle);
        projection.battles = [battle];
        const { body } = await sealBundle(manifest, run);
        await expect(
          openBundle(stream(body), body.byteLength, null)
        ).rejects.toMatchObject({
          status: 422,
          code: 'invalid_bundle',
          details: { reason: 'manifest_schema_invalid' }
        });
      }
    }
  );

  test('maps an expected whole-Bundle digest mismatch without changing its text', async () => {
    const bytes = decodeBase64(runOnlyBase64);
    const opened = await openBundle(
      stream(bytes),
      bytes.byteLength,
      '0'.repeat(64)
    );
    const [bodyError, digestError] = await Promise.all([
      rejection(opened.body.pipeTo(new WritableStream<Uint8Array>())),
      rejection(opened.digest)
    ]);

    expect(bodyError).toBe(digestError);
    expect(bodyError).toMatchObject({
      status: 422,
      code: 'bundle_digest_mismatch',
      message: 'Bundle digest does not match Content-Digest',
      retryable: false,
      details: undefined
    });
  });
});
