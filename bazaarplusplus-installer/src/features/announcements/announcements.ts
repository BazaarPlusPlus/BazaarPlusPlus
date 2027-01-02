export type Platform = 'windows' | 'macos' | 'android' | 'ios';
type LocalizedText = { zh: string; en: string };
type Bullet = LocalizedText & { platforms?: Platform[] };
export const sections = ['added', 'fixed', 'improved'] as const;
export type Release = {
  version: string;
  publishedAt: string;
  platforms: Platform[];
  headline: LocalizedText | null;
  sections: Record<(typeof sections)[number], Bullet[]>;
};
const priority = { urgent: 0, warn: 1, info: 2 };
type Notice = {
  id: string;
  severity: keyof typeof priority;
  platforms: Platform[];
  minAppVersion: string | null;
  maxAppVersion: string | null;
  startsAt: number | null;
  expiresAt: number | null;
  dismissible: boolean;
  title: LocalizedText;
  body: LocalizedText;
  action: { label: LocalizedText; url: string } | null;
};
export type Feed = { notices: Notice[]; releases: Release[] };
export const resolveText = (value: LocalizedText, locale: string) =>
  locale === 'en' && value.en.trim() ? value.en : value.zh;

function validVersion(value: string) {
  return /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(value);
}
function compare(a: string, b: string) {
  const right = b.split('.');
  for (const [i, part] of a.split('.').entries()) {
    const other = right[i];
    if (part.length !== other.length) return part.length - other.length;
    if (part !== other) return part < other ? -1 : 1;
  }
  return 0;
}
function requireValid(ok: unknown): asserts ok {
  if (!ok) throw new Error('Invalid announcement');
}
function object(value: unknown): Record<string, unknown> {
  requireValid(value && typeof value === 'object' && !Array.isArray(value));
  return value as Record<string, unknown>;
}
function string(value: unknown) {
  requireValid(typeof value === 'string' && value.trim());
  return value;
}
function list<T>(value: unknown, parse: (item: unknown) => T): T[] {
  requireValid(Array.isArray(value));
  return value.map(parse);
}
function platforms(value: unknown) {
  return list(value, (p) => {
    requireValid(
      p === 'windows' || p === 'macos' || p === 'android' || p === 'ios'
    );
    return p;
  });
}
function localized(value: unknown) {
  const { zh, en } = object(value);
  requireValid(en == null || typeof en === 'string');
  return { zh: string(zh), en: en ?? '' };
}
function version(value: unknown) {
  const v = string(value);
  requireValid(validVersion(v));
  return v;
}
function instant(value: unknown) {
  const s = string(value);
  const time = Date.parse(s);
  requireValid(
    /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?(?:Z|[+-]\d\d:\d\d)$/.test(s) &&
      Number.isFinite(time) &&
      new Date(s.slice(0, 10)).toISOString().startsWith(s.slice(0, 10))
  );
  return time;
}
function action(value: unknown) {
  if (value == null) return null;
  const { url, label } = object(value);
  if (
    typeof url !== 'string' ||
    !/^https:\/\/[^/\s\\]/i.test(url) ||
    /[\s\\]/.test(url) ||
    !URL.canParse(url)
  )
    return null;
  return { url, label: localized(label) };
}
function notice(value: unknown): Notice {
  const n = object(value);
  const { severity, dismissible } = n;
  requireValid(
    severity === 'info' || severity === 'warn' || severity === 'urgent'
  );
  requireValid(typeof dismissible === 'boolean');
  return {
    id: string(n.id),
    severity,
    dismissible,
    platforms: platforms(n.platforms),
    minAppVersion: n.minAppVersion == null ? null : version(n.minAppVersion),
    maxAppVersion: n.maxAppVersion == null ? null : version(n.maxAppVersion),
    startsAt: n.startsAt == null ? null : instant(n.startsAt),
    expiresAt: n.expiresAt == null ? null : instant(n.expiresAt),
    title: localized(n.title),
    body: localized(n.body),
    action: action(n.action)
  };
}
function release(value: unknown): Release {
  const r = object(value);
  const s = object(r.sections);
  const bullets = (items: unknown) =>
    list(items == null ? [] : items, (item) => {
      const p = object(item).platforms;
      return {
        ...localized(item),
        platforms: p == null ? undefined : platforms(p)
      };
    });
  const publishedAt = string(r.publishedAt);
  requireValid(
    /^\d{4}-\d\d-\d\d$/.test(publishedAt) &&
      new Date(publishedAt).toISOString().startsWith(publishedAt)
  );
  return {
    version: version(r.version),
    publishedAt,
    platforms: platforms(r.platforms),
    headline: r.headline == null ? null : localized(r.headline),
    sections: {
      added: bullets(s.added),
      fixed: bullets(s.fixed),
      improved: bullets(s.improved)
    }
  };
}
export function parseAnnouncements(json: string): Feed | null {
  try {
    const root = object(JSON.parse(json));
    requireValid(root.schemaVersion === 1);
    instant(root.updatedAt);
    return {
      notices: list(root.notices, notice),
      releases: list(root.releases, release)
    };
  } catch {
    return null;
  }
}
export function activeNotices(
  feed: Feed,
  platform: Platform,
  current: string,
  now: number,
  dismissed: ReadonlySet<string>
) {
  return feed.notices
    .filter(
      (n) =>
        n.platforms.includes(platform) &&
        !(n.dismissible && dismissed.has(n.id)) &&
        (n.startsAt === null || now >= n.startsAt) &&
        (n.expiresAt === null || now < n.expiresAt) &&
        (!n.minAppVersion ||
          (validVersion(current) && compare(current, n.minAppVersion) >= 0)) &&
        (!n.maxAppVersion ||
          (validVersion(current) && compare(current, n.maxAppVersion) <= 0))
    )
    .sort((a, b) => priority[a.severity] - priority[b.severity]);
}
export function releasesFor(feed: Feed, platform: Platform) {
  const filter = (items: Bullet[]) =>
    items.filter((b) => !b.platforms || b.platforms.includes(platform));
  return feed.releases
    .filter((r) => r.platforms.includes(platform))
    .map((r) => ({
      version: r.version,
      publishedAt: r.publishedAt,
      platforms: r.platforms,
      headline: r.headline,
      sections: {
        added: filter(r.sections.added),
        fixed: filter(r.sections.fixed),
        improved: filter(r.sections.improved)
      }
    }))
    .sort((a, b) => compare(b.version, a.version));
}
export function resolveWhatsNewRelease(
  releases: Release[],
  current: string,
  seen: string | null
) {
  if (!validVersion(current)) return null;
  const latest = releases.find((r) => compare(r.version, current) <= 0);
  if (!latest) return null;
  if (!seen || !validVersion(seen))
    return { release: latest, prompt: latest.version === current };
  return compare(latest.version, seen) > 0
    ? { release: latest, prompt: true }
    : null;
}

export function readStored(key: string) {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}
export function persist(key: string, value: string) {
  try {
    localStorage.setItem(key, value);
  } catch {
    /* Storage can be disabled. */
  }
}
export async function fetchAnnouncements(): Promise<Feed | null> {
  const key = 'announcements-cache';
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 5000);
  try {
    const response = await fetch(
      'https://cdn.bazaarplusplus.com/installer/latest/announcements.json',
      { signal: controller.signal }
    );
    if (response.ok) {
      const json = await response.text();
      const feed = parseAnnouncements(json);
      if (feed) {
        persist(key, json);
        return feed;
      }
    }
  } catch {
    /* Offline or timed out. */
  } finally {
    clearTimeout(timer);
  }
  return parseAnnouncements(readStored(key) ?? '');
}
