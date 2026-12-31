import { expect, test, vi } from 'vite-plus/test';
import { managedChunkKey } from '../payload/managed-payload-chunks.ts';
import { planGc, executeGc, cliMain } from './r2-gc.ts';
import {
  interopManifestKey,
  readGameLibsLock
} from '../snapshots/snapshot-lock.ts';
import type { GameLibsLock } from '../snapshots/snapshot-lock.ts';
import type {
  R2BucketAdmin,
  R2ListResult,
  R2ObjectSummary,
  StoredObject
} from './r2-store.ts';

class MemoryAdmin implements R2BucketAdmin {
  readonly objects = new Map<
    string,
    { bytes: Buffer; summary: R2ObjectSummary }
  >();
  readonly deleted: string[] = [];

  constructor(
    entries: {
      key: string;
      bytes?: string;
      size?: number;
      lastModified?: Date | null;
    }[]
  ) {
    for (const entry of entries) {
      const bytes = Buffer.from(entry.bytes ?? '');
      this.objects.set(entry.key, {
        bytes,
        summary: {
          key: entry.key,
          size: entry.size ?? bytes.length,
          lastModified:
            entry.lastModified === undefined
              ? new Date('2026-01-01T00:00:00Z')
              : entry.lastModified
        }
      });
    }
  }

  async get(key: string): Promise<StoredObject | null> {
    const object = this.objects.get(key);
    return object ? { bytes: object.bytes, etag: 'memory' } : null;
  }

  async list({ prefix = '' } = {}): Promise<R2ListResult> {
    return {
      objects: [...this.objects.values()]
        .map(({ summary }) => summary)
        .filter(({ key }) => key.startsWith(prefix)),
      isTruncated: false,
      nextContinuationToken: null
    };
  }

  async delete(key: string): Promise<void> {
    this.deleted.push(key);
    this.objects.delete(key);
  }
}

const old = new Date('2025-01-01T00:00:00Z');
const fresh = new Date('2026-12-20T00:00:00Z');

test('GC defaults to a dry-run and never calls delete', async () => {
  const store = new MemoryAdmin([
    { key: 'card-art/index.json', bytes: '{}' },
    { key: 'card-art/aaaaaaaaaaaaaaaaaaaa.webp', size: 40, lastModified: old }
  ]);
  const manifest = await planGc('public', {
    store,
    now: new Date('2026-12-21T00:00:00Z')
  });
  expect(manifest.dryRun).toBe(true);
  expect(manifest.candidateBytes).toBe(40);
  expect(store.deleted).toEqual([]);
});

test('public GC preserves references and the ninety-day age guard', async () => {
  const referenced = 'text-en-12345678901234567890.json';
  const fx = 'fx-12345678901234567890.json';
  const texture = 'tex-12345678901234567890.webp';
  const compressed = 'a'.repeat(64);
  const raw = 'b'.repeat(64);
  const store = new MemoryAdmin([
    {
      key: 'card-art/index.json',
      bytes: JSON.stringify({ text: referenced, fx })
    },
    { key: `card-art/${referenced}`, size: 11, lastModified: old },
    {
      key: `card-art/${fx}`,
      bytes: JSON.stringify({ textures: { _MainTex: { file: texture } } }),
      size: 12,
      lastModified: old
    },
    { key: `card-art/${texture}`, size: 13, lastModified: old },
    { key: 'card-art/bbbbbbbbbbbbbbbbbbbb.webp', size: 14, lastModified: old },
    {
      key: 'card-art/cccccccccccccccccccc.webp',
      size: 15,
      lastModified: fresh
    },
    {
      key: 'installer/latest.json',
      bytes: JSON.stringify({ version: '3.1.1' })
    },
    {
      key: [
        'installer',
        '3.1.1',
        'windows',
        'managed',
        'payload.chunks.txt'
      ].join('/'),
      bytes: `chunk ${raw} 87 ${compressed} 42\n`,
      lastModified: old
    },
    {
      key: 'installer/' + managedChunkKey(compressed),
      size: 16,
      lastModified: old
    },
    {
      key: 'installer/' + managedChunkKey(raw),
      size: 17,
      lastModified: old
    },
    { key: 'game-status/latest.json', size: 18, lastModified: old }
  ]);
  const manifest = await planGc('public', {
    store,
    now: new Date('2026-12-21T00:00:00Z'),
    minAgeDays: 90
  });
  expect(manifest.candidates.map(({ key }) => key)).toEqual([
    'card-art/bbbbbbbbbbbbbbbbbbbb.webp',
    'installer/' + managedChunkKey(raw)
  ]);
  expect(manifest.kept.map(({ key }) => key)).toEqual(
    expect.arrayContaining([
      'card-art/index.json',
      `card-art/${referenced}`,
      `card-art/${fx}`,
      `card-art/${texture}`,
      'card-art/cccccccccccccccccccc.webp',
      'installer/' + managedChunkKey(compressed),
      'game-status/latest.json'
    ])
  );
  expect(manifest.candidateBytes).toBe(31);
  await executeGc(manifest, store);
  expect(store.deleted).toContain('installer/' + managedChunkKey(raw));
  expect(store.objects.has('installer/' + managedChunkKey(compressed))).toBe(
    true
  );
});

test('game-libs keeps the locked manifest and one previous family version', async () => {
  const current = 'game-libs/windows-online-1.0.1-online-windows-x-abc.json';
  const previous = 'game-libs/windows-online-1.0.0-online-windows-x-old.json';
  const older = 'game-libs/windows-online-0.9.0-online-windows-x-oldest.json';
  const store = new MemoryAdmin([
    {
      key: current,
      bytes: JSON.stringify({ sha256: 'a'.repeat(64) }),
      size: 10,
      lastModified: fresh
    },
    {
      key: previous,
      bytes: JSON.stringify({ sha256: 'b'.repeat(64) }),
      size: 20,
      lastModified: new Date('2026-01-01T00:00:00Z')
    },
    {
      key: older,
      bytes: JSON.stringify({ sha256: 'c'.repeat(64) }),
      size: 30,
      lastModified: old
    },
    {
      key: `game-libs/${'a'.repeat(64)}.tar.gz`,
      size: 100,
      lastModified: fresh
    },
    {
      key: `game-libs/${'b'.repeat(64)}.tar.gz`,
      size: 200,
      lastModified: fresh
    },
    {
      key: `game-libs/${'c'.repeat(64)}.tar.gz`,
      size: 300,
      lastModified: fresh
    }
  ]);
  const lock = {
    schemaVersion: 1,
    staleAfterDays: 30,
    entries: {
      'macos-online': null,
      'macos-staging': null,
      'macos-ptr': null,
      'windows-online': {
        gameVersion: '1.0.1-online-windows-x-abc',
        sha256: 'a'.repeat(64),
        buildid: '1',
        steamBranch: 'public',
        capturedAt: '2026-12-20T00:00:00Z'
      },
      'windows-staging': null,
      'windows-ptr': null,
      'android-publisher': null,
      'android-play': null
    }
  } as GameLibsLock;
  const manifest = await planGc('game-libs', { store, lock, keepPrevious: 1 });
  expect(manifest.kept.map(({ key }) => key)).toEqual(
    expect.arrayContaining([
      current,
      previous,
      `game-libs/${'a'.repeat(64)}.tar.gz`,
      `game-libs/${'b'.repeat(64)}.tar.gz`
    ])
  );
  expect(manifest.candidates.map(({ key }) => key)).toEqual([
    older,
    `game-libs/${'c'.repeat(64)}.tar.gz`
  ]);
  expect(manifest.candidateBytes).toBe(330);
});

test('game-libs keeps pinned UnityDependencies even when the stored manifest predates the pin', async () => {
  const lock = readGameLibsLock();
  for (const key of Object.keys(lock.entries))
    if (key !== 'android-publisher') lock.entries[key] = null;
  const entry = lock.entries['android-publisher']!;
  const pinned = `game-libs/unityDeps/${entry.unityDeps.sha256}.zip`;
  const unused = `game-libs/unityDeps/${'b'.repeat(64)}.zip`;
  const store = new MemoryAdmin([
    { key: interopManifestKey('publisher', entry.versionCode), bytes: '{}' },
    { key: pinned },
    { key: unused }
  ]);
  const manifest = await planGc('game-libs', { store, lock });
  expect(manifest.kept.map(({ key }) => key)).toContain(pinned);
  expect(manifest.candidates.map(({ key }) => key)).toEqual([unused]);
});

test('--apply executes exactly the planned deletion manifest', async () => {
  const store = new MemoryAdmin([
    { key: 'card-art/index.json', bytes: '{}' },
    { key: 'card-art/aaaaaaaaaaaaaaaaaaaa.webp', size: 7, lastModified: old }
  ]);
  const planned = await planGc('public', {
    store,
    now: new Date('2026-12-21T00:00:00Z')
  });
  const applied = await executeGc(planned, store);
  expect(applied.dryRun).toBe(false);
  expect(store.deleted).toEqual(['card-art/aaaaaaaaaaaaaaaaaaaa.webp']);
});

const art = 'card-art/aaaaaaaaaaaaaaaaaaaa.webp';
const now = new Date('2026-12-21T00:00:00Z');

test('GC follows the opaque token and considers both pages', async () => {
  const store = new MemoryAdmin([
    { key: 'card-art/index.json', bytes: '{}' },
    { key: art, lastModified: old }
  ]);
  const { objects } = await store.list();
  const list = vi
    .spyOn(store, 'list')
    .mockResolvedValueOnce({
      objects: objects.slice(0, 1),
      isTruncated: true,
      nextContinuationToken: 'opaque/+=&'
    })
    .mockResolvedValueOnce({
      objects: objects.slice(1),
      isTruncated: false,
      nextContinuationToken: null
    });
  const manifest = await planGc('public', { store, now });
  expect(list).toHaveBeenCalledTimes(2);
  expect(list).toHaveBeenNthCalledWith(2, {
    prefix: '',
    continuationToken: 'opaque/+=&'
  });
  expect(manifest.kept.map((x) => x.key)).toEqual(['card-art/index.json']);
  expect(manifest.candidates.map((x) => x.key)).toEqual([art]);
});

test('a truncated listing without a token aborts before deletion', async () => {
  const store = new MemoryAdmin([{ key: art, lastModified: old }]);
  vi.spyOn(store, 'list').mockResolvedValueOnce({
    ...(await store.list()),
    isTruncated: true
  });
  await expect(
    cliMain(['--bucket=public', '--apply'], { store })
  ).rejects.toThrow('without a continuation token');
  expect(store.deleted).toEqual([]);
});

test.each([false, true])(
  'missing card reference aborts apply (index present: %s)',
  async (hasIndex) => {
    const fx = 'fx-12345678901234567890.json';
    const store = new MemoryAdmin([
      { key: art, lastModified: old },
      ...(hasIndex
        ? [{ key: 'card-art/index.json', bytes: JSON.stringify({ fx }) }]
        : [])
    ]);
    await expect(
      cliMain(['--bucket=public', '--apply'], { store })
    ).rejects.toThrow(hasIndex ? fx : 'card-art/index.json');
    expect(store.deleted).toEqual([]);
  }
);

test('unknown modification times protect both chunks and card art', async () => {
  const chunk = 'installer/' + managedChunkKey('c'.repeat(64));
  const store = new MemoryAdmin([
    { key: 'card-art/index.json', bytes: '{}' },
    { key: art, lastModified: null },
    { key: chunk, lastModified: null }
  ]);
  const manifest = await planGc('public', { store, now });
  expect(manifest.kept.map((x) => x.key)).toEqual(
    expect.arrayContaining([art, chunk])
  );
  expect(manifest.candidates).toEqual([]);
});

test('a platform pointer pins chunks beyond the three newest releases', async () => {
  const store = new MemoryAdmin([
    { key: 'installer/latest/windows.json', bytes: '{"version":"1.0.0"}' },
    ...[1, 2, 3, 4, 10].flatMap((v) => {
      const sha = v.toString(16).repeat(64);
      return [
        {
          key: `installer/${v}.0.0/windows/payload.chunks.txt`,
          bytes: `chunk ${'f'.repeat(64)} 87 ${sha} 42\n`
        },
        { key: 'installer/' + managedChunkKey(sha), lastModified: old }
      ];
    })
  ]);
  const manifest = await planGc('public', { store, now });
  expect(manifest.candidates.map((x) => x.key)).toEqual([
    'installer/' + managedChunkKey('2'.repeat(64))
  ]);
});

test.each(['keep-previous', 'keep-releases', 'min-age-days'])(
  'rejects negative --%s',
  async (flag) => {
    await expect(
      cliMain(['--bucket=public', `--${flag}=-1`], {
        store: new MemoryAdmin([])
      })
    ).rejects.toThrow(`--${flag} must be a non-negative integer`);
  }
);
test('rejects conflicting modes', async () => {
  await expect(
    cliMain(['--bucket=public', '--apply', '--dry-run'], {
      store: new MemoryAdmin([])
    })
  ).rejects.toThrow('--apply and --dry-run cannot be used together');
});
