import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, expect, test, vi } from 'vite-plus/test';
import { createSpaLocation } from '../src/app/router';
import DownloadPage from '../src/features/download/DownloadPage';
import {
  loadAnnouncements,
  visibleNotices,
  type AnnouncementsFeed
} from '../src/features/download/announcements';

const feed: AnnouncementsFeed = {
  schemaVersion: 1,
  updatedAt: '2027-01-02T13:24:35Z',
  notices: [
    {
      id: 'outage',
      severity: 'urgent',
      platforms: ['macos'],
      dismissible: false,
      title: { zh: '维护中', en: 'Maintenance' },
      body: { zh: '请稍后重试', en: '' },
      action: {
        label: { zh: '详情', en: 'Details' },
        url: 'https://example.org/status'
      }
    }
  ],
  releases: [
    {
      version: '4.12.3',
      platforms: ['macos', 'android'],
      publishedAt: '2027-01-02',
      headline: { zh: '版本亮点', en: 'Highlights' },
      sections: {
        added: [{ zh: '新地图', en: 'Map' }],
        fixed: [{ platforms: ['android'], zh: '音效', en: 'Audio' }],
        improved: [{ zh: '速度', en: 'Speed' }]
      }
    }
  ]
};
afterEach(() => {
  vi.unstubAllGlobals();
});
test('loads v1 from the public CDN', async () => {
  const get = vi.fn(async () => Response.json(feed));
  vi.stubGlobal('fetch', get);
  expect(await loadAnnouncements()).toEqual(feed);
  expect(get).toHaveBeenCalledWith(
    'https://cdn.bazaarplusplus.com/installer/latest/announcements.json',
    { signal: undefined }
  );
});
test('network, HTTP, invalid JSON, oversized and unsafe responses fail open', async () => {
  const get = vi
    .fn()
    .mockRejectedValueOnce(new Error('offline'))
    .mockResolvedValueOnce(Response.json(feed, { status: 503 }))
    .mockResolvedValueOnce(new Response('{'))
    .mockResolvedValueOnce(
      new Response(' '.repeat(131073) + JSON.stringify(feed))
    )
    .mockResolvedValueOnce(Response.json({ ...feed, schemaVersion: 2 }))
    .mockResolvedValueOnce(
      new Response(
        JSON.stringify(feed).replace(
          'https://example.org/status',
          'javascript:alert(1)'
        )
      )
    );
  vi.stubGlobal('fetch', get);
  expect(
    await Promise.all(Array.from({ length: 6 }, () => loadAnnouncements()))
  ).toEqual(Array(6).fill(null));
});
test('bounded notices match only the targeted download and time', () => {
  const scoped = {
    ...feed,
    notices: [
      {
        ...feed.notices[0],
        maxAppVersion: '3.9.2',
        expiresAt: '2027-01-02T16:00:00Z'
      }
    ]
  };
  const now = Date.parse('2027-01-02T15:58:00Z');
  expect(
    visibleNotices(scoped, { windows: '3.8.1', macos: '3.10.2' }, now)
  ).toEqual([]);
  expect(visibleNotices(scoped, { macos: '3.9.2' }, now)).toEqual(
    scoped.notices
  );
  expect(visibleNotices(scoped, { macos: '3.9.2' }, now + 120000)).toEqual([]);
});
function render(data: AnnouncementsFeed | null, locale: 'en' | 'zh') {
  const client = new QueryClient();
  client.setQueryData(['announcements'], data);
  client.setQueryData(['latest-installer'], {
    downloads: {
      windows: {
        version: '4.12.3',
        downloadUrl: 'https://example.org/download.exe'
      },
      mac: null
    }
  });
  const location = { ...createSpaLocation().current(), locale };
  const root = document.createElement('div');
  root.innerHTML = renderToStaticMarkup(
    createElement(
      QueryClientProvider,
      { client },
      createElement(DownloadPage, { location })
    )
  );
  client.clear();
  return root;
}
test('active notices precede downloads, then localized release groups and platform tags', () => {
  const root = render(feed, 'en');
  const alert = root.querySelector('[role=alert]');
  expect(alert?.textContent).toContain('Maintenance');
  expect(alert?.textContent).toContain('请稍后重试');
  expect(alert?.querySelector('button')).toBeNull();
  expect(alert?.querySelector('a')?.href).toBe('https://example.org/status');
  const text = root.textContent;
  expect(text.indexOf('Maintenance')).toBeLessThan(text.indexOf('Windows'));
  expect(text.indexOf('Windows')).toBeLessThan(text.indexOf('Release Notes'));
  expect(text).toMatch(
    /Release Notes.*4\.12\.3.*2027-01-02.*macOS.*Android.*Highlights.*Added.*Map.*Fixed.*Android.*Audio.*Improved.*Speed/
  );
  expect(render(feed, 'zh').textContent).toMatch(
    /更新公告.*版本亮点.*新增.*新地图.*修复.*音效.*改进.*速度/
  );
});
test('a missing feed leaves the download link available', () => {
  const root = render(null, 'en');
  expect(
    root.querySelector('a[href="https://example.org/download.exe"]')
  ).not.toBeNull();
  expect(root.textContent).not.toContain('Release Notes');
});
