import schema from './contract.json' with { type: 'json' };

/**
 * Where the card catalog is read from: a directory holding `index.json` and the files it
 * names. Every named file is immutable; `revision` changes when `index.json` does.
 */
export type CardSource = { base: string; revision?: string };

/** Joins a catalog directory and one of its validated file names. */
export function catalogUrl(base: string, file: string): string {
  const directory = base.endsWith('/') ? base : `${base}/`;
  return directory + file.replace(/^\/+/, '');
}

/** The published Card Art set (root ADR 0020). */
export const publishedCardSource: CardSource = {
  base: 'https://cdn.bazaarplusplus.com/card-art/'
};

export const catalogVersions = {
  index: schema.properties.version.const,
  ...schema.payloadVersions
};
const locales = schema.properties.text.properties;
export type CatalogLocale = keyof typeof locales;
export const catalogLocales = Object.keys(locales) as CatalogLocale[];
type Localized = Partial<Record<CatalogLocale, string>>;
type LocaleKind = 'text' | 'encounters';
const heroVariants = schema.properties.heroes.additionalProperties.properties;
export type HeroIconVariant = keyof typeof heroVariants;
export type EncounterArtLayers = {
  background: string;
  portrait: string;
  fullBleed?: boolean;
};

const catalogFiles = {
  art: new RegExp(schema.$defs.art.pattern),
  texture: new RegExp(schema.$defs.texture.pattern),
  material: new RegExp(schema.$defs.material.pattern)
};

export type CatalogAsset = keyof typeof catalogFiles;

export function catalogDigest(
  kind: CatalogAsset,
  file: string
): string | undefined {
  return catalogFiles[kind].exec(file)?.[1];
}

const localePatterns = Object.fromEntries(
  (['text', 'encounters'] as const).map((kind) => [
    kind,
    Object.fromEntries(
      catalogLocales.map((locale) => [
        locale,
        new RegExp(schema.properties[kind].properties[locale].pattern)
      ])
    )
  ])
) as Record<LocaleKind, Record<CatalogLocale, RegExp>>;

function localeFilePattern(kind: LocaleKind, locale: CatalogLocale) {
  return localePatterns[kind][locale];
}

export function localeFileName(
  kind: LocaleKind,
  locale: CatalogLocale,
  sha256: string
): string {
  const name = `${kind}-${locale}-${sha256.slice(0, 20)}.json`;
  if (!localeFilePattern(kind, locale).test(name))
    throw new Error('Invalid catalog digest');
  return name;
}

export function isCatalogFile(name: string): boolean {
  return (
    name === 'index.json' ||
    Object.values(catalogFiles).some((pattern) => pattern.test(name)) ||
    catalogLocales.some(
      (locale) =>
        localeFilePattern('text', locale).test(name) ||
        localeFilePattern('encounters', locale).test(name)
    )
  );
}

function record(value: unknown): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && !Array.isArray(value);
}

/** Runtime guard shared by catalog payload readers. */
export { record as isCatalogRecord };

function art(value: unknown): value is string {
  return typeof value === 'string' && catalogFiles.art.test(value);
}

const image = (file: unknown) => (art(file) ? file : undefined);

function hero(value: unknown) {
  if (!record(value)) return;
  const files: Partial<Record<HeroIconVariant, string>> = {};
  if (art(value.portrait)) files.portrait = value.portrait;
  if (art(value.emblem)) files.emblem = value.emblem;
  if (files.portrait || files.emblem) return files;
}

function layers(value: unknown): EncounterArtLayers | undefined {
  if (!record(value) || !art(value.background) || !art(value.portrait)) return;
  const result: EncounterArtLayers = {
    background: value.background,
    portrait: value.portrait
  };
  if (typeof value.fullBleed === 'boolean') result.fullBleed = value.fullBleed;
  else if (value.fullBleed !== undefined) return;
  return result;
}

function localeFiles(
  value: unknown,
  kind: LocaleKind,
  strict: boolean
): Localized {
  const files: Localized = {};
  if (!record(value)) {
    if (strict && value !== undefined) throw new Error(`invalid ${kind} index`);
    return files;
  }
  for (const locale of catalogLocales) {
    const file = value[locale];
    if (
      typeof file === 'string' &&
      localeFilePattern(kind, locale).test(file)
    ) {
      files[locale] = file;
    } else if (strict && file !== undefined) {
      throw new Error(`invalid ${kind} file for ${locale}`);
    }
  }
  return files;
}

/** The exporter merges these files even when the previous index needs a refresh. */
export function previousCatalogFiles(
  value: unknown,
  readDescriptor?: (name: string) => unknown
): string[] {
  if (!record(value)) throw new Error('Invalid Card Catalog index');
  const files = new Set([
    ...Object.values(localeFiles(value.text, 'text', true)),
    ...Object.values(localeFiles(value.encounters, 'encounters', true))
  ]);
  if (value.socketFx !== undefined) {
    if (!record(value.socketFx)) throw new Error('invalid Socket FX index');
    for (const [attribute, file] of Object.entries(value.socketFx)) {
      if (
        (attribute !== 'heated' && attribute !== 'chilled') ||
        typeof file !== 'string' ||
        !catalogDigest('material', file)
      )
        throw new Error('invalid Socket FX material: ' + attribute);
      files.add(file);
      if (!readDescriptor) continue;
      const fx = readSocketFx(readDescriptor(file), attribute);
      for (const layer of [fx.frame, fx.glow, fx.particles])
        for (const texture of Object.values(layer.textures))
          files.add(texture.file);
    }
  }
  return [...files];
}

/** Display can still use a partial offline export. Tools must never silently drop a bad reference. */
export function readCatalogIndex(value: unknown) {
  return parseIndex(value, false);
}

function parseIndex(value: unknown, strict: boolean) {
  if (
    !record(value) ||
    value.version !== catalogVersions.index ||
    !record(value.cards)
  ) {
    throw new Error('Invalid Card Catalog index');
  }
  function entries<T>(
    source: unknown,
    parse: (raw: unknown, id: string) => T | undefined,
    label: string
  ) {
    const result: Record<string, T> = Object.create(null);
    if (!record(source)) {
      if (strict && source !== undefined)
        throw new Error(`invalid ${label} index`);
      return result;
    }
    for (const [id, raw] of Object.entries(source)) {
      const entry = parse(raw, id);
      if (entry !== undefined) result[id] = entry;
      else if (strict) throw new Error(`invalid ${label}: ${id}`);
    }
    return result;
  }
  const game = record(value.game) ? value.game : {};
  const source = (key: keyof typeof schema.properties.game.properties) => {
    const field = game[key];
    if (typeof field === 'string' || field === null) return field;
    if (strict) throw new Error(`invalid game source: ${key}`);
    return null;
  };
  if (strict && !record(value.names)) throw new Error('missing card names');
  return {
    version: value.version,
    game: {
      buildid: source('buildid'),
      gameData: source('gameData'),
      zh: source('zh')
    },
    cards: entries(value.cards, image, 'Card Art'),
    names: entries(
      value.names,
      (name) => (typeof name === 'string' ? name : undefined),
      'card name'
    ),
    socketFx: entries(
      value.socketFx,
      (file, id) =>
        (id === 'heated' || id === 'chilled') &&
        typeof file === 'string' &&
        catalogFiles.material.test(file)
          ? file
          : undefined,
      'Socket FX material'
    ),
    fx: entries(
      value.fx,
      (file) =>
        typeof file === 'string' && catalogFiles.material.test(file)
          ? file
          : undefined,
      'Enchantment FX material'
    ),
    heroes: entries(value.heroes, hero, 'hero icons'),
    icons: entries(value.icons, image, 'UI icons'),
    cardChrome: entries(value.cardChrome, image, 'card chrome'),
    encounterArt: entries(value.encounterArt, layers, 'encounter art layers'),
    text: localeFiles(value.text, 'text', strict),
    encounters: localeFiles(value.encounters, 'encounters', strict)
  } satisfies Record<keyof typeof schema.properties, unknown>;
}

function requiredFiles(
  files: Localized,
  label: string
): Record<CatalogLocale, string> {
  for (const locale of catalogLocales) {
    if (!files[locale]) throw new Error(`missing ${label} file for ${locale}`);
  }
  return files as Record<CatalogLocale, string>;
}

/** The demo pinner can use a complete local export with or without the optional Encounter Catalog. */
export function readCatalogExport(value: unknown) {
  const index = parseIndex(value, true);
  if (!Object.keys(index.fx).length)
    throw new Error('missing Enchantment FX materials');
  if (!Object.keys(index.icons).length) throw new Error('missing UI icons');
  if (!Object.keys(index.cardChrome).length)
    throw new Error('missing card chrome');
  const heroes: Record<string, Record<HeroIconVariant, string>> = Object.create(
    null
  );
  for (const [id, { portrait, emblem }] of Object.entries(index.heroes)) {
    if (!portrait || !emblem) throw new Error('missing hero icons');
    heroes[id] = { portrait, emblem };
  }
  if (!Object.keys(heroes).length) throw new Error('missing hero icons');
  return {
    ...index,
    heroes,
    text: requiredFiles(index.text, 'Card Text')
  };
}

/** A publish must also supply the required sprites and both encounter files. */
export function readPublishedCatalog(value: unknown) {
  const index = readCatalogExport(value);
  for (const [kind, label] of [
    ['icons', 'UI icons'],
    ['cardChrome', 'card chrome']
  ] as const) {
    if (
      Object.entries(schema[kind]).some(
        ([key, presence]) => presence === 'required' && !index[kind][key]
      )
    ) {
      throw new Error(`missing ${label}`);
    }
  }
  return {
    ...index,
    encounters: requiredFiles(index.encounters, 'Encounter Catalog')
  };
}

export type SocketFxAttribute = 'heated' | 'chilled';
type SocketTexture = {
  file: string;
  st: number[];
  size: number[];
  wrap: number[];
  filter: number;
  mipCount: number;
  mipBias?: number;
  aniso?: number;
  anisotropy?: number;
  colorSpace: number;
};
type SocketLayer<Slot extends string, Value extends string> = {
  color: number[];
  keywords: string[];
  textures: Record<Slot, SocketTexture>;
  values: Record<Value, number>;
};
export type SocketFxDescriptor = {
  version: number;
  profile: string;
  attribute: SocketFxAttribute;
  frame: SocketLayer<
    'base' | 'overlay' | 'mask',
    'pan' | 'overlayPan' | 'cutoff' | 'feather'
  >;
  glow: SocketLayer<'mask' | 'shape', never>;
  particles: SocketLayer<
    'sprite' | 'distortion',
    'columns' | 'rows' | 'distortion'
  >;
  sizes: Record<
    'S' | 'M' | 'L',
    Record<'count' | 'lifetime' | 'rise' | 'width', number>
  >;
};

const vector = (value: unknown, length: number) =>
  Array.isArray(value) &&
  value.length === length &&
  value.every(Number.isFinite);
const positiveInteger = (value: number) => Number.isInteger(value) && value > 0;

/** Shared by the lazy client and release publisher. All layers are required. */
export function readSocketFx(
  raw: unknown,
  attribute: string
): SocketFxDescriptor {
  const fx = raw as SocketFxDescriptor;
  const invalid = () => {
    throw new Error('Invalid Socket FX descriptor for ' + attribute);
  };
  if (
    !record(raw) ||
    fx.version !== catalogVersions.socketFx ||
    fx.profile !== schema.socketFxProfile ||
    fx.attribute !== attribute ||
    (attribute !== 'heated' && attribute !== 'chilled')
  )
    invalid();
  for (const [layer, slots] of [
    [fx.frame, ['base', 'overlay', 'mask']],
    [fx.glow, ['mask', 'shape']],
    [fx.particles, ['sprite', 'distortion']]
  ] as const) {
    if (
      !layer ||
      !vector(layer.color, 4) ||
      !Array.isArray(layer.keywords) ||
      !layer.keywords.every((k) => typeof k === 'string') ||
      !record(layer.values) ||
      !record(layer.textures) ||
      Object.keys(layer.textures).length !== slots.length ||
      !slots.every((slot) => Object.keys(layer.textures).includes(slot))
    )
      invalid();
    for (const texture of Object.values<SocketTexture>(layer.textures)) {
      if (
        !texture ||
        !catalogDigest('texture', texture.file) ||
        !vector(texture.st, 4) ||
        !vector(texture.size, 2) ||
        !vector(texture.wrap, 2) ||
        ![
          texture.filter,
          texture.mipCount,
          texture.colorSpace,
          texture.mipBias ?? 0,
          texture.aniso ?? 1,
          texture.anisotropy ?? 1
        ].every(Number.isFinite)
      )
        invalid();
    }
  }
  const { pan, overlayPan, cutoff, feather } = fx.frame.values;
  const { columns, rows, distortion } = fx.particles.values;
  if (
    ![pan, overlayPan, cutoff, feather, distortion].every(Number.isFinite) ||
    feather <= 0 ||
    !positiveInteger(columns) ||
    !positiveInteger(rows)
  )
    invalid();
  for (const key of ['S', 'M', 'L'] as const) {
    const size = fx.sizes?.[key];
    if (
      !size ||
      !positiveInteger(size.count) ||
      ![size.width, size.lifetime, size.rise].every(Number.isFinite) ||
      size.width <= 0 ||
      size.lifetime <= 0
    )
      invalid();
  }
  return fx;
}
