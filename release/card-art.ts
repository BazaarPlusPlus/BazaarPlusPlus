import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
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
const locales = ['en', 'zh'] as const;

const materialFile = /^fx-([0-9a-f]{20})\.json$/;
const textureFile = /^tex-([0-9a-f]{20})\.webp$/;
const artFile = /^([0-9a-f]{20})\.webp$/;

function validFx(fx: unknown): fx is Record<string, string> {
  return (
    !!fx &&
    typeof fx === 'object' &&
    !Array.isArray(fx) &&
    Object.keys(fx).length > 0 &&
    Object.values(fx).every(
      (file) => typeof file === 'string' && materialFile.test(file)
    )
  );
}

function isTextFile(locale: string, name: unknown): name is string {
  return (
    typeof name === 'string' &&
    new RegExp(`^text-${locale}-[0-9a-f]{20}\\.json$`).test(name)
  );
}

function isEncountersFile(locale: string, name: unknown): name is string {
  return (
    typeof name === 'string' &&
    new RegExp(`^encounters-${locale}-[0-9a-f]{20}\\.json$`).test(name)
  );
}

// Every desktop depot ships the same art.
const CARD_ART_DEPOT = STEAM_DEPOTS.windows;

export interface CardArtSource {
  buildid: string;
  gameData: string;
  zh: string;
}

interface HeroArtEntry {
  portrait?: unknown;
  emblem?: unknown;
}

function validHeroes(
  heroes: unknown
): heroes is Record<string, { portrait: string; emblem: string }> {
  if (!heroes || typeof heroes !== 'object' || Array.isArray(heroes))
    return false;
  const entries = Object.values(heroes) as HeroArtEntry[];
  return (
    entries.length > 0 &&
    entries.every(
      (entry) =>
        !!entry &&
        typeof entry === 'object' &&
        !Array.isArray(entry) &&
        typeof entry.portrait === 'string' &&
        artFile.test(entry.portrait) &&
        typeof entry.emblem === 'string' &&
        artFile.test(entry.emblem)
    )
  );
}

function validIcons(icons: unknown): icons is Record<string, string> {
  return (
    !!icons &&
    typeof icons === 'object' &&
    !Array.isArray(icons) &&
    Object.keys(icons).length > 0 &&
    Object.values(icons).every(
      (file) => typeof file === 'string' && artFile.test(file)
    )
  );
}

function validUiIcons(icons: unknown): icons is Record<string, string> {
  return (
    validIcons(icons) &&
    ['trophy-diamond', 'rage', 'prestige-broken'].every((key) => key in icons)
  );
}

const REQUIRED_CARD_CHROME_KEYS = [
  'frame-diamond-3',
  'frame-legendary-skill',
  'gem-damage',
  'ammo-bar',
  'multicast-plate'
] as const;

function validCardChrome(chrome: unknown): chrome is Record<string, string> {
  return (
    validIcons(chrome) &&
    REQUIRED_CARD_CHROME_KEYS.every((key) => key in chrome)
  );
}

interface CardArtIndex {
  version?: number;
  cards?: Record<string, string>;
  fx?: Record<string, string>;
  heroes?: Record<string, { portrait: string; emblem: string }>;
  icons?: Record<string, string>;
  cardChrome?: Record<string, string>;
  encounterArt?: Record<
    string,
    { background: string; portrait: string; fullBleed?: boolean }
  >;
  text?: Partial<Record<(typeof locales)[number], string>>;
  encounters?: Partial<Record<(typeof locales)[number], string>>;
  game?: Partial<CardArtSource>;
  /** TemplateId → English title; an index from before it existed is republished. */
  names?: Record<string, string>;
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
  const published = fs.existsSync(previousIndex)
    ? (JSON.parse(fs.readFileSync(previousIndex, 'utf8')) as CardArtIndex)
    : {};
  return {
    stale:
      published.game?.buildid !== String(buildid) ||
      published.game?.gameData !== gameData ||
      published.game?.zh !== zh ||
      published.version !== 4 ||
      !validFx(published.fx) ||
      !validHeroes(published.heroes) ||
      !validUiIcons(published.icons) ||
      !validCardChrome(published.cardChrome) ||
      locales.some((locale) => !isTextFile(locale, published.text?.[locale])) ||
      locales.some(
        (locale) => !isEncountersFile(locale, published.encounters?.[locale])
      ) ||
      published.names === undefined,
    buildid: String(buildid),
    gameData,
    zh
  };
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
  const text = index.text?.en;
  const encounters = index.encounters?.en;
  if (!isTextFile('en', text)) throw new Error('missing Card Text file for en');
  if (!isEncountersFile('en', encounters))
    throw new Error('missing Encounter Catalog file for en');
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
    if (!index.cards?.[id]) missing.add(id);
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
      (id) => `${index.names?.[id] ?? 'unknown'} (${id})`
    );
    throw new Error(`missing Card Art: ${labels.join(', ')}`);
  }
}

/** Publish the index last so readers can resolve every referenced image and locale file. */
export async function publishCardArt(
  directory: string,
  store: Pick<ObjectStore, 'get' | 'put'> = r2StoreFromEnvironment(
    process.env,
    { bucket: RELEASE_BUCKET, prefix: CARD_ART_PREFIX }
  )
): Promise<number> {
  const indexBytes = fs.readFileSync(path.join(directory, CARD_ART_INDEX));
  const index = JSON.parse(indexBytes.toString('utf8')) as CardArtIndex;
  const files = fs
    .readdirSync(directory)
    .filter((name) => name.endsWith('.webp') && !textureFile.test(name))
    .sort();
  if (!files.length) throw new Error(`${directory} holds no Card Art`);
  if (!validFx(index.fx)) throw new Error('missing Enchantment FX materials');
  if (!validHeroes(index.heroes)) throw new Error('missing hero icons');
  if (!validUiIcons(index.icons)) throw new Error('missing UI icons');
  if (!validCardChrome(index.cardChrome))
    throw new Error('missing card chrome');
  checkArtCoverage(directory, index);
  const uploaded = new Set<string>();
  async function verifyAndPublish(name: string, pattern: RegExp, mime: string) {
    const digest = pattern.exec(name)?.[1];
    const kind = pattern === artFile ? 'Card Art' : 'Enchantment FX';
    if (!digest) throw new Error(`unexpected ${kind} filename: ${name}`);
    const local = path.join(directory, name);
    // Retired items reference objects from a previous publish.
    const bytes = fs.existsSync(local)
      ? fs.readFileSync(local)
      : (await store.get(name))?.bytes;
    if (
      !bytes ||
      createHash('sha256').update(bytes).digest('hex').slice(0, 20) !== digest
    )
      throw new Error(`missing or corrupt ${kind} file: ${name}`);
    if (fs.existsSync(local)) {
      await putImmutable(store, name, bytes, mime);
      uploaded.add(name);
    }
    return bytes;
  }
  for (const file of files)
    if (!artFile.test(file))
      throw new Error(`unexpected Card Art file: ${file}`);
  await eachLimited(files, async (file) => {
    await verifyAndPublish(file, artFile, 'image/webp');
  });
  const art = new Set(files);
  const extraArtFiles = new Set(Object.values(index.cards ?? {}));
  for (const entry of Object.values(index.heroes)) {
    extraArtFiles.add(entry.portrait);
    extraArtFiles.add(entry.emblem);
  }
  for (const file of Object.values(index.icons)) extraArtFiles.add(file);
  for (const file of Object.values(index.cardChrome)) extraArtFiles.add(file);
  if (index.encounterArt !== undefined) {
    if (
      !index.encounterArt ||
      typeof index.encounterArt !== 'object' ||
      Array.isArray(index.encounterArt)
    )
      throw new Error('invalid encounter art index');
    for (const [id, layers] of Object.entries(index.encounterArt)) {
      if (
        !layers ||
        typeof layers !== 'object' ||
        Array.isArray(layers) ||
        typeof layers.background !== 'string' ||
        !artFile.test(layers.background) ||
        typeof layers.portrait !== 'string' ||
        !artFile.test(layers.portrait) ||
        (layers.fullBleed !== undefined &&
          typeof layers.fullBleed !== 'boolean')
      )
        throw new Error(`invalid encounter art layers: ${id}`);
      extraArtFiles.add(layers.background);
      extraArtFiles.add(layers.portrait);
    }
  }
  await eachLimited(
    [...extraArtFiles].filter((file) => !art.has(file)),
    async (file) => {
      await verifyAndPublish(file, artFile, 'image/webp');
    }
  );
  // Materials share textures; each texture is verified and published once.
  const textures = new Map<string, Promise<unknown>>();
  await eachLimited([...new Set(Object.values(index.fx))], async (name) => {
    const bytes = await verifyAndPublish(
      name,
      materialFile,
      'application/json'
    );
    const material = JSON.parse(bytes.toString('utf8'));
    if (material.version !== 1 || !material.textures?._MainTex?.file)
      throw new Error(`invalid Enchantment FX material: ${name}`);
    for (const [slot, binding] of Object.entries(material.textures) as [
      string,
      { file?: string; default?: string }
    ][]) {
      if (binding.file === undefined && typeof binding.default === 'string')
        continue;
      const file = binding.file;
      const main = slot === '_MainTex';
      const pattern = main ? artFile : textureFile;
      if (!file || !pattern.test(file))
        throw new Error(`invalid texture in ${name}: ${slot}`);
      if (art.has(file)) continue;
      if (!textures.has(file))
        textures.set(file, verifyAndPublish(file, pattern, 'image/webp'));
      await textures.get(file);
    }
  });
  for (const locale of locales) {
    const name = index.text?.[locale];
    if (!isTextFile(locale, name))
      throw new Error(`missing Card Text file for ${locale}`);
    await putImmutable(
      store,
      name,
      fs.readFileSync(path.join(directory, name)),
      'application/json'
    );
    const encName = index.encounters?.[locale];
    if (!isEncountersFile(locale, encName))
      throw new Error(`missing Encounter Catalog file for ${locale}`);
    const encBytes = fs.readFileSync(path.join(directory, encName));
    const encDigest = encName.slice(`encounters-${locale}-`.length, -5);
    if (
      createHash('sha256').update(encBytes).digest('hex').slice(0, 20) !==
      encDigest
    )
      throw new Error(`corrupt Encounter Catalog file: ${encName}`);
    await putImmutable(store, encName, encBytes, 'application/json');
  }
  await putReplaceable(store, CARD_ART_INDEX, indexBytes, 'application/json');
  return uploaded.size + locales.length * 2;
}

if (import.meta.main) {
  const [command, argument] = process.argv.slice(2);
  try {
    if (!argument)
      throw new Error(
        'usage: bun release/card-art.ts <stale <previous index.json> | download <dir> | publish <dir>>'
      );
    if (command === 'stale')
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
