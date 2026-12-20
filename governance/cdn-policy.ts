import fs from 'node:fs';

export type CdnTier = 'T1' | 'T2' | 'T3a' | 'T3b' | 'T4' | 'T5';

export interface CdnPolicy {
  id: string;
  bucket: string;
  pattern: string;
  tier: CdnTier;
  accessModel: string;
  producers: string[];
  consumers: string[];
  cacheControl: string;
  edgeRule: string;
  purgePolicy: string;
  retention: string;
  owner: string;
  budgetGuardrails: Record<string, string>;
}

interface CdnRegistry {
  entries: CdnPolicy[];
}

const registry = JSON.parse(
  fs.readFileSync(new URL('./cdn.json', import.meta.url), 'utf8')
) as CdnRegistry;

function patternToRegExp(pattern: string): RegExp {
  let expression = '';
  for (let index = 0; index < pattern.length; index++) {
    const char = pattern[index];
    if (char === '*') {
      if (pattern[index + 1] === '*') {
        if (pattern[index + 2] === '/') {
          expression += '(?:.*/)?';
          index += 2;
        } else {
          expression += '.*';
          index++;
        }
      } else expression += '[^/]*';
      continue;
    }
    if (char === '<') {
      const end = pattern.indexOf('>', index);
      if (end !== -1) {
        const token = pattern.slice(index + 1, end);
        expression +=
          token === '20hex'
            ? '[0-9a-f]{20}'
            : token === 'semver'
              ? '(?:0|[1-9][0-9]*)\\.(?:0|[1-9][0-9]*)\\.(?:0|[1-9][0-9]*)'
              : '[^/]+';
        index = end;
        continue;
      }
    }
    if (char === '{') {
      const end = pattern.indexOf('}', index);
      if (end !== -1) {
        const alternatives = pattern
          .slice(index + 1, end)
          .split(',')
          .map((part) => patternToRegExp(part).source.slice(1, -1))
          .join('|');
        expression += `(?:${alternatives})`;
        index = end;
        continue;
      }
    }
    expression += char.replace(/[\\^$.[\]|()+?]/g, '\\$&');
  }
  return new RegExp(`^${expression}$`);
}

const compiledPolicies = registry.entries.map((entry) => ({
  entry,
  matcher: patternToRegExp(entry.pattern)
}));

export function resolveCdnPolicy(
  bucket: string,
  key: string
): CdnPolicy | undefined {
  if (
    !bucket ||
    !key ||
    key.startsWith('/') ||
    key.split('/').some((part) => !part || part === '.' || part === '..')
  )
    return undefined;
  return compiledPolicies.find(
    ({ entry, matcher }) => entry.bucket === bucket && matcher.test(key)
  )?.entry;
}

export function registeredCdnPolicies(): readonly CdnPolicy[] {
  return registry.entries;
}
