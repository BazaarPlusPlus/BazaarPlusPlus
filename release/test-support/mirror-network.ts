import crypto from 'node:crypto';
import fs from 'node:fs';
import { MAINLAND_MIRROR } from '../storage/mirror.ts';
import type { FetchImpl } from '../storage/r2-store.ts';
import type { MemoryStore } from './memory-store.ts';

interface MirrorPull {
  args: readonly string[];
  key: string;
  keyMode: number;
  knownHosts: string;
}

export interface MirrorNetwork {
  served: Map<string, Buffer>;
  pulls: MirrorPull[];
  requests: string[];
  runSsh: (args: readonly string[]) => Promise<void>;
  fetchImpl: FetchImpl;
}

// Only the remote command reads R2. The runner sees the served bytes over HTTPS.
export function mirrorNetwork(
  store: MemoryStore,
  releaseBaseUrl: string
): MirrorNetwork {
  const served = new Map<string, Buffer>();
  const pulls: MirrorPull[] = [];
  const requests: string[] = [];
  return {
    served,
    pulls,
    requests,
    async runSsh(args) {
      const key = args[args.indexOf('-i') + 1];
      const hosts = args.find((arg) => arg.startsWith('UserKnownHostsFile='))!;
      pulls.push({
        args: [...args],
        key: fs.readFileSync(key, 'utf8'),
        keyMode: fs.statSync(key).mode & 0o777,
        knownHosts: fs.readFileSync(
          hosts.slice('UserKnownHostsFile='.length),
          'utf8'
        )
      });
      const [host, version, buildId, file, url, size, digest] = args.slice(-7);
      if (
        host !== MAINLAND_MIRROR.sshTarget ||
        !url.startsWith(releaseBaseUrl + '/')
      )
        throw new Error('unknown mirror or origin');
      const dest = `${version}/${buildId}/${file}`;
      const bytes =
        served.get(dest) ??
        store.objects.get(url.slice(releaseBaseUrl.length + 1))?.bytes;
      if (
        !bytes ||
        String(bytes.length) !== size ||
        crypto.createHash('sha256').update(bytes).digest('hex') !== digest
      )
        throw new Error('remote verification failed');
      served.set(dest, bytes);
    },
    async fetchImpl(url) {
      requests.push(url);
      const mirror = `${MAINLAND_MIRROR.baseUrl}/`;
      if (!url.startsWith(mirror))
        throw new Error('unexpected runner download');
      const bytes = served.get(url.slice(mirror.length));
      return bytes
        ? new Response(new Uint8Array(bytes), {
            headers: { 'content-length': String(bytes.length) }
          })
        : new Response('', { status: 404 });
    }
  };
}
