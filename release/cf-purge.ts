export const CDN_ORIGIN = 'https://cdn.bazaarplusplus.com/';
const CLOUDFLARE_API = 'https://api.cloudflare.com/client/v4';
const T3_PATH =
  /^(?:installer\/latest\.json|installer\/latest\/(?:mod\/)?[^/]+\.json|mod-data\/[^/]+(?:\/[^/]+)*\.json)$/;

export type PurgeCallback = (urls: string[]) => Promise<void>;
export interface PurgeOptions {
  zoneId?: string;
  token?: string;
  purge?: PurgeCallback;
  fetchImpl?: (url: string, init?: RequestInit) => Promise<Response>;
  log?: (line: string) => void;
}

function normalizedUrls(urls: readonly string[]): string[] {
  return [...new Set(urls)].filter((url) => {
    try {
      const parsed = new URL(url, CDN_ORIGIN);
      return (
        parsed.origin === new URL(CDN_ORIGIN).origin &&
        T3_PATH.test(parsed.pathname.slice(1))
      );
    } catch {
      return false;
    }
  });
}

export async function purgeCdnUrls(
  urls: readonly string[],
  options: PurgeOptions = {}
): Promise<boolean> {
  const log = options.log ?? console.warn;
  const files = normalizedUrls(urls);
  if (!files.length) return false;
  const normalized = files.map((url) => new URL(url, CDN_ORIGIN).toString());
  if (options.purge) {
    try {
      await options.purge(normalized);
      return true;
    } catch (error) {
      log(
        `WARNING: CDN purge callback failed, continuing: ${error instanceof Error ? error.message : String(error)}`
      );
      return false;
    }
  }
  const zoneId = options.zoneId ?? process.env.CLOUDFLARE_ZONE_ID;
  const token = options.token ?? process.env.CLOUDFLARE_API_TOKEN;
  if (!zoneId || !token) {
    log(
      'WARNING: CDN purge skipped because CLOUDFLARE_ZONE_ID and CLOUDFLARE_API_TOKEN are not both set'
    );
    return false;
  }
  try {
    const response = await (options.fetchImpl ?? fetch)(
      `${CLOUDFLARE_API}/zones/${zoneId}/purge_cache`,
      {
        method: 'POST',
        headers: {
          authorization: `Bearer ${token}`,
          'content-type': 'application/json'
        },
        body: JSON.stringify({ files: normalized })
      }
    );
    if (!response.ok) {
      log(
        `WARNING: CDN purge returned HTTP ${response.status}, continuing without failing the release`
      );
      return false;
    }
    log(
      `Purged ${normalized.length} mutable CDN URL${normalized.length === 1 ? '' : 's'}`
    );
    return true;
  } catch (error) {
    log(
      `WARNING: CDN purge failed, continuing without failing the release: ${error instanceof Error ? error.message : String(error)}`
    );
    return false;
  }
}
