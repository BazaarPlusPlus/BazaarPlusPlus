import { lockedInteropEntry } from '../snapshots/snapshot-lock.ts';
import { WORKSPACE_ROOT } from '../product.ts';

const STORE_URL =
  'https://play.google.com/store/apps/details?id=com.tempogames.thebazaar&hl=en&gl=US';

function playStoreVersion(html: string): string {
  // In the app details payload, the versionName precedes the Android SDK and
  // minimum Android version fields. Google Play can change this payload.
  const details = html.match(
    /AF_initDataCallback\(\{key: 'ds:5',[\s\S]*?(?=<\/script>)/
  )?.[0];
  const versions = [
    ...(details ?? '').matchAll(
      /\[\[\["(\d+\.\d+\.\d+)"\]\],\[\[\[\d+\]\],\[\[\[\d+,"[\d.]+"\]\]\]/g
    )
  ];
  if (versions.length !== 1)
    throw new Error(
      'Could not identify one version in the Google Play listing'
    );
  return versions[0][1];
}

export function comparePlayListing(html: string, lockedVersion: string) {
  const storeVersion = playStoreVersion(html);
  return {
    storeVersion,
    lockedVersion,
    newer:
      storeVersion.localeCompare(lockedVersion, 'en', { numeric: true }) > 0
  };
}

export async function checkPlayStore(workspaceRoot = WORKSPACE_ROOT) {
  const lockedVersion = lockedInteropEntry(workspaceRoot, 'play').gameVersion;
  const response = await fetch(STORE_URL, {
    signal: AbortSignal.timeout(20_000)
  });
  if (!response.ok)
    throw new Error(`Google Play listing answered ${response.status}`);
  return comparePlayListing(await response.text(), lockedVersion);
}
