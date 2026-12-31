import { env } from 'cloudflare:test';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import worker from '../../src/index';
import {
  FIXTURE_CREATED_AT_MS,
  makeBundleFixture,
  sealBundle,
  uploadRequest
} from '../fixtures/bundle';

let sequence = 0;
function bundleId() {
  return String(sequence).padStart(26, '0');
}

beforeEach(() => {
  sequence++;
  vi.spyOn(Date, 'now').mockReturnValue(FIXTURE_CREATED_AT_MS);
});
afterEach(() => vi.restoreAllMocks());

const clean = {
  schema_version: 1,
  verdict: 'clean',
  stage: 'startup',
  has_minisign_verification: true,
  findings: []
};

async function upload(integrity: unknown, header?: string) {
  const runBytes = new Uint8Array([31, 139, 8, 0, 9, 2, 7]);
  const { manifest } = await makeBundleFixture({
    runBytes,
    bundleId: bundleId(),
    runId: `run-${sequence}`,
    battleId: `battle-${sequence}`
  });
  const { body, headers } = await sealBundle(
    { ...manifest, environment_integrity: integrity },
    runBytes
  );
  headers.set('CF-Connecting-IP', `192.0.2.${sequence}`);
  if (header) headers.set('X-BPP-Integrity', header);
  return worker.fetch(uploadRequest(body, headers), env);
}

function stored() {
  return env.DB.prepare(
    'SELECT integrity_verdict, integrity_reasons, integrity_minisign FROM bundles WHERE bundle_id = ?'
  )
    .bind(bundleId())
    .first();
}

test.each([undefined, null])(
  'legacy integrity %s leaves D1 columns null',
  async (value) => {
    expect((await upload(value, 'v1;dirty;probe_error')).status).toBe(201);
    expect(await stored()).toEqual({
      integrity_verdict: null,
      integrity_reasons: null,
      integrity_minisign: null
    });
  }
);

test.each([
  ['clean', true, [], '[]'],
  [
    'dirty',
    true,
    [
      { detail: 'Mod_2.4-x', code: 'extra_plugin_file' },
      { code: 'probe_error', detail: null }
    ],
    '[{"code":"extra_plugin_file","detail":"Mod_2.4-x"},{"code":"probe_error"}]'
  ],
  [
    'unverified_build',
    false,
    [{ code: 'manifest_missing' }],
    '[{"code":"manifest_missing"}]'
  ],
  [
    'dev_build',
    false,
    [{ code: 'dev_build_detected' }],
    '[{"code":"dev_build_detected"}]'
  ]
] as const)(
  'shadow mode stores %s',
  async (verdict, verified, findings, reasons) => {
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const header = 'v1;dirty;extra_plugin_file,probe_error';
    const response = await upload(
      {
        ...clean,
        verdict,
        stage: 'action',
        has_minisign_verification: verified,
        findings
      },
      header
    );
    expect(response.status).toBe(201);
    expect(await stored()).toEqual({
      integrity_verdict: verdict,
      integrity_reasons: reasons,
      integrity_minisign: verified ? 1 : 0
    });
    const events = log.mock.calls.map(
      ([line]) => JSON.parse(String(line)) as Record<string, unknown>
    );
    expect(events.find((e) => e.event === 'bundle.ingest')).toMatchObject({
      integrity_header: header,
      integrity_verdict: verdict,
      integrity_minisign: verified
    });
    expect(JSON.stringify(events)).not.toContain('Mod_2.4-x');
  }
);

const finding = { code: 'manifest_file_hash_mismatch', detail: 'a'.repeat(64) };
test('accepts 16 findings with 64-character details', async () => {
  expect(
    (
      await upload({
        ...clean,
        findings: Array.from({ length: 16 }, () => ({ ...finding }))
      })
    ).status
  ).toBe(201);
});

test.each([
  { schema_version: 2 },
  { verdict: 'unknown' },
  { stage: 'boot' },
  { has_minisign_verification: 1 },
  { extra: true },
  { findings: {} },
  { findings: [null] },
  { findings: [{ code: 'unknown' }] },
  { findings: [{ ...finding, extra: true }] },
  { findings: Array.from({ length: 17 }, () => ({ ...finding })) },
  ...['a/b', 'a\\b', 'a b', 'a\nb', '', 'x'.repeat(65), 42].map((detail) => ({
    findings: [{ ...finding, detail }]
  }))
])('rejects malformed integrity %# before storage', async (patch) => {
  const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  const response = await upload({ ...clean, ...patch }, 'v1;clean');
  expect(response.status).toBe(422);
  expect(await response.json()).toMatchObject({
    error: {
      code: 'invalid_bundle',
      details: { reason: 'manifest_schema_invalid' }
    }
  });
  expect(await stored()).toBeNull();
  expect(
    await env.BUNDLE_BUCKET.head(`bundles/2026-08-02/${bundleId()}.bundle`)
  ).toBeNull();
  expect(
    log.mock.calls.map(([line]) => JSON.parse(String(line)) as unknown)
  ).toContainEqual(
    expect.objectContaining({
      event: 'worker.http_error',
      integrity_header: 'v1;clean'
    })
  );
});

test.each(['v1;dirty;foo/bar', 'v1;dirty;' + 'a'.repeat(120), 'v1;other'])(
  'ignores invalid integrity header %#',
  async (header) => {
    const log = vi.spyOn(console, 'log').mockImplementation(() => undefined);
    const error = vi
      .spyOn(console, 'error')
      .mockImplementation(() => undefined);
    expect((await upload(clean, header)).status).toBe(201);
    expect((await upload({}, header)).status).toBe(422);
    const lines = [...log.mock.calls, ...error.mock.calls].flat().join(' ');
    expect(lines).not.toContain('integrity_header');
    expect(lines).not.toContain(header);
  }
);
