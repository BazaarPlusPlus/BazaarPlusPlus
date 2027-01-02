import { useMemo, useEffect, useRef, useState, type ReactNode } from 'react';
import { hasTauriRuntime } from '../../api/runtime';
import { isWindowsPlatform } from '../shared/platform';
import { useAppBootstrap } from '../about/AppBootstrapProvider';
import { AnnouncementsContext } from './useAnnouncements';
import {
  activeNotices,
  fetchAnnouncements,
  persist,
  readStored,
  releasesFor,
  resolveWhatsNewRelease,
  type Feed
} from './announcements';

const dismissedKey = 'dismissedNoticeIds';
const seenKey = 'lastSeenReleaseVersion';

function readDismissed(): Set<string> {
  try {
    const ids: unknown = JSON.parse(readStored(dismissedKey) ?? '[]');
    if (Array.isArray(ids))
      return new Set(ids.filter((id) => typeof id === 'string'));
  } catch {
    /* Ignore damaged preferences. */
  }
  return new Set();
}

export function AnnouncementsProvider({
  children,
  initialFeed
}: {
  children: ReactNode;
  initialFeed?: Feed;
}) {
  const { resource } = useAppBootstrap();
  const [feed, setFeed] = useState(initialFeed);
  const [dismissed, setDismissed] = useState(readDismissed);
  const [seen, setSeen] = useState(() => readStored(seenKey));
  const [now, setNow] = useState(Date.now);
  const request = useRef<Promise<Feed | null> | null>(null);
  useEffect(() => {
    if (initialFeed || import.meta.env.MODE === 'test' || !hasTauriRuntime())
      return;
    request.current ??= fetchAnnouncements();
    void request.current.then((result) => {
      if (result) {
        setNow(Date.now());
        setFeed(result);
      }
    });
  }, [initialFeed]);
  useEffect(() => {
    if (!feed?.notices.length) return;
    const timer = setInterval(() => setNow(Date.now()), 30000);
    return () => clearInterval(timer);
  }, [feed]);

  const platform = isWindowsPlatform() ? 'windows' : 'macos';
  const current =
    resource.phase === 'authoritative' ? resource.data.app_version : '';
  const releases = useMemo(
    () => (feed ? releasesFor(feed, platform) : []),
    [feed, platform]
  );

  const result = resolveWhatsNewRelease(releases, current, seen);
  const seed = result && !result.prompt ? result.release.version : null;
  useEffect(() => {
    if (seed) persist(seenKey, seed);
  }, [seed]);

  const whatsNew =
    result?.prompt && hasTauriRuntime() && import.meta.env.MODE !== 'test'
      ? result.release
      : null;
  const value = useMemo(() => {
    const notices = feed
      ? activeNotices(feed, platform, current, now, dismissed)
      : [];
    function dismiss(id: string) {
      const next = new Set(dismissed).add(id);
      setDismissed(next);
      persist(dismissedKey, JSON.stringify([...next]));
    }
    function close() {
      if (!whatsNew) return;
      setSeen(whatsNew.version);
      persist(seenKey, whatsNew.version);
    }
    return { notices, releases, dismiss, close, whatsNew };
  }, [feed, platform, current, now, dismissed, releases, whatsNew]);
  return (
    <AnnouncementsContext.Provider value={value}>
      {children}
    </AnnouncementsContext.Provider>
  );
}
