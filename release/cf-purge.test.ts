import { expect, test } from 'vite-plus/test';
import { purgeCdnUrls } from './cf-purge.ts';

test('purges only the supported mutable URL set and deduplicates', async () => {
  let files: string[] = [];
  const result = await purgeCdnUrls(
    [
      'https://cdn.bazaarplusplus.com/installer/latest.json',
      'https://cdn.bazaarplusplus.com/installer/latest/windows-x86_64.json',
      'https://cdn.bazaarplusplus.com/installer/6.7.0/windows/app.exe',
      'https://cdn.bazaarplusplus.com/installer/latest.json'
    ],
    {
      purge: async (value) => {
        files = value;
      }
    }
  );
  expect(result).toBe(true);
  expect(files).toEqual([
    'https://cdn.bazaarplusplus.com/installer/latest.json',
    'https://cdn.bazaarplusplus.com/installer/latest/windows-x86_64.json'
  ]);
});

test('missing credentials and API permission errors are best effort', async () => {
  const logs: string[] = [];
  await expect(
    purgeCdnUrls(['https://cdn.bazaarplusplus.com/mod-data/a.json'], {
      zoneId: '',
      token: '',
      log: (line) => logs.push(line)
    })
  ).resolves.toBe(false);
  await expect(
    purgeCdnUrls(['https://cdn.bazaarplusplus.com/mod-data/a.json'], {
      zoneId: 'zone',
      token: 'token',
      fetchImpl: async () => new Response('', { status: 403 }),
      log: (line) => logs.push(line)
    })
  ).resolves.toBe(false);
  expect(logs.join('\n')).toMatch(/WARNING/);
});
