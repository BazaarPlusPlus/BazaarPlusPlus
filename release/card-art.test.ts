import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { expect, test } from 'vite-plus/test';
import { cardArtStale, publishCardArt } from './card-art.ts';
import type { StoredObject } from './r2-store.ts';

function memoryStore() {
  const objects = new Map<string, StoredObject>();
  const order: string[] = [];
  return {
    objects,
    order,
    async get(key: string) {
      return objects.get(key) ?? null;
    },
    async head(key: string) {
      const object = objects.get(key);
      return object
        ? {
            size: object.bytes.length,
            sha256: createHash('sha256').update(object.bytes).digest('hex'),
            etag: object.etag
          }
        : null;
    },
    async put(key: string, bytes: Buffer) {
      order.push(key);
      objects.set(key, { bytes, etag: `"${objects.size}"` });
      return true;
    }
  };
}

const textBody = JSON.stringify({
  cards: {
    example: { type: 'Item' },
    partner: { type: 'Skill' },
    old: { codexVisible: false }
  }
});
const textDigest = createHash('sha256').update(textBody).digest('hex');
const text = {
  en: `text-en-${textDigest.slice(0, 20)}.json`,
  zh: `text-zh-${textDigest.slice(0, 20)}.json`
};

function artDirectory(files: string[]) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'bpp-card-art-'));
  const digest = (data: string) =>
    createHash('sha256').update(data).digest('hex').slice(0, 20);
  const art = digest('art') + '.webp';
  const heroPortrait = digest('hero-portrait') + '.webp';
  const heroEmblem = digest('hero-emblem') + '.webp';
  const burnIcon = digest('icon-burn') + '.webp';
  const diamondTrophy = digest('trophy-diamond') + '.webp';
  const frameDiamond3 = digest('frame-diamond-3') + '.webp';
  const frameLegendarySkill = digest('frame-legendary-skill') + '.webp';
  const gemDamage = digest('gem-damage') + '.webp';
  const ammoBar = digest('ammo-bar') + '.webp';
  const multicastPlate = digest('multicast-plate') + '.webp';
  const texture = 'tex-' + digest('mask') + '.webp';
  const descriptor = JSON.stringify({
    version: 1,
    textures: { _MainTex: { file: art }, _EnchantmentMask: { file: texture } }
  });
  const material = 'fx-' + digest(descriptor) + '.json';
  const encEnBody = JSON.stringify({
    version: 1,
    locale: 'en',
    encounters: {
      pool: { codexVisible: true, options: [{ id: 'brew' }] },
      internal: {}
    }
  });
  const encZhBody = JSON.stringify({
    version: 1,
    locale: 'zh',
    encounters: {}
  });
  const encounters = {
    en: 'encounters-en-' + digest(encEnBody) + '.json',
    zh: 'encounters-zh-' + digest(encZhBody) + '.json'
  };
  for (const [name, bytes] of [
    [art, 'art'],
    [heroPortrait, 'hero-portrait'],
    [heroEmblem, 'hero-emblem'],
    [burnIcon, 'icon-burn'],
    [diamondTrophy, 'trophy-diamond'],
    [frameDiamond3, 'frame-diamond-3'],
    [frameLegendarySkill, 'frame-legendary-skill'],
    [gemDamage, 'gem-damage'],
    [ammoBar, 'ammo-bar'],
    [multicastPlate, 'multicast-plate'],
    [texture, 'mask'],
    [material, descriptor],
    [encounters.en, encEnBody],
    [encounters.zh, encZhBody]
  ])
    fs.writeFileSync(path.join(dir, name), bytes);
  for (const file of files) fs.writeFileSync(path.join(dir, file), file);
  for (const file of Object.values(text))
    fs.writeFileSync(path.join(dir, file), textBody);
  fs.writeFileSync(
    path.join(dir, 'index.json'),
    JSON.stringify({
      version: 4,
      text,
      encounters,
      game: { buildid: '7', gameData: 'e1', zh: 'e1' },
      cards: { example: art, partner: art, pool: art, brew: art },
      fx: { example: material },
      heroes: { Vanessa: { portrait: heroPortrait, emblem: heroEmblem } },
      icons: {
        burn: burnIcon,
        rage: art,
        'prestige-broken': art,
        'trophy-diamond': diamondTrophy
      },
      cardChrome: {
        'frame-diamond-3': frameDiamond3,
        'frame-legendary-skill': frameLegendarySkill,
        'gem-damage': gemDamage,
        'ammo-bar': ammoBar,
        'multicast-plate': multicastPlate
      },
      names: {}
    })
  );
  return dir;
}

test('previous-files prints only validated locale names from a stale export', () => {
  const file = path.join(artDirectory([]), 'index.json');
  const index = JSON.parse(fs.readFileSync(file, 'utf8'));
  delete index.icons.rage;
  const previousFiles = () => {
    fs.writeFileSync(file, JSON.stringify(index));
    return spawnSync(
      'bun',
      [path.join(import.meta.dirname, 'card-art.ts'), 'previous-files', file],
      { encoding: 'utf8' }
    );
  };
  const result = previousFiles();
  expect(result.status).toBe(0);
  expect(result.stdout.split('\n')).toEqual([
    text.en,
    text.zh,
    index.encounters.en,
    index.encounters.zh
  ]);
  index.encounters.zh = index.encounters.en;
  const invalid = previousFiles();
  expect(invalid.status).not.toBe(0);
  expect(invalid.stdout).toBe('');
  expect(invalid.stderr).toContain('invalid encounters file for zh');
});

test('a publish writes each art file, then the index last', async () => {
  const store = memoryStore();
  await expect(publishCardArt(artDirectory([]), store)).resolves.toBe(16);
  expect(store.order.at(-1)).toBe('index.json');
});

test('a second publish skips unchanged content-addressed objects without PUTs', async () => {
  const store = memoryStore();
  const dir = artDirectory([]);
  await publishCardArt(dir, store);
  store.order.length = 0;
  await expect(publishCardArt(dir, store)).resolves.toBe(16);
  expect(store.order).toEqual([]);
});

test('a corrupt local text catalog blocks publication', async () => {
  const dir = artDirectory([]);
  const index = JSON.parse(
    fs.readFileSync(path.join(dir, 'index.json'), 'utf8')
  );
  fs.writeFileSync(
    path.join(dir, index.text.en),
    JSON.stringify({ cards: {} })
  );
  await expect(publishCardArt(dir, memoryStore())).rejects.toThrow(
    'corrupt Text Catalog file'
  );
});

test.each(['example', 'partner', 'pool', 'brew'])(
  'missing art for %s blocks upload before the first write',
  async (id) => {
    const dir = artDirectory([]);
    const file = path.join(dir, 'index.json');
    const index = JSON.parse(fs.readFileSync(file, 'utf8'));
    delete index.cards[id];
    fs.writeFileSync(file, JSON.stringify(index));
    const store = memoryStore();
    await expect(publishCardArt(dir, store)).rejects.toThrow(id);
    expect(store.order).toEqual([]);
  }
);

test('an indexed skill with no image file cannot replace the catalog', async () => {
  const dir = artDirectory([]);
  const file = path.join(dir, 'index.json');
  const index = JSON.parse(fs.readFileSync(file, 'utf8'));
  index.cards.partner = '1234567890abcdef1234.webp';
  fs.writeFileSync(file, JSON.stringify(index));
  const store = memoryStore();
  await expect(publishCardArt(dir, store)).rejects.toThrow(
    `missing or corrupt Card Art file: ${index.cards.partner}`
  );
  expect(store.order).not.toContain('index.json');
});

test('a publish refuses a file that is not a content digest', async () => {
  await expect(
    publishCardArt(artDirectory(['cover.webp']), memoryStore())
  ).rejects.toThrow('unexpected Card Art file');
});

test('the art is stale until the index has both the buildid and the GameData', async () => {
  const index = path.join(artDirectory([]), 'index.json');
  const runTool = () => ({ buildid: '7' });
  const stale = (file: string, etag: string) =>
    cardArtStale(file, runTool, async () => etag);
  await expect(stale(index, 'e1')).resolves.toMatchObject({ stale: false });
  await expect(stale(index, 'e2')).resolves.toMatchObject({ stale: true });
  await expect(stale(`${index}.missing`, 'e1')).resolves.toMatchObject({
    stale: true
  });
  const published = JSON.parse(fs.readFileSync(index, 'utf8'));
  delete published.icons['trophy-diamond'];
  fs.writeFileSync(index, JSON.stringify(published));
  await expect(stale(index, 'e1')).resolves.toMatchObject({ stale: true });
  const missingChrome = JSON.parse(
    fs.readFileSync(path.join(artDirectory([]), 'index.json'), 'utf8')
  );
  delete missingChrome.cardChrome;
  const missingChromeIndex = path.join(artDirectory([]), 'index.json');
  fs.writeFileSync(missingChromeIndex, JSON.stringify(missingChrome));
  await expect(stale(missingChromeIndex, 'e1')).resolves.toMatchObject({
    stale: true
  });
  const missingEncounters = JSON.parse(
    fs.readFileSync(path.join(artDirectory([]), 'index.json'), 'utf8')
  );
  delete missingEncounters.encounters;
  const missingEncountersIndex = path.join(artDirectory([]), 'index.json');
  fs.writeFileSync(missingEncountersIndex, JSON.stringify(missingEncounters));
  await expect(stale(missingEncountersIndex, 'e1')).resolves.toMatchObject({
    stale: true
  });
});

test('an index without card names is stale, so the next run publishes them', async () => {
  const index = path.join(artDirectory([]), 'index.json');
  fs.writeFileSync(
    index,
    JSON.stringify({ version: 1, game: { buildid: '7', gameData: 'e1' } })
  );
  await expect(
    cardArtStale(
      index,
      () => ({ buildid: '7' }),
      async () => 'e1'
    )
  ).resolves.toMatchObject({ stale: true });
});

test('a changed translation or missing locale triggers a backfill', async () => {
  const index = path.join(artDirectory([]), 'index.json');
  const run = () => ({ buildid: '7' });
  expect(
    (
      await cardArtStale(index, run, async (url) =>
        url.endsWith('.bytes') ? 'new' : 'e1'
      )
    ).stale
  ).toBe(true);
  const previous = JSON.parse(fs.readFileSync(index, 'utf8'));
  delete previous.text.zh;
  fs.writeFileSync(index, JSON.stringify(previous));
  expect((await cardArtStale(index, run, async () => 'e1')).stale).toBe(true);
});

test.each(['rage', 'prestige-broken'])(
  'missing %s triggers a rebuild and blocks publication',
  async (key) => {
    const dir = artDirectory([]);
    const file = path.join(dir, 'index.json');
    const index = JSON.parse(fs.readFileSync(file, 'utf8'));
    delete index.icons[key];
    fs.writeFileSync(file, JSON.stringify(index));
    const result = await cardArtStale(
      file,
      () => ({ buildid: '7' }),
      async () => 'e1'
    );
    expect(result.stale).toBe(true);
    await expect(publishCardArt(dir, memoryStore())).rejects.toThrow(
      'missing UI icons'
    );
  }
);

test('a missing packed texture prevents index replacement', async () => {
  const dir = artDirectory([]);
  fs.unlinkSync(
    path.join(
      dir,
      fs.readdirSync(dir).find((name) => name.startsWith('tex-'))!
    )
  );
  const store = memoryStore();
  await expect(publishCardArt(dir, store)).rejects.toThrow(
    'missing or corrupt'
  );
  expect(store.order).not.toContain('index.json');
});

test('an index missing Enchantment FX needs a refresh', async () => {
  const index = path.join(artDirectory([]), 'index.json');
  const previous = JSON.parse(fs.readFileSync(index, 'utf8'));
  delete previous.fx;
  fs.writeFileSync(index, JSON.stringify(previous));
  expect(
    (
      await cardArtStale(
        index,
        () => ({ buildid: '7' }),
        async () => 'e1'
      )
    ).stale
  ).toBe(true);
});

test('an unsupported index version needs a refresh and cannot replace the index', async () => {
  const index = path.join(artDirectory([]), 'index.json');
  const previous = JSON.parse(fs.readFileSync(index, 'utf8'));
  previous.version = 999;
  fs.writeFileSync(index, JSON.stringify(previous));
  const store = memoryStore();
  await expect(publishCardArt(path.dirname(index), store)).rejects.toThrow(
    'Invalid Card Catalog index'
  );
  expect(store.order).toEqual([]);
  expect(
    (
      await cardArtStale(
        index,
        () => ({ buildid: '7' }),
        async () => 'e1'
      )
    ).stale
  ).toBe(true);
});

test('a missing hero icon prevents index replacement', async () => {
  const dir = artDirectory([]);
  const index = JSON.parse(
    fs.readFileSync(path.join(dir, 'index.json'), 'utf8')
  );
  fs.unlinkSync(path.join(dir, index.heroes.Vanessa.portrait));
  const store = memoryStore();
  await expect(publishCardArt(dir, store)).rejects.toThrow(
    'missing or corrupt'
  );
  expect(store.order).not.toContain('index.json');
});

test('retired material and packed textures can resolve from an earlier immutable publish', async () => {
  const store = memoryStore();
  const dir = artDirectory([]);
  await publishCardArt(dir, store);
  for (const file of fs
    .readdirSync(dir)
    .filter((name) => name.startsWith('tex-') || name.startsWith('fx-')))
    fs.unlinkSync(path.join(dir, file));
  store.order.length = 0;
  await publishCardArt(dir, store);
  expect(
    store.order.some(
      (file) => file.startsWith('tex-') || file.startsWith('fx-')
    )
  ).toBe(false);
});

test('a retained encounter needs both layers before the index is replaced', async () => {
  const dir = artDirectory([]);
  const file = path.join(dir, 'index.json');
  const index = JSON.parse(fs.readFileSync(file, 'utf8'));
  const store = memoryStore();
  const layer = (bytes: string) => {
    const digest = createHash('sha256')
      .update(bytes)
      .digest('hex')
      .slice(0, 20);
    const filename = `${digest}.webp`;
    store.objects.set(filename, { bytes: Buffer.from(bytes), etag: digest });
    return filename;
  };
  const background = layer('retained scene background');
  const portrait = layer('retained character portrait');
  index.encounterArt = { retired: { background, portrait } };
  fs.writeFileSync(file, JSON.stringify(index));

  await expect(publishCardArt(dir, store)).resolves.toBe(16);
  expect(store.order.at(-1)).toBe('index.json');
  store.order.length = 0;
  store.objects.delete(portrait);
  await expect(publishCardArt(dir, store)).rejects.toThrow(portrait);
  expect(store.order).not.toContain('index.json');
});

test('encounterArt preserves optional boolean fullBleed and rejects non-boolean values', async () => {
  const dir = artDirectory([]);
  const file = path.join(dir, 'index.json');
  const index = JSON.parse(fs.readFileSync(file, 'utf8'));
  const store = memoryStore();
  const layer = (bytes: string) => {
    const digest = createHash('sha256')
      .update(bytes)
      .digest('hex')
      .slice(0, 20);
    const filename = `${digest}.webp`;
    store.objects.set(filename, { bytes: Buffer.from(bytes), etag: digest });
    return filename;
  };
  const background = layer('full bleed scene background');
  const portrait = layer('full bleed character portrait');
  index.encounterArt = {
    lord: { background, portrait, fullBleed: true }
  };
  fs.writeFileSync(file, JSON.stringify(index));

  await expect(publishCardArt(dir, store)).resolves.toBe(16);
  const published = JSON.parse(
    store.objects.get('index.json')!.bytes.toString('utf8')
  );
  expect(published.encounterArt.lord.fullBleed).toBe(true);

  index.encounterArt = {
    lord: { background, portrait, fullBleed: 'yes' }
  };
  fs.writeFileSync(file, JSON.stringify(index));
  await expect(publishCardArt(dir, store)).rejects.toThrow(
    'invalid encounter art layers: lord'
  );
});

test('socket layers share verified textures and publish before the index', async () => {
  const dir = artDirectory([]);
  const store = memoryStore();
  const write = (prefix: string, body: string, ext: string) => {
    const file =
      prefix +
      createHash('sha256').update(body).digest('hex').slice(0, 20) +
      ext;
    fs.writeFileSync(path.join(dir, file), body);
    return file;
  };
  const binding = (name: string) => ({
    file: write('tex-', name, '.webp'),
    size: [8, 8],
    wrap: [0, 0],
    filter: 1,
    mipCount: 1,
    colorSpace: 0,
    st: [1, 1, 0, 0]
  });
  const base = binding('base'),
    mask = binding('mask'),
    sprite = binding('sprite');
  const colors = {
    _Color: [1, 1, 1, 1],
    _OverlayColor1: [1, 1, 1, 1],
    _OverlayColor2: [1, 1, 1, 1],
    _EdgeColor: [0, 0, 0, 0],
    _BaseRemapRGBA: [1, 0, 0, 0],
    _Overlay1RemapRGBA: [1, 0, 0, 0],
    _Overlay2RemapRGBA: [1, 0, 0, 0],
    _Layer2ChannelMask: [1, 1, 1, 1]
  };
  const values = {
    _UPan: 0,
    _VPan: 0,
    _UScale: 0,
    _VScale: 0,
    _Overlay1UPan: 0,
    _Overlay1VPan: 0,
    _Overlay1UScale: 0,
    _Overlay1VScale: 0,
    _Overlay1UOffset: 0,
    _Overlay1VOffset: 0,
    _Layer2Cutoff: 0.4,
    _Layer2Feather: 0.4,
    _EdgeMaskUSize: 0.2,
    _EdgeMaskVSize: 0.2,
    _DistortionUPan: 0,
    _DistortionVPan: 0,
    _DistortionRotatorSpeed: 0,
    _DistortionInitialRotation: 0,
    _LocalVFXAlpha: 1
  };
  const size = {
    frameSize: [3.8, 3.5],
    particles: {
      rate: 5,
      lifetime: [2, 2.8],
      size: [1, 2],
      shapeScale: [1, 1],
      tiles: [3, 3],
      startColor: [1, 1, 1, 1],
      colorGradient: {
        colors: [[0, 1, 1, 1]],
        alphas: [[0, 1]]
      },
      sizeCurve: [[0, 1]],
      pivot: [0, 0.5]
    }
  };
  const descriptor = {
    version: 1,
    profile: 'layered-master-socket-v1',
    attribute: 'heated',
    frame: {
      blend: [1, 10],
      sortOrder: 0,
      keywords: [
        '_OVERLAY1_ON',
        '_OVERLAY2_ON',
        '_OVERLAY2BLENDMODE_ERODECHANNELONLY'
      ],
      colors,
      values,
      textures: {
        _MainTex: base,
        _OverlayTexture1: base,
        _OverlayTexture2: mask
      }
    },
    glow: {
      blend: [1, 10],
      sortOrder: 15,
      keywords: ['_OVERLAY1_ON'],
      colors,
      values,
      textures: { _MainTex: mask, _OverlayTexture1: mask }
    },
    particles: {
      blend: [5, 10],
      sortOrder: 5,
      keywords: ['_BASEDISTORTION_ON'],
      colors,
      values,
      textures: { _MainTex: sprite, _DistortionTexture: base }
    },
    sizes: { S: size, M: size, L: size }
  };
  const file = write('fx-', JSON.stringify(descriptor), '.json');
  const indexPath = path.join(dir, 'index.json');
  const index = JSON.parse(fs.readFileSync(indexPath, 'utf8'));
  const chilled = write(
    'fx-',
    JSON.stringify({ ...descriptor, attribute: 'chilled' }),
    '.json'
  );
  index.socketFx = { heated: file, chilled };
  fs.writeFileSync(indexPath, JSON.stringify(index));
  const previous = (phase: string) => {
    const result = spawnSync(
      'bun',
      [path.join(import.meta.dirname, 'card-art.ts'), phase, indexPath],
      { encoding: 'utf8' }
    );
    expect(result.status, result.stderr).toBe(0);
    return result.stdout.split('\n');
  };
  expect(previous('previous-files').slice(-2)).toEqual([file, chilled]);
  expect(previous('previous-textures')).toEqual([
    base.file,
    mask.file,
    sprite.file
  ]);
  await publishCardArt(dir, store);
  for (const name of [file, mask.file, base.file, sprite.file])
    expect(store.order.filter((item) => item === name)).toHaveLength(1);
  expect(store.order.at(-1)).toBe('index.json');
  fs.unlinkSync(path.join(dir, sprite.file));
  const empty = memoryStore();
  await expect(publishCardArt(dir, empty)).rejects.toThrow(
    'missing or corrupt'
  );
  expect(empty.order).not.toContain('index.json');
  index.socketFx = { chilled: file };
  fs.writeFileSync(indexPath, JSON.stringify(index));
  await expect(publishCardArt(dir, store)).rejects.toThrow('Invalid Socket FX');
});
