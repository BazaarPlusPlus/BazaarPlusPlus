import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Plugin } from 'vite-plus';
import { isCatalogFile } from '../../packages/ui/catalog.ts';

// Serves catalog files from `dir` at /__card-art in dev. No dir, no route.
export function cardArtDev(dir: string | undefined): Plugin {
  return {
    name: 'bpp-card-art-dev',
    configureServer(server) {
      if (!dir) return;
      server.middlewares.use('/__card-art', (req, res, next) => {
        const name = (req.url ?? '').split('?')[0]?.replace(/^\/+/, '') ?? '';
        if (!isCatalogFile(name)) return next();
        const file = join(dir, name);
        if (!existsSync(file)) return next();
        res.setHeader(
          'Content-Type',
          name.endsWith('.json') ? 'application/json' : 'image/webp'
        );
        res.end(readFileSync(file));
      });
    }
  };
}
