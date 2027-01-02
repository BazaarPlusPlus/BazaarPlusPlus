import fs from 'node:fs';
import path from 'node:path';
import {
  decodeAnnouncements,
  groups,
  inWindow,
  matchesVersion,
  type AnnouncementsFeed,
  type Release,
  type Platform
} from '../governance/announcements.ts';
import { purgeCdnUrls, type PurgeCallback } from './storage/cf-purge.ts';
import {
  putReplaceable,
  RELEASE_BUCKET,
  r2StoreFromEnvironment,
  type ObjectStore
} from './storage/r2-store.ts';
import { RELEASE_BASE_URL } from './downloads.ts';
export * from '../governance/announcements.ts';

const source = path.join(import.meta.dirname, 'announcements.json');
export function readAnnouncementsFile(filePath = source) {
  return decodeAnnouncements(fs.readFileSync(filePath));
}
export function filterActiveNotices(
  feed: AnnouncementsFeed,
  {
    platform,
    appVersion,
    now = new Date(),
    dismissedIds = []
  }: {
    platform: Platform;
    appVersion: string;
    now?: Date | number;
    dismissedIds?: Iterable<string>;
  }
) {
  const dismissed = new Set(dismissedIds);
  return feed.notices.filter(
    (n) =>
      n.platforms.includes(platform) &&
      inWindow(n, Number(now)) &&
      matchesVersion(n, appVersion) &&
      !(n.dismissible && dismissed.has(n.id))
  );
}
export function filterReleasesForPlatform(
  feed: AnnouncementsFeed,
  platform: Platform
): Release[] {
  return feed.releases
    .filter((r) => r.platforms.includes(platform))
    .flatMap((r) => {
      const sections: Release['sections'] = {};
      for (const group of groups) {
        const items = r.sections[group]?.filter(
          (item) => !item.platforms || item.platforms.includes(platform)
        );
        if (items?.length) sections[group] = items;
      }
      return Object.keys(sections).length ? [{ ...r, sections }] : [];
    });
}
const headings = { added: '✨ 新增', fixed: '🐛 修复', improved: '⚡ 改进' };
function prefix(targets?: Platform[] | null) {
  const names = new Set(
    targets?.map((p) =>
      p === 'android' ? '安卓' : p === 'ios' ? 'iOS' : '桌面'
    )
  );
  return names.size === 1 ? [...names][0] + '：' : '';
}
export function renderQqReleaseMarkdown(
  release: Release,
  {
    androidVersion,
    date = release.publishedAt
  }: { androidVersion?: string; date?: string } = {}
) {
  const suffix =
    androidVersion && androidVersion !== release.version
      ? '（安卓 ' + androidVersion + '）'
      : '';
  const lines = ['# BazaarPlusPlus ' + release.version + suffix, date];
  if (release.headline) lines.push('', '> ' + release.headline.zh);
  for (const group of groups) {
    const items = release.sections[group];
    if (items?.length)
      lines.push(
        '',
        '## ' + headings[group],
        ...items.map((item) => '- ' + prefix(item.platforms) + item.zh)
      );
  }
  lines.push(
    '',
    '## 📥 下载',
    '- 官网（Win / Mac / 安卓）：[bazaarplusplus.com/download](https://bazaarplusplus.com/download)',
    '- iOS TestFlight：[加入内测](https://testflight.apple.com/join/3bpgrYy6)（请用 Safari 打开）'
  );
  return lines.join('\n');
}
export async function publishAnnouncements({
  filePath = source,
  upload = false,
  store,
  purge,
  log = console.log
}: {
  filePath?: string;
  upload?: boolean;
  store?: Pick<ObjectStore, 'get' | 'put'>;
  purge?: PurgeCallback;
  log?: (line: string) => void;
} = {}) {
  const bytes = fs.readFileSync(filePath);
  const feed = decodeAnnouncements(bytes);
  log(
    (upload ? 'Upload' : 'Dry run') +
      ': ' +
      feed.notices.length +
      ' notices, ' +
      feed.releases.length +
      ' releases, ' +
      bytes.length +
      ' bytes'
  );
  if (!upload) return;
  // The public store resolves Cache-Control from public-latest-files.
  store ??= r2StoreFromEnvironment(process.env, {
    bucket: RELEASE_BUCKET,
    prefix: ''
  });
  await putReplaceable(
    store,
    'installer/latest/announcements.json',
    bytes,
    'application/json'
  );
  await purgeCdnUrls([RELEASE_BASE_URL + '/latest/announcements.json'], {
    purge,
    log
  });
}
