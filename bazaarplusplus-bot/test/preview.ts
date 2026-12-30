import { readCatalogIndex } from '../../packages/ui/catalog';
import fs from 'node:fs/promises';
import path from 'node:path';
import { parseArgs } from 'node:util';
import { decodeBundle, digest } from '../src/bundle';
import type { Names } from '../src/commands';
import { CARD_ART, builds, cardArt, heroes, names } from '../src/data';
import type { Run } from '../src/model';
import { heroHtml, statsHtml, type ReportInput } from '../src/report';

const { values, positionals } = parseArgs({
  allowPositionals: true,
  options: { name: { type: 'string' }, art: { type: 'string' } }
});
const source = positionals[0];
if (!source)
  throw new Error(
    'usage: bun test/preview.ts <bundle dir> [--name <name>] [--art <dir>]'
  );
const signal = AbortSignal.timeout(60_000);
const loaded: Run[] = [];
for (const file of (await fs.readdir(source)).filter((f) =>
  f.endsWith('.bundle')
)) {
  const bytes = new Uint8Array(await fs.readFile(path.join(source, file)));
  const length = new DataView(bytes.buffer).getUint32(12);
  const manifest = JSON.parse(
    new TextDecoder().decode(bytes.subarray(16, 16 + length))
  );
  const ref = {
    bundle_id: manifest.bundle_id,
    run_id: manifest.run.run_id,
    sha256: await digest(bytes),
    download_url: '',
    stored_at_ms: 0
  };
  loaded.push(await decodeBundle(bytes, ref, manifest.run.player_account_id));
}
const runs = loaded
  .filter((run) => run.status === 'completed' && run.ended !== null)
  .sort((a, b) => a.ended! - b.ended!);
if (!runs.length) throw new Error(`no completed Run in ${source}`);
const accounts = new Set(runs.map((run) => run.account));
if (accounts.size !== 1)
  throw new Error(`${source} holds ${accounts.size} players; use one`);

const [translations, snapshot, corpus, published] = await Promise.all([
  names(signal).catch((): Names => ({ heroes: {}, names: {} })),
  heroes(signal).catch(() => null),
  builds(signal).catch(() => null),
  values.art ? Promise.resolve({}) : cardArt(signal).catch(() => ({}))
]);
const art = values.art
  ? readCatalogIndex(
      JSON.parse(await fs.readFile(path.join(values.art, 'index.json'), 'utf8'))
    ).cards
  : published;
const day = 86_400_000;
const before = runs.at(-1)!.ended! + 1;
const input: ReportInput = {
  name: values.name ?? `玩家 ${runs[0].account.slice(0, 8)}`,
  runs,
  names: translations,
  from:
    Math.floor((runs[0].ended! + 8 * 3_600_000) / day) * day - 8 * 3_600_000,
  before,
  art,
  skipped: 0
};
const counts = new Map<string, number>();
for (const run of runs) counts.set(run.hero, (counts.get(run.hero) ?? 0) + 1);
const hero = [...counts].sort((a, b) => b[1] - a[1])[0][0];

const pages = {
  stats: statsHtml(input),
  hero: snapshot
    ? heroHtml(hero, snapshot, corpus, translations, art)
    : undefined
};
console.log(JSON.stringify({ pages, art: values.art, cardArt: CARD_ART }));
