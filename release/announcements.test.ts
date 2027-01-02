import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { expect, test, vi } from 'vite-plus/test';
import {
  parseAnnouncements,
  filterActiveNotices,
  filterReleasesForPlatform,
  renderQqReleaseMarkdown,
  publishAnnouncements,
  resolveLocalizedText,
  readAnnouncementsFile,
  type Notice,
  type Release
} from './announcements.ts';
import { createR2Store } from './storage/r2-store.ts';

const notice: Notice = {
  id: 'maintenance-1',
  severity: 'warn',
  platforms: ['android'],
  minAppVersion: '2.9.4',
  maxAppVersion: '2.10.1',
  startsAt: '2027-01-03T02:00:00Z',
  expiresAt: '2027-01-03T03:00:00Z',
  dismissible: true,
  title: { zh: '维护' },
  body: { zh: '稍后重试', en: 'Try later' },
  action: { label: { zh: '详情' }, url: 'https://example.org/info' }
};
const release: Release = {
  version: '2.10.1',
  platforms: ['windows', 'macos', 'android', 'ios'],
  publishedAt: '2027-01-02',
  headline: { zh: '新版本' },
  sections: {
    added: [
      { platforms: ['windows', 'macos'], zh: '托盘' },
      { platforms: ['android'], zh: '触感' },
      { platforms: ['ios'], zh: '音效' }
    ],
    improved: [{ zh: '回放' }]
  }
};
const feed = {
  schemaVersion: 1 as const,
  updatedAt: '2027-01-02T11:22:33Z',
  notices: [notice],
  releases: [release, { ...release, version: '2.9.9' }]
};
test('v1 numeric ordering, fallback and platform-scoped bullets', () => {
  expect(parseAnnouncements(feed)).toEqual(feed);
  expect(resolveLocalizedText(notice.body, 'en')).toBe('Try later');
  expect(resolveLocalizedText({ zh: '内容', en: '' }, 'en')).toBe('内容');
  expect(filterReleasesForPlatform(feed, 'ios')[0].sections).toEqual({
    added: [{ platforms: ['ios'], zh: '音效' }],
    improved: [{ zh: '回放' }]
  });
  expect(
    filterReleasesForPlatform(
      { ...feed, releases: [{ ...release, platforms: ['android'] }] },
      'windows'
    )
  ).toEqual([]);
});
test('rejects invalid feed structure and dates', () => {
  for (const patch of [
    { schemaVersion: 2 },
    { updatedAt: '2027-02-29T01:20:30Z' },
    { updatedAt: '2027-01-03T00:00:00+08:00' },
    { notices: [notice, notice] },
    { releases: [release, release] },
    { releases: [...feed.releases].reverse() }
  ])
    expect(() => parseAnnouncements({ ...feed, ...patch })).toThrow();
  for (const patch of [
    { version: '1.02.3' },
    { publishedAt: '2027-04-31' },
    { platforms: [] },
    { platforms: ['windows', 'windows'] },
    { sections: { fixed: [] } },
    { sections: { added: [{ zh: '文字', platforms: ['linux'] }] } },
    { headline: { zh: ' 未去空格' } },
    { headline: { zh: '汉'.repeat(44000) } }
  ])
    expect(() =>
      parseAnnouncements({ ...feed, releases: [{ ...release, ...patch }] })
    ).toThrow();
});
test('rejects invalid notices, version and time ranges', () => {
  for (const patch of [
    { id: 'A' },
    { severity: 'low' },
    { platforms: [] },
    { dismissible: 0 },
    { body: { zh: '' } },
    { minAppVersion: '2.10.2' },
    { maxAppVersion: '2.10.0-beta' },
    { startsAt: notice.expiresAt },
    { expiresAt: '2027-01-02T03:00:00Z' },
    { startsAt: 'yesterday' }
  ])
    expect(() =>
      parseAnnouncements({ ...feed, notices: [{ ...notice, ...patch }] })
    ).toThrow();
});
test.each([
  'javascript:alert(1)',
  'http://example.org',
  'data:text/html,x',
  'https:///broken',
  'https://?'
])('rejects %s', (url) => {
  expect(() =>
    parseAnnouncements({
      ...feed,
      notices: [{ ...notice, action: { ...notice.action, url } }]
    })
  ).toThrow();
});
test('version endpoints inclusive, start inclusive, expiry exclusive and dismissal conditional', () => {
  const opts = {
    platform: 'android' as const,
    appVersion: '2.9.4',
    now: new Date('2027-01-03T02:00:00Z')
  };
  expect(filterActiveNotices(feed, opts)).toEqual([notice]);
  expect(filterActiveNotices(feed, { ...opts, appVersion: '2.10.1' })).toEqual([
    notice
  ]);
  for (const patch of [
    { platform: 'ios' as const },
    { appVersion: '2.9.3' },
    { appVersion: '2.10.2' },
    { now: new Date('2027-01-03T01:59:59Z') },
    { now: new Date('2027-01-03T03:00:00Z') },
    { dismissedIds: [notice.id] }
  ])
    expect(filterActiveNotices(feed, { ...opts, ...patch })).toEqual([]);
  const mandatory = { ...notice, dismissible: false };
  expect(
    filterActiveNotices(
      { ...feed, notices: [mandatory] },
      { ...opts, dismissedIds: [notice.id] }
    )
  ).toEqual([mandatory]);
});
test('QQ Markdown has a fixed layout and omits empty groups', () => {
  expect(renderQqReleaseMarkdown(release, { androidVersion: '2.9.9' }))
    .toBe(`# BazaarPlusPlus 2.10.1（安卓 2.9.9）
2027-01-02

> 新版本

## ✨ 新增
- 桌面：托盘
- 安卓：触感
- iOS：音效

## ⚡ 改进
- 回放

## 📥 下载
- 官网（Win / Mac / 安卓）：[bazaarplusplus.com/download](https://bazaarplusplus.com/download)
- iOS TestFlight：[加入内测](https://testflight.apple.com/join/3bpgrYy6)（请用 Safari 打开）`);
});
test('QQ dry run supports latest, explicit version and a notes file without fetching files', () => {
  const run = (...args: string[]) =>
    execFileSync(
      'bun',
      [
        '.agents/skills/qq-announce/scripts/announce.ts',
        '--target',
        'test',
        '--platforms',
        '',
        ...args
      ],
      { encoding: 'utf8' }
    );
  const [latest, older] = readAnnouncementsFile().releases;
  expect(run('--from-announcements')).toContain(
    '# BazaarPlusPlus ' + latest.version
  );
  expect(run('--from-announcements', older.version)).toContain(
    '# BazaarPlusPlus ' + older.version
  );
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'qq-notes-'));
  try {
    const notes = path.join(dir, 'notes.md');
    fs.writeFileSync(notes, '# 临时通知\n');
    expect(run('--notes', notes)).toContain(
      'Markdown notes from ' + notes + ' (6 chars)'
    );
  } finally {
    fs.rmSync(dir, { recursive: true });
  }
});
test('dry run and invalid input never write; upload uses public bucket policy then purges', async () => {
  const events: string[] = [];
  const store = createR2Store({
    accountId: 'a'.repeat(32),
    accessKeyId: 'key',
    secretAccessKey: 'secret',
    prefix: '',
    fetchImpl: async (url, init) => {
      events.push(init.method + ' ' + new URL(url).pathname);
      if (init.method === 'GET') return new Response(null, { status: 404 });
      expect(init.headers['cache-control']).toBe(
        'public, max-age=60, s-maxage=60, stale-while-revalidate=300'
      );
      expect(init.headers['content-type']).toBe('application/json');
      expect(JSON.parse(String(init.body))).toEqual(feed);
      return new Response(null, { status: 200 });
    }
  });
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'announcements-'));
  try {
    const filePath = path.join(dir, 'feed.json');
    const log = vi.fn();
    const opts = {
      filePath,
      store,
      log,
      purge: async (urls: string[]) => {
        events.push(...urls);
      }
    };
    fs.writeFileSync(filePath, '{}');
    await expect(
      publishAnnouncements({ ...opts, upload: true })
    ).rejects.toThrow();
    fs.writeFileSync(filePath, JSON.stringify(feed));
    await publishAnnouncements(opts);
    expect(log).toHaveBeenCalledWith(
      'Dry run: 1 notices, 2 releases, ' + fs.statSync(filePath).size + ' bytes'
    );
    expect(events).toEqual([]);
    await publishAnnouncements({ ...opts, upload: true });
    expect(events).toEqual([
      'GET /bazaarplusplus-public/installer/latest/announcements.json',
      'PUT /bazaarplusplus-public/installer/latest/announcements.json',
      'https://cdn.bazaarplusplus.com/installer/latest/announcements.json'
    ]);
  } finally {
    fs.rmSync(dir, { recursive: true });
  }
});
