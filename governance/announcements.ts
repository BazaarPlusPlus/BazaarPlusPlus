// Browser-safe v1 wire contract shared by the publisher and download page.
export const MAX_FEED_BYTES = 128 * 1024;
const platforms = ['windows', 'macos', 'android', 'ios'] as const;
export const groups = ['added', 'fixed', 'improved'] as const;
export type Platform = (typeof platforms)[number];
export type LocalizedText = { zh: string; en?: string };
export interface Notice {
  id: string;
  severity: 'info' | 'warn' | 'urgent';
  platforms: Platform[];
  minAppVersion?: string | null;
  maxAppVersion?: string | null;
  startsAt?: string | null;
  expiresAt?: string | null;
  dismissible: boolean;
  title: LocalizedText;
  body: LocalizedText;
  action?: { label: LocalizedText; url: string } | null;
}
export interface Release {
  version: string;
  publishedAt: string;
  platforms: Platform[];
  headline?: LocalizedText | null;
  sections: Partial<
    Record<
      (typeof groups)[number],
      (LocalizedText & { platforms?: Platform[] | null })[]
    >
  >;
}
export interface AnnouncementsFeed {
  schemaVersion: 1;
  updatedAt: string;
  notices: Notice[];
  releases: Release[];
}

function check(ok: unknown, field: string): asserts ok {
  if (!ok) throw new Error('Invalid announcements field: ' + field);
}
function object(
  value: unknown,
  keys: string[],
  field: string
): asserts value is Record<string, unknown> {
  check(
    value &&
      typeof value === 'object' &&
      !Array.isArray(value) &&
      Object.keys(value).every((k) => keys.includes(k)),
    field
  );
}
function localized(value: unknown, field: string, bullet = false) {
  object(value, bullet ? ['zh', 'en', 'platforms'] : ['zh', 'en'], field);
  check(
    typeof value.zh === 'string' &&
      value.zh.trim() &&
      value.zh === value.zh.trim(),
    field + '.zh'
  );
  check(value.en === undefined || typeof value.en === 'string', field + '.en');
}
function targets(
  value: unknown,
  field: string,
  allowed: readonly string[] = platforms
): asserts value is Platform[] {
  check(
    Array.isArray(value) &&
      value.length &&
      new Set(value).size === value.length &&
      value.every((p) => allowed.includes(p)),
    field + '.platforms'
  );
}
export function isVersion(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    /^(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)$/.test(value)
  );
}
function version(value: unknown): asserts value is string {
  check(isVersion(value), 'version');
}
export function compareSemver(a: string, b: string) {
  version(a);
  version(b);
  const parts = b.split('.');
  for (const [i, part] of a.split('.').entries()) {
    const other = parts[i];
    if (part !== other)
      return part.length === other.length
        ? part < other
          ? -1
          : 1
        : Math.sign(part.length - other.length);
  }
  return 0;
}
function validDay(day: string) {
  return (
    /^\d{4}-\d{2}-\d{2}$/.test(day) &&
    Number.isFinite(Date.parse(day)) &&
    new Date(day).toISOString().slice(0, 10) === day
  );
}
function timestamp(value: unknown, field: string): asserts value is string {
  check(
    typeof value === 'string' &&
      validDay(value.slice(0, 10)) &&
      /^.{10}T(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d(?:\.\d+)?(?:Z|[+-]\d\d:\d\d)$/.test(
        value
      ) &&
      Number.isFinite(Date.parse(value)),
    field
  );
}
function validateNotice(n: unknown, ids: Set<string>) {
  object(
    n,
    [
      'id',
      'severity',
      'platforms',
      'minAppVersion',
      'maxAppVersion',
      'startsAt',
      'expiresAt',
      'dismissible',
      'title',
      'body',
      'action'
    ],
    'notice'
  );
  check(
    typeof n.id === 'string' &&
      /^[a-z0-9][a-z0-9._-]{1,63}$/.test(n.id) &&
      !ids.has(n.id),
    'id'
  );
  ids.add(n.id);
  check(
    n.severity === 'info' || n.severity === 'warn' || n.severity === 'urgent',
    'severity'
  );
  targets(n.platforms, n.id);
  check(typeof n.dismissible === 'boolean', 'dismissible');
  localized(n.title, 'title');
  localized(n.body, 'body');
  if (n.minAppVersion != null) version(n.minAppVersion);
  if (n.maxAppVersion != null) version(n.maxAppVersion);
  if (n.minAppVersion && n.maxAppVersion)
    check(
      compareSemver(n.minAppVersion, n.maxAppVersion) <= 0,
      'version range'
    );
  if (n.startsAt != null) timestamp(n.startsAt, 'startsAt');
  if (n.expiresAt != null) timestamp(n.expiresAt, 'expiresAt');
  if (n.startsAt && n.expiresAt)
    check(Date.parse(n.startsAt) < Date.parse(n.expiresAt), 'time range');
  if (n.action != null) {
    object(n.action, ['label', 'url'], 'action');
    localized(n.action.label, 'label');
    const url = n.action.url;
    check(
      typeof url === 'string' &&
        /^https:\/\/[^/\s]/i.test(url) &&
        !/[\s\\]/.test(url) &&
        URL.canParse(url),
      'action.url'
    );
  }
}
function validateRelease(r: unknown, previous?: string) {
  object(
    r,
    ['version', 'publishedAt', 'platforms', 'headline', 'sections'],
    'release'
  );
  version(r.version);
  if (previous) check(compareSemver(previous, r.version) > 0, 'release order');
  check(
    typeof r.publishedAt === 'string' && validDay(r.publishedAt),
    'publishedAt'
  );
  targets(r.platforms, r.version);
  if (r.headline != null) localized(r.headline, 'headline');
  object(r.sections, [...groups], 'sections');
  let count = 0;
  for (const [group, items] of Object.entries(r.sections)) {
    check(Array.isArray(items), group);
    for (const item of items) {
      localized(item, group, true);
      if (item.platforms != null) targets(item.platforms, group, r.platforms);
      count++;
    }
  }
  check(count, 'sections');
  return r.version;
}
export function parseAnnouncements(raw: unknown): AnnouncementsFeed {
  object(raw, ['schemaVersion', 'updatedAt', 'notices', 'releases'], 'feed');
  check(
    new TextEncoder().encode(JSON.stringify(raw)).length <= MAX_FEED_BYTES,
    'size'
  );
  check(raw.schemaVersion === 1, 'schemaVersion');
  timestamp(raw.updatedAt, 'updatedAt');
  check(/(?:Z|\+00:00)$/.test(raw.updatedAt), 'updatedAt UTC');
  check(Array.isArray(raw.notices), 'notices');
  const ids = new Set<string>();
  for (const n of raw.notices) validateNotice(n, ids);
  check(Array.isArray(raw.releases), 'releases');
  let previous: string | undefined;
  for (const release of raw.releases)
    previous = validateRelease(release, previous);
  return raw as unknown as AnnouncementsFeed;
}
export function decodeAnnouncements(bytes: Uint8Array) {
  check(bytes.length <= MAX_FEED_BYTES, 'size');
  return parseAnnouncements(
    JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes))
  );
}
export function resolveLocalizedText(text: LocalizedText, locale: string) {
  return locale.startsWith('en') && text.en?.trim() ? text.en : text.zh;
}
export function inWindow(n: Notice, now: number) {
  return (
    (!n.startsAt || now >= Date.parse(n.startsAt)) &&
    (!n.expiresAt || now < Date.parse(n.expiresAt))
  );
}
export function matchesVersion(n: Notice, appVersion?: string) {
  return (
    (!n.minAppVersion ||
      (!!appVersion && compareSemver(appVersion, n.minAppVersion) >= 0)) &&
    (!n.maxAppVersion ||
      (!!appVersion && compareSemver(appVersion, n.maxAppVersion) <= 0))
  );
}
