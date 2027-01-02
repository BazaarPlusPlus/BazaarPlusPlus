// @vitest-environment jsdom
import { afterEach, expect, it, vi } from 'vite-plus/test';
import {
  activeNotices,
  fetchAnnouncements,
  parseAnnouncements,
  releasesFor,
  resolveText,
  resolveWhatsNewRelease
} from './announcements';

const stamp = '2027-01-02T15:00:00Z';
const now = Date.parse(stamp);
const title = { zh: '维护', en: 'Maintenance' };
const notice = {
  id: 'a',
  severity: 'info',
  platforms: ['windows', 'android'],
  title,
  body: { zh: '稍后', en: 'Later' },
  dismissible: true
};
const release = {
  version: '6.10.2',
  publishedAt: '2027-01-02',
  platforms: ['windows', 'macos'],
  headline: title,
  sections: {
    added: [title, { ...title, platforms: ['macos'] }],
    fixed: [{ ...title, platforms: ['windows'] }],
    improved: [{ ...title, platforms: ['ios'] }]
  }
};
const raw = {
  schemaVersion: 1,
  updatedAt: stamp,
  notices: [notice],
  releases: [release]
};
function parse(changes: object = {}) {
  const feed = parseAnnouncements(JSON.stringify({ ...raw, ...changes }));
  if (!feed) throw new Error('expected valid feed');
  return feed;
}
afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
  localStorage.clear();
});
it('rejects broken documents and wrong types without coercion', () => {
  expect(parseAnnouncements('{')).toBeNull();
  for (const changes of [
    { schemaVersion: 2 },
    { schemaVersion: '1' },
    { updatedAt: 'yesterday' },
    { notices: {} },
    { releases: [{ ...release, version: '6.9' }] },
    ...[
      { severity: 'error' },
      { dismissible: 'true' },
      { platforms: ['other'] },
      { title: { zh: 3, en: 'x' } },
      { title: { zh: '维护', en: 123 } },
      { startsAt: 'never' },
      { maxAppVersion: '06.1.2' }
    ].map((fields) => ({ notices: [{ ...notice, ...fields }] }))
  ]) {
    expect(
      parseAnnouncements(JSON.stringify({ ...raw, ...changes }))
    ).toBeNull();
  }
});
const action = (url: string) =>
  parse({ notices: [{ ...notice, action: { label: title, url } }] }).notices[0]
    ?.action;
it('keeps the notice but drops unsafe actions', () => {
  for (const url of [
    'http://example.org',
    'javascript:alert(1)',
    '//host',
    'https:/broken',
    'https:///bad',
    'file:///tmp/x'
  ])
    expect(action(url)).toBeNull();
  expect(action('https://example.org/news')?.url).toBe(
    'https://example.org/news'
  );
});
it('uses English only when requested and nonblank', () => {
  expect(resolveText(title, 'zh')).toBe('维护');
  expect(resolveText(title, 'en')).toBe('Maintenance');
  expect(resolveText({ ...title, en: '  ' }, 'en')).toBe('维护');
});
it('orders stably, respects platform and ignores dismissal of mandatory notices', () => {
  const feed = parse({
    notices: [
      notice,
      { ...notice, id: 'b', severity: 'warn' },
      { ...notice, id: 'c', severity: 'urgent', dismissible: false },
      { ...notice, id: 'd', severity: 'warn' },
      { ...notice, id: 'e', platforms: ['macos'] },
      { ...notice, id: 'f' }
    ]
  });
  expect(
    activeNotices(feed, 'windows', 'dev', now, new Set(['a', 'c'])).map(
      (n) => n.id
    )
  ).toEqual(['c', 'b', 'd', 'f']);
  expect(
    activeNotices(feed, 'macos', 'dev', now, new Set()).map((n) => n.id)
  ).toEqual(['e']);
});
it('uses inclusive numeric version bounds and half-open time windows', () => {
  const feed = parse({
    notices: [
      {
        ...notice,
        minAppVersion: '6.9.8',
        maxAppVersion: '6.10.2',
        startsAt: stamp,
        expiresAt: '2027-01-02T15:00:01Z'
      }
    ]
  });
  const count = (v: string, offset = 0) =>
    activeNotices(feed, 'windows', v, now + offset, new Set()).length;
  for (const v of [
    '6.9.7',
    '6.10.3',
    '7.0.0',
    '6.9',
    '6.09.9',
    '6.10.1-dev',
    ''
  ])
    expect(count(v)).toBe(0);
  expect(count('6.9.8')).toBe(1);
  expect(count('6.10.2', 999)).toBe(1);
  expect(count('6.10.1', -1)).toBe(0);
  expect(count('6.10.1', 1000)).toBe(0);
});
it('filters each section and selects the highest eligible version for first run and upgrades', () => {
  const feed = parse({
    releases: [
      { ...release, version: '6.9.9' },
      { ...release, platforms: ['ios'], version: '6.10.3' },
      { ...release, version: '7.0.0' },
      release
    ]
  });
  const history = releasesFor(feed, 'windows');
  expect(history.map((r) => r.version)).toEqual(['7.0.0', '6.10.2', '6.9.9']);
  expect(history[0]?.sections).toMatchObject({
    added: [title],
    fixed: [title],
    improved: []
  });
  expect(releasesFor(feed, 'macos')[0]?.sections.added).toHaveLength(2);
  const resolve = (v: string, seen: string | null = null) =>
    resolveWhatsNewRelease(history, v, seen);
  expect(resolve('6.10.2')).toMatchObject({
    release: { version: '6.10.2' },
    prompt: true
  });
  expect(resolve('6.10.5')).toMatchObject({
    release: { version: '6.10.2' },
    prompt: false
  });
  expect(resolve('6.10.5', '6.9.9')?.prompt).toBe(true);
  for (const seen of ['6.10.2', '7.0.0'])
    expect(resolve('6.10.5', seen)).toBeNull();
  expect(resolve('dev')).toBeNull();
  expect(resolve('6.9.8')).toBeNull();
});
it('caches only validated responses and times out after five seconds', async () => {
  const fetcher = vi
    .fn()
    .mockRejectedValueOnce(new Error('offline'))
    .mockResolvedValueOnce(Response.json(raw))
    .mockResolvedValueOnce(new Response('error', { status: 503 }))
    .mockResolvedValueOnce(Response.json({ schemaVersion: 2 }))
    .mockResolvedValueOnce(new Response('{'));
  vi.stubGlobal('fetch', fetcher);
  expect(await fetchAnnouncements()).toBeNull();
  for (let i = 0; i < 4; i++)
    expect(await fetchAnnouncements()).toEqual(parse());
  vi.useFakeTimers();
  fetcher.mockImplementationOnce(
    (_url: string, { signal }: RequestInit) =>
      new Promise((_, reject) =>
        signal?.addEventListener('abort', () => reject(new Error('timeout')))
      )
  );
  const pending = fetchAnnouncements();
  await vi.advanceTimersByTimeAsync(5000);
  expect(await pending).toEqual(parse());
});

it('falls back to Chinese for missing and null English text', () => {
  const feed = parse({
    notices: [
      { ...notice, title: { zh: '维护' }, body: { zh: '稍后', en: null } }
    ],
    releases: [
      {
        ...release,
        headline: { zh: '改进' },
        sections: { added: [{ zh: '登录' }] }
      }
    ]
  });
  expect(resolveText(feed.notices[0].title, 'en')).toBe('维护');
  expect(resolveText(feed.notices[0].body, 'en')).toBe('稍后');
  expect(resolveText(feed.releases[0].headline!, 'en')).toBe('改进');
  expect(resolveText(feed.releases[0].sections.added[0], 'en')).toBe('登录');
});

it.each([undefined, null])(
  'keeps shared bullets with headline %s',
  (headline) => {
    const feed = parse({
      releases: [
        {
          ...release,
          headline,
          sections: { added: [{ ...title, platforms: null }], fixed: null }
        }
      ]
    });
    const [entry] = releasesFor(feed, 'windows');
    expect(entry.headline).toBeNull();
    expect(entry.sections.added).toEqual([title]);
    expect(entry.sections.fixed).toEqual([]);
  }
);

it('respects timestamp offsets across midnight', () => {
  const feed = parse({
    updatedAt: '2027-01-02T22:15:00+08:00',
    notices: [
      {
        ...notice,
        startsAt: '2027-01-02T23:00:00+08:00',
        expiresAt: '2027-01-03T01:30:00+08:00'
      }
    ]
  });
  expect(feed.notices[0].startsAt).toBe(now);
  expect(feed.notices[0].expiresAt).toBe(Date.parse('2027-01-02T17:30:00Z'));
});
