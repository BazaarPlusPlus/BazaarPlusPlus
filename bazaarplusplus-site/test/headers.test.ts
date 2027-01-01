// @vitest-environment node

import { readFileSync } from 'node:fs';
import { expect, test } from 'vite-plus/test';

type Rule = { detach: string[]; set: Headers };

// Only literal paths and trailing splats are used here. Reject other syntax
// so a new pattern can't silently skip the contract checks.
function parseHeaders(source: string) {
  const rules = new Map<string, Rule>();
  let rule: Rule | undefined;
  for (const raw of source.split('\n')) {
    const line = raw.trim();
    if (!line || line.startsWith('#')) continue;
    if (/^\/[\w./-]*\*?$/.test(raw.trimEnd())) {
      rule = rules.get(line) ?? { detach: [], set: new Headers() };
      rules.set(line, rule);
      continue;
    }
    if (!rule || !/^\s/.test(raw)) throw new Error(`Invalid rule: ${raw}`);
    if (line.startsWith('!')) {
      if (!/^! [\w-]+$/.test(line)) throw new Error(`Invalid detach: ${raw}`);
      rule.detach.push(line.slice(2));
      continue;
    }
    const pair = /^([\w-]+):\s*(.+)$/.exec(line);
    if (!pair) throw new Error(`Invalid header: ${raw}`);
    rule.set.append(pair[1], pair[2]);
  }

  // Cloudflare orders patterns by UTF-8 bytes (ASCII here), applying all
  // detachments before assignments within each distinct pattern.
  const patterns = [...rules.keys()].sort();
  return (path: string) => {
    const headers = new Headers();
    for (const pattern of patterns) {
      const matches = pattern.endsWith('*')
        ? path.startsWith(pattern.slice(0, -1))
        : path === pattern;
      if (!matches) continue;
      const { detach, set } = rules.get(pattern)!;
      for (const name of detach) headers.delete(name);
      for (const [name, value] of set) headers.append(name, value);
    }
    return headers;
  };
}

test.each(['!Cache-Control', '!  Cache-Control', '!\tCache-Control'])(
  'rejects malformed detach %s',
  (line) => {
    expect(() => parseHeaders(`/*\n  ${line}`)).toThrow('Invalid detach');
  }
);

test('matching rules merge in pattern order until a header is detached', () => {
  const headersFor = parseHeaders(`/files/*
  X-Example: second
  Cache-Control: public
/*
  X-Example: first
  Cache-Control: private
/files/*
  ! Cache-Control`);
  const headers = headersFor('/files/item');
  expect(headers.get('X-Example')).toBe('first, second');
  expect(headers.get('Cache-Control')).toBe('public');
});

const headersFor = parseHeaders(
  readFileSync(new URL('../public/_headers', import.meta.url), 'utf8')
);
const turnstile = 'https://challenges.cloudflare.com';
const cdn = 'https://cdn.bazaarplusplus.com';

test.each([
  ['/', 'no-cache'],
  ['/index.html', 'no-cache'],
  ['/records', 'no-cache'],
  ['/reviews/share-token', 'no-cache'],
  ['/assets/index-abc123.js', 'public, max-age=31536000, immutable'],
  ['/review-icons/badges/test.webp', 'public, max-age=86400']
])('%s inherits security headers and a single cache policy', (path, cache) => {
  const headers = headersFor(path);
  expect(headers.get('Cache-Control')).toBe(cache);
  expect(headers.get('X-Frame-Options')).toBe('DENY');
  expect(headers.get('X-Content-Type-Options')).toBe('nosniff');
  expect(headers.get('Referrer-Policy')).toBe(
    'strict-origin-when-cross-origin'
  );
  expect(headers.get('Permissions-Policy')).toBe(
    'camera=(), microphone=(), geolocation=(), payment=(), usb=()'
  );
  expect(headers.get('Strict-Transport-Security')).toBe('max-age=31536000');
  expect(headers.has('X-Robots-Tag')).toBe(false);

  const directives = new Map<string, Set<string>>();
  for (const part of (headers.get('Content-Security-Policy') ?? '').split(
    ';'
  )) {
    if (!part.trim()) continue;
    const [name, ...sources] = part.trim().split(/\s+/);
    expect(directives.has(name), `Duplicate CSP directive: ${name}`).toBe(
      false
    );
    directives.set(name, new Set(sources));
  }
  expect(Object.fromEntries(directives)).toEqual({
    'default-src': new Set(["'self'"]),
    'script-src': new Set(["'self'", turnstile]),
    'style-src': new Set(["'self'", "'unsafe-inline'"]),
    'img-src': new Set(["'self'", cdn, 'data:', 'blob:']),
    'font-src': new Set(["'self'", 'data:']),
    'connect-src': new Set(["'self'", cdn, turnstile]),
    'frame-src': new Set([turnstile]),
    'frame-ancestors': new Set(["'none'"]),
    'object-src': new Set(["'none'"]),
    'base-uri': new Set(["'self'"]),
    'form-action': new Set(["'self'"])
  });
});
