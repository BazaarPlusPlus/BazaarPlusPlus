import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import {
  catalogDigest,
  type CatalogAsset,
  catalogLocales as locales,
  catalogVersions,
  localeFileName,
  previousCatalogFiles,
  readSocketFx,
  readPublishedCatalog
} from '../packages/ui/catalog.ts';
import {
  STEAM_APP_ID,
  STEAM_DEPOTS,
  steamToolRunner
} from './game-assembly-snapshot.ts';
import type { SteamToolRunner } from './game-assembly-snapshot.ts';
import { WORKSPACE_ROOT } from './product.ts';
import {
  RELEASE_BUCKET,
  putImmutable,
  putReplaceable,
  r2StoreFromEnvironment
} from './r2-store.ts';
import type { ObjectStore } from './r2-store.ts';
import { STEAM_BRANCHES } from './snapshot-lock.ts';

export const CARD_ART_PREFIX = 'card-art';
export const CARD_ART_INDEX = 'index.json';
// The GameData the game itself downloads; the copy in the depot is months older.
export const GAME_DATA_URL =
  'https://data.playthebazaar.com/static/GameData.db.zip';
const ZH_URL = 'https://data.playthebazaar.com/static/translations/zh-CN.bytes';

// Every desktop depot ships the same art.
const CARD_ART_DEPOT = STEAM_DEPOTS.windows;

export interface CardArtSource {
  buildid: string;
  gameData: string;
  zh: string;
}

type CardArtIndex = ReturnType<typeof readPublishedCatalog>;

function isCurrent(value: unknown, source: CardArtSource) {
  try {
    const { game } = readPublishedCatalog(value);
    return (
      game.buildid === source.buildid &&
      game.gameData === source.gameData &&
      game.zh === source.zh
    );
  } catch {
    return false;
  }
}

const defaultRunner = () =>
  steamToolRunner(path.join(WORKSPACE_ROOT, 'bazaarplusplus-mod'));

async function sourceEtag(url: string): Promise<string> {
  const response = await fetch(url, { method: 'HEAD' });
  const etag = response.headers.get('etag');
  if (!response.ok || !etag)
    throw new Error(`${url} gave ${response.status} and no ETag`);
  return etag.replaceAll('"', '');
}

export async function cardArtStale(
  previousIndex: string,
  runTool: SteamToolRunner = defaultRunner(),
  etag: (url: string) => Promise<string> = sourceEtag
): Promise<CardArtSource & { stale: boolean }> {
  const { buildid } = runTool([
    'state',
    '--app',
    String(STEAM_APP_ID),
    '--branch',
    STEAM_BRANCHES.online,
    '--depots',
    String(CARD_ART_DEPOT)
  ]);
  const [gameData, zh] = await Promise.all([etag(GAME_DATA_URL), etag(ZH_URL)]);
  const source = { buildid: String(buildid), gameData, zh };
  const stale =
    !fs.existsSync(previousIndex) ||
    !isCurrent(JSON.parse(fs.readFileSync(previousIndex, 'utf8')), source);
  return { stale, ...source };
}

export async function downloadCardArt(
  out: string,
  runTool: SteamToolRunner = defaultRunner()
): Promise<CardArtSource> {
  const { buildid } = runTool([
    'card-art',
    '--app',
    String(STEAM_APP_ID),
    '--branch',
    STEAM_BRANCHES.online,
    '--depot',
    String(CARD_ART_DEPOT),
    '--out',
    path.resolve(out)
  ]);
  async function download(url: string, filename: string) {
    const response = await fetch(url);
    if (!response.ok) throw new Error(`${url} gave ${response.status}`);
    const etag = response.headers.get('etag')?.replaceAll('"', '');
    if (!etag) throw new Error(`${url} gave no ETag`);
    fs.writeFileSync(
      path.join(out, filename),
      Buffer.from(await response.arrayBuffer())
    );
    return etag;
  }
  const gameData = await download(GAME_DATA_URL, 'GameData.db.zip');
  const zh = await download(ZH_URL, 'zh-CN.bytes');
  return { buildid: String(buildid), gameData, zh };
}

// A full set is about 4,500 objects, each a conditional PUT plus a read-back when it exists;
// one at a time that outlasts the workflow's 45 minutes.
const PUBLISH_CONCURRENCY = 16;

async function eachLimited<T>(
  items: readonly T[],
  work: (item: T) => Promise<void>
) {
  let next = 0;
  await Promise.all(
    Array.from(
      { length: Math.min(PUBLISH_CONCURRENCY, items.length) },
      async () => {
        while (next < items.length) await work(items[next++]);
      }
    )
  );
}

// The two locales share template IDs and visibility. Check the actual visible
// entries, since a single missing card still passes the exporter's ratios.
function checkArtCoverage(directory: string, index: CardArtIndex) {
  const text = index.text.en;
  const encounters = index.encounters.en;
  const definitions: { cards: Record<string, { codexVisible?: boolean }> } =
    JSON.parse(fs.readFileSync(path.join(directory, text), 'utf8'));
  const catalog: {
    encounters: Record<
      string,
      { codexVisible?: boolean; options?: { id: string }[] }
    >;
  } = JSON.parse(fs.readFileSync(path.join(directory, encounters), 'utf8'));
  const missing = new Set<string>();
  function check(id: string) {
    if (!index.cards[id]) missing.add(id);
  }
  for (const [id, card] of Object.entries(definitions.cards))
    if (card.codexVisible !== false) check(id);
  for (const [id, encounter] of Object.entries(catalog.encounters)) {
    if (!encounter.codexVisible) continue;
    check(id);
    for (const option of encounter.options ?? []) check(option.id);
  }
  if (missing.size) {
    const labels = [...missing].map(
      (id) => `${index.names[id] ?? 'unknown'} (${id})`
    );
    throw new Error(`missing Card Art: ${labels.join(', ')}`);
  }
}

/** Publish the index last so readers can resolve every referenced image and locale file. */
export async function publishCardArt(
  directory: string,
  store: Pick<ObjectStore, 'get' | 'head' | 'put'> = r2StoreFromEnvironment(
    process.env,
    {
      bucket: RELEASE_BUCKET,
      prefix: CARD_ART_PREFIX
    }
  )
): Promise<number> {
  const indexBytes = fs.readFileSync(path.join(directory, CARD_ART_INDEX));
  const index = readPublishedCatalog(JSON.parse(indexBytes.toString('utf8')));
  const files = fs
    .readdirSync(directory)
    .filter((name) => name.endsWith('.webp') && !catalogDigest('texture', name))
    .sort();
  if (!files.length) throw new Error(`${directory} holds no Card Art`);
  checkArtCoverage(directory, index);
  const uploaded = new Set<string>();
  async function publishIfNeeded(
    name: string,
    bytes: Buffer,
    mime: string,
    count = true
  ): Promise<void> {
    const fullDigest = createHash('sha256').update(bytes).digest('hex');
    const existing = await store
      .head(name)
      .then(
        (head) => head?.size === bytes.length && head.sha256 === fullDigest
      );
    if (!existing) await putImmutable(store, name, bytes, mime);
    if (count) uploaded.add(name);
  }
  async function verifyAndPublish(
    name: string,
    asset: CatalogAsset,
    mime: string
  ) {
    const digest = catalogDigest(asset, name);
    const kind = asset === 'art' ? 'Card Art' : 'Enchantment FX';
    if (!digest) throw new Error(`unexpected ${kind} filename: ${name}`);
    const local = path.join(directory, name);
    // Retired items reference objects from a previous publish.
    const bytes = fs.existsSync(local)
      ? fs.readFileSync(local)
      : (await store.get(name))?.bytes;
    if (
      !bytes ||
      !createHash('sha256').update(bytes).digest('hex').startsWith(digest)
    )
      throw new Error(`missing or corrupt ${kind} file: ${name}`);
    if (fs.existsSync(local)) await publishIfNeeded(name, bytes, mime);
    return bytes;
  }
  for (const file of files)
    if (!catalogDigest('art', file))
      throw new Error(`unexpected Card Art file: ${file}`);
  await eachLimited(files, async (file) => {
    await verifyAndPublish(file, 'art', 'image/webp');
  });
  const art = new Set(files);
  const extraArtFiles = new Set(Object.values(index.cards));
  for (const entry of Object.values(index.heroes)) {
    extraArtFiles.add(entry.portrait);
    extraArtFiles.add(entry.emblem);
  }
  for (const file of Object.values(index.icons)) extraArtFiles.add(file);
  for (const file of Object.values(index.cardChrome)) extraArtFiles.add(file);
  for (const { background, portrait } of Object.values(index.encounterArt)) {
    extraArtFiles.add(background);
    extraArtFiles.add(portrait);
  }
  await eachLimited(
    [...extraArtFiles].filter((file) => !art.has(file)),
    async (file) => {
      await verifyAndPublish(file, 'art', 'image/webp');
    }
  );
  // Materials share textures; each texture is verified and published once.
  const textures = new Map<string, Promise<unknown>>();
  async function publishTexture(file: string, asset: 'art' | 'texture') {
    if (art.has(file)) return;
    if (!textures.has(file))
      textures.set(file, verifyAndPublish(file, asset, 'image/webp'));
    await textures.get(file);
  }
  for (const [attribute, name] of Object.entries(index.socketFx)) {
    const bytes = await verifyAndPublish(name, 'material', 'application/json');
    const fx = readSocketFx(JSON.parse(bytes.toString('utf8')), attribute);
    for (const layer of [fx.frame, fx.glow, fx.particles])
      for (const binding of Object.values(layer.textures))
        if (binding) await publishTexture(binding.file, 'texture');
  }
  await eachLimited([...new Set(Object.values(index.fx))], async (name) => {
    const bytes = await verifyAndPublish(name, 'material', 'application/json');
    const material = JSON.parse(bytes.toString('utf8'));
    if (
      material.version !== catalogVersions.material ||
      !material.textures?._MainTex?.file
    )
      throw new Error(`invalid Enchantment FX material: ${name}`);
    for (const [slot, binding] of Object.entries(material.textures) as [
      string,
      { file?: string; default?: string }
    ][]) {
      if (binding.file === undefined && typeof binding.default === 'string')
        continue;
      const file = binding.file;
      const main = slot === '_MainTex';
      const asset = main ? 'art' : 'texture';
      if (!file || !catalogDigest(asset, file))
        throw new Error(`invalid texture in ${name}: ${slot}`);
      await publishTexture(file, asset);
    }
  });
  for (const locale of locales) {
    const name = index.text[locale];
    const textBytes = fs.readFileSync(path.join(directory, name));
    const textDigest = createHash('sha256').update(textBytes).digest('hex');
    if (localeFileName('text', locale, textDigest) !== name)
      throw new Error(`corrupt Text Catalog file: ${name}`);
    await publishIfNeeded(name, textBytes, 'application/json', false);
    const encName = index.encounters[locale];
    const encBytes = fs.readFileSync(path.join(directory, encName));
    const encDigest = createHash('sha256').update(encBytes).digest('hex');
    if (localeFileName('encounters', locale, encDigest) !== encName)
      throw new Error(`corrupt Encounter Catalog file: ${encName}`);
    await publishIfNeeded(encName, encBytes, 'application/json', false);
  }
  await putReplaceable(store, CARD_ART_INDEX, indexBytes, 'application/json');
  return uploaded.size + locales.length * 2;
}

if (import.meta.main) {
  const [command, argument] = process.argv.slice(2);
  try {
    if (!argument)
      throw new Error(
        'usage: bun release/card-art.ts <previous-files <index.json> | previous-textures <index.json> | stale <previous index.json> | download <dir> | publish <dir>>'
      );
    if (command === 'previous-files' || command === 'previous-textures') {
      const index = JSON.parse(fs.readFileSync(argument, 'utf8'));
      const files =
        command === 'previous-files'
          ? previousCatalogFiles(index)
          : previousCatalogFiles(index, (name) =>
              JSON.parse(
                fs.readFileSync(path.join(path.dirname(argument), name), 'utf8')
              )
            ).filter((file) => catalogDigest('texture', file));
      process.stdout.write(files.join('\n'));
    } else if (command === 'stale')
      process.stdout.write(`${JSON.stringify(await cardArtStale(argument))}\n`);
    else if (command === 'download')
      process.stdout.write(
        `${JSON.stringify(await downloadCardArt(argument))}\n`
      );
    else if (command === 'publish')
      process.stdout.write(
        `Published ${await publishCardArt(argument)} Card Art files\n`
      );
    else throw new Error(`unknown command ${command}`);
  } catch (error) {
    process.stderr.write(`${error instanceof Error ? error.message : error}\n`);
    process.exitCode = 2;
  }
}
