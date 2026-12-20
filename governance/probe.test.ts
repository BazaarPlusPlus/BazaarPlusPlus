import { expect, test } from 'vite-plus/test';
import {
  probeHeaders,
  probeFreshness,
  runProbe,
  verifyNpmCompatibility
} from './probe.ts';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

function response(
  body: unknown,
  headers: Record<string, string> = {},
  status = 200
): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json', ...headers }
  });
}

test('headers uses two sequential GET requests and reports cache/CORS fields', async () => {
  const calls: { url: string; method: string }[] = [];
  const result = await probeHeaders(async (url, init) => {
    calls.push({ url, method: init?.method ?? 'GET' });
    return response(
      {},
      {
        'cf-cache-status': 'HIT',
        'cache-control': 'public',
        'access-control-allow-origin': '*',
        vary: 'Accept-Encoding'
      }
    );
  });
  expect(calls).toHaveLength(8);
  expect(calls.every((call) => call.method === 'GET')).toBe(true);
  expect(result.violations).toHaveLength(0);
});

test('strict mode turns a T3 dynamic response into a circuit failure', async () => {
  const code = await runProbe(['--headers', '--strict'], {
    fetchImpl: async () => response({}, { 'cf-cache-status': 'DYNAMIC' })
  });
  expect(code).toBe(1);
});

test('freshness accepts yesterday and reachable status documents', async () => {
  const now = new Date('2026-12-21T12:00:00Z');
  const calls: string[] = [];
  const code = await probeFreshness(now, async (url) => {
    calls.push(url);
    if (url.includes('heroes'))
      return response({ window: { end: '2026-12-20' } });
    return response({ schemaVersion: 1, channel: 'online', buildid: '1' });
  }).then(() => 0);
  expect(code).toBe(0);
  expect(calls).toHaveLength(3);
});

test('npm compatibility loads the published reader against a local catalog', async () => {
  const directory = fs.mkdtempSync(
    path.join(os.tmpdir(), 'bpp-probe-catalog-')
  );
  fs.writeFileSync(
    path.join(directory, 'index.json'),
    JSON.stringify({
      version: 4,
      text: { en: 'text.json', zh: 'text.json' },
      encounters: { en: 'encounters.json', zh: 'encounters.json' },
      fx: { card: 'fx.json' }
    })
  );
  fs.writeFileSync(
    path.join(directory, 'text.json'),
    JSON.stringify({ version: 2, cards: {}, enchantments: [] })
  );
  fs.writeFileSync(
    path.join(directory, 'encounters.json'),
    JSON.stringify({ version: 1, encounters: {} })
  );
  fs.writeFileSync(
    path.join(directory, 'fx.json'),
    JSON.stringify({ version: 1, textures: {} })
  );
  const runner = async (_command: string, args: string[], cwd?: string) => {
    if (args[0] === 'pack')
      return { status: 0, stdout: 'ui.tgz\n', stderr: '' };
    const module = path.join(
      cwd!,
      'node_modules/@bazaarplusplus/ui/dist/catalog'
    );
    fs.mkdirSync(module, { recursive: true });
    fs.writeFileSync(
      path.join(module, 'index.js'),
      `export const readPublishedCatalog = (value) => value; export const catalogVersions = { text: 2, encounters: 1, material: 1 };`
    );
    return { status: 0, stdout: '', stderr: '' };
  };
  await expect(
    verifyNpmCompatibility(directory, async () => response({}), runner)
  ).resolves.toBeUndefined();
  fs.rmSync(directory, { recursive: true, force: true });
});

test('npm compatibility failure is surfaced for the circuit breaker', async () => {
  const directory = fs.mkdtempSync(
    path.join(os.tmpdir(), 'bpp-probe-catalog-fail-')
  );
  await expect(
    verifyNpmCompatibility(
      directory,
      async () => response({}),
      async () => ({ status: 1, stdout: '', stderr: 'registry unavailable' })
    )
  ).rejects.toThrow('npm pack failed');
  fs.rmSync(directory, { recursive: true, force: true });
});
