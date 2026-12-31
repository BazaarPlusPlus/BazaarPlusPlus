import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';
import { modDataObject, uploadModData } from './mod-data.ts';
import type { StoredObject } from '../storage/r2-store.ts';

function memoryStore() {
  const objects = new Map<string, StoredObject>();
  return {
    objects,
    async get(key: string) {
      return objects.get(key) ?? null;
    },
    async put(key: string, bytes: Buffer) {
      objects.set(key, { bytes, etag: `"${objects.size}"` });
      return true;
    }
  };
}

function fixture(name: string): Buffer {
  return fs.readFileSync(
    path.join(import.meta.dirname, '../fixtures/mod-data', name)
  );
}

function paddedFixture(name: string, paddingBytes: number): Buffer {
  const value = JSON.parse(fixture(name).toString()) as Record<string, unknown>;
  value.padding = 'x'.repeat(paddingBytes);
  return Buffer.from(JSON.stringify(value));
}

test('mod data names map to fixed keys and are checked before upload', () => {
  expect(modDataObject('supporters', fixture('supporters.json'))).toBe(
    'supporters/supporter-list.json'
  );
  expect(() => modDataObject('supporters', Buffer.from('[]'))).toThrow(
    'supporters must be a non-empty array'
  );
  expect(() => modDataObject('builds', Buffer.from('[]'))).toThrow(
    'mod data must be one of supporters, voice-lines, zh-names'
  );
  expect(() => modDataObject('voice-lines', Buffer.from('[]'))).toThrow(
    'smaller than 102400 bytes'
  );
  expect(() => modDataObject('supporters', Buffer.from('{oops'))).toThrow();
  expect(() =>
    modDataObject('supporters', Buffer.from('[{"name":"x"}]'))
  ).toThrow('tier must be a positive integer');
});

test('production fixtures satisfy all three structural validators', () => {
  expect(modDataObject('supporters', fixture('supporters.json'))).toBe(
    'supporters/supporter-list.json'
  );
  expect(
    modDataObject('voice-lines', paddedFixture('voice-lines.json', 102400))
  ).toBe('voice-lines/voice-lines.json');
  expect(modDataObject('zh-names', paddedFixture('zh-names.json', 10240))).toBe(
    'zh-names/zh-names.json'
  );
});

test('matches the mod hash for midpoint durations and rejects duplicate stems', () => {
  const midpoint = {
    schemaVersion: 1,
    contentHash:
      'sha256:95af55b780d945e901430427a070fe01ab5bfa6adc9b1c19d6d505bbe96177da',
    count: 1,
    lines: [{ stem: 'x', english: 'x', chinese: '', durationSeconds: 1.125 }]
  };
  expect(
    modDataObject(
      'voice-lines',
      Buffer.from(JSON.stringify({ ...midpoint, padding: 'x'.repeat(102400) }))
    )
  ).toBe('voice-lines/voice-lines.json');

  const duplicate = {
    ...midpoint,
    count: 2,
    lines: [...midpoint.lines, { ...midpoint.lines[0], stem: 'X' }]
  };
  expect(() =>
    modDataObject(
      'voice-lines',
      Buffer.from(JSON.stringify({ ...duplicate, padding: 'x'.repeat(102400) }))
    )
  ).toThrow('duplicate stem');
});

test('an upload writes the file under its key and returns its public URL', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-mod-data-'));
  const file = path.join(dir, 'supporter-list.json');
  fs.writeFileSync(file, '[{"name":"x","tier":2}]');
  const store = memoryStore();
  await expect(uploadModData('supporters', file, { store })).resolves.toBe(
    'https://cdn.bazaarplusplus.com/mod-data/supporters/supporter-list.json'
  );
  expect(
    store.objects.get('supporters/supporter-list.json')!.bytes.toString()
  ).toBe('[{"name":"x","tier":2}]');
});
