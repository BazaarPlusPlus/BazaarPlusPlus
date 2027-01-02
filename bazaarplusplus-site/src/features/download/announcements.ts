import {
  decodeAnnouncements,
  inWindow,
  isVersion,
  matchesVersion,
  MAX_FEED_BYTES,
  type AnnouncementsFeed,
  type Platform
} from '../../../../governance/announcements';
export {
  groups,
  resolveLocalizedText,
  type AnnouncementsFeed
} from '../../../../governance/announcements';

export function parseAnnouncements(
  bytes: Uint8Array
): AnnouncementsFeed | null {
  try {
    return decodeAnnouncements(bytes);
  } catch {
    return null;
  }
}
export async function loadAnnouncements(
  signal?: AbortSignal
): Promise<AnnouncementsFeed | null> {
  try {
    const response = await fetch(
      'https://cdn.bazaarplusplus.com/installer/latest/announcements.json',
      { signal }
    );
    if (
      !response.ok ||
      Number(response.headers.get('content-length')) > MAX_FEED_BYTES
    )
      return null;
    return parseAnnouncements(new Uint8Array(await response.arrayBuffer()));
  } catch {
    return null;
  }
}

// The site has no installed app. Match bounded notices to the offered downloads.
export function visibleNotices(
  feed: AnnouncementsFeed,
  versions: Partial<Record<Platform, string | undefined>>,
  now: number
) {
  return feed.notices.filter(
    (n) =>
      inWindow(n, now) &&
      n.platforms.some((platform) => {
        const version = versions[platform];
        return matchesVersion(n, isVersion(version) ? version : undefined);
      })
  );
}
