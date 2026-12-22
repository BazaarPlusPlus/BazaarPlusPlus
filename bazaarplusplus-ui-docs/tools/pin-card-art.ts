import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { join } from 'node:path';
import {
  cardTiers,
  type CardDefinition,
  type CardFilterMeta,
  type EncounterDefinition,
  type FxMaterial,
  type ReplayBattle,
  type ReplayCardRef,
  type ReplayVisit
} from '@bazaarplusplus/ui/game';
import {
  catalogVersions,
  localeFileName,
  publishedCardSource,
  readCatalogExport,
  readSocketFx,
  type CatalogLocale
} from '@bazaarplusplus/ui/catalog';
import run from '../src/demo-data/run.json';
import replayFixture from '../src/demo-data/replay.json';
import { encounters } from '../src/demo-data/encounters';

const origin = publishedCardSource.base;
const dir = 'e2e/fixtures/card-art/';
const local = process.argv[2];
async function fetchFile(name: string) {
  if (local) return readFileSync(join(local, name));
  const response = await fetch(origin + name);
  if (!response.ok) throw new Error(name + ' ' + response.status);
  return Buffer.from(await response.arrayBuffer());
}
const raw = await fetchFile('index.json');
type Files = Record<string, string>;
type Text = {
  cards: Record<
    string,
    Omit<CardDefinition, 'enchantments'> & {
      type: string;
      enchantments: Record<string, number>;
    }
  >;
  enchantments: CardDefinition['enchantments'][string][];
  names?: Files;
  tagLabels: Files;
};
// Card Text stores each distinct enchantment once; a card names it by position.
function definition(text: Text, id: string): CardDefinition {
  const card = text.cards[id];
  return {
    ...card,
    enchantments: Object.fromEntries(
      Object.entries(card.enchantments).map(([name, at]) => [
        name,
        text.enchantments[at]
      ])
    )
  };
}
const index = readCatalogExport(JSON.parse(raw.toString()));
const { fx: fxIndex, icons, cardChrome, heroes } = index;
const zh = JSON.parse((await fetchFile(index.text.zh)).toString()) as Text;
const en = JSON.parse((await fetchFile(index.text.en)).toString()) as Text;
type EncountersPayload = {
  version: number;
  locale: string;
  cardMeta?: Record<string, CardFilterMeta>;
  encounters: Record<string, EncounterDefinition>;
};
const encZh = index.encounters.zh
  ? (JSON.parse(
      (await fetchFile(index.encounters.zh)).toString()
    ) as EncountersPayload)
  : null;
const encEn = index.encounters.en
  ? (JSON.parse(
      (await fetchFile(index.encounters.en)).toString()
    ) as EncountersPayload)
  : null;
const items = Object.keys(fxIndex)
  .sort()
  .filter(
    (id) =>
      zh.cards[id]?.type === 'Item' &&
      zh.cards[id].title &&
      en.cards[id]?.title &&
      index.cards[id]
  );
const ids = new Set(run.moments.map((m) => m.card));
for (const tier of cardTiers)
  for (const size of ['Small', 'Medium', 'Large']) {
    const match = items.find(
      (id) => zh.cards[id].startingTier === tier && zh.cards[id].size === size
    );
    if (match) ids.add(match);
  }
for (const id of items) {
  if (ids.size >= 16) break;
  ids.add(id);
}
mkdirSync(dir, { recursive: true });
const cards = [];
const detailId = [...ids][0];
for (const id of ids) {
  cards.push({
    id,
    file: index.cards[id],
    fx: fxIndex[id],
    zh: zh.cards[id].title,
    en: en.cards[id].title,
    size: zh.cards[id].size,
    tier: zh.cards[id].startingTier
  });
}
const skillIds = Object.keys(index.cards).sort();
const skills = cardTiers.flatMap((tier) => {
  const id = skillIds.find(
    (candidate) =>
      zh.cards[candidate]?.type === 'Skill' &&
      zh.cards[candidate].startingTier === tier &&
      zh.cards[candidate].title &&
      en.cards[candidate]?.title
  );
  if (!id) return [];
  return [
    {
      id,
      file: index.cards[id],
      zh: zh.cards[id].title,
      en: en.cards[id].title,
      tier
    }
  ];
});

const catalogIds = new Set([
  ...ids,
  ...skills.map((skill) => skill.id),
  ...encounters.map(({ templateId }) => templateId)
]);
const fxIds = new Set(ids);
function pinRefs(refs: readonly (ReplayCardRef | null)[] | null | undefined) {
  for (const ref of refs ?? []) {
    if (!ref?.templateId) continue;
    const id = ref.templateId.toLowerCase();
    catalogIds.add(id);
    if (ref.enchant && fxIndex[id]) fxIds.add(id);
  }
}
for (const { visit, steps } of replayFixture.replay as ReplayVisit[]) {
  pinRefs([visit.encounter]);
  pinRefs(visit.remaining);
  for (const { card, moment } of steps) {
    pinRefs([card, moment?.encounter ?? null]);
    pinRefs(moment?.offer);
    pinRefs(moment?.snapshot?.board);
    pinRefs(moment?.snapshot?.stash);
    pinRefs(moment?.snapshot?.skills);
  }
}
for (const [, battle] of replayFixture.battles as [string, ReplayBattle][]) {
  if (battle.encounterId) catalogIds.add(battle.encounterId.toLowerCase());
  pinRefs(battle.playerBoard);
  pinRefs(battle.playerSkills);
  pinRefs(battle.opponentBoard);
  pinRefs(battle.opponentSkills);
}
if (encZh) {
  for (const { templateId } of encounters) {
    const def = encZh.encounters[templateId.toLowerCase()];
    if (!def) continue;
    for (const item of def.monster?.board ?? []) {
      const id = item.templateId.toLowerCase();
      catalogIds.add(id);
      if (item.enchant && fxIndex[id]) fxIds.add(id);
    }
    for (const skill of def.monster?.skills ?? []) {
      catalogIds.add(skill.templateId.toLowerCase());
    }
    for (const opt of def.options ?? []) {
      catalogIds.add(opt.id.toLowerCase());
      if (opt.nextEncounterId)
        catalogIds.add(opt.nextEncounterId.toLowerCase());
    }
    for (const spawnId of def.spawns ?? []) {
      catalogIds.add(spawnId.toLowerCase());
    }
  }
}

function subset<T>(map: Record<string, T>, keys: Iterable<string>) {
  return Object.fromEntries(
    [...keys]
      .sort()
      .filter((key) => map[key])
      .map((key) => [key, map[key]])
  );
}

const art = subset(index.cards, catalogIds);
const fx = subset(fxIndex, fxIds);
const encounterArt = subset(index.encounterArt, catalogIds);
const files = new Set([
  ...Object.values(art),
  ...Object.values(icons),
  ...Object.values(cardChrome)
]);
for (const { background, portrait } of Object.values(encounterArt)) {
  files.add(background);
  files.add(portrait);
}
for (const hero of Object.values(heroes)) {
  files.add(hero.portrait);
  files.add(hero.emblem);
}
for (const file of new Set(Object.values(fx))) {
  // Keep at most one descriptor download in flight.
  // oxlint-disable-next-line no-await-in-loop
  const material = await fetchFile(file);
  writeFileSync(dir + file, material);
  const descriptor = JSON.parse(material.toString()) as FxMaterial;
  for (const texture of Object.values(descriptor.textures)) {
    if (texture.file) files.add(texture.file);
  }
}
await Promise.all(
  Object.entries(index.socketFx).map(async ([attribute, file]) => {
    const material = await fetchFile(file);
    const descriptor = readSocketFx(JSON.parse(material.toString()), attribute);
    writeFileSync(dir + file, material);
    for (const layer of [
      descriptor.frame,
      descriptor.glow,
      descriptor.particles
    ]) {
      for (const texture of Object.values(layer.textures))
        if (texture) files.add(texture.file);
    }
  })
);
const names = [...files].sort();
for (let i = 0; i < names.length; i += 6)
  // Keep at most six asset downloads in flight.
  // oxlint-disable-next-line no-await-in-loop
  await Promise.all(
    names
      .slice(i, i + 6)
      .map(async (name) => writeFileSync(dir + name, await fetchFile(name)))
  );
writeFileSync(
  'src/demo-data/card-art.json',
  JSON.stringify(
    {
      origin: local ? 'local-card-catalog' : origin,
      indexSha256: createHash('sha256').update(raw).digest('hex'),
      game: index.game,
      text: index.text,
      cards,
      skills,
      icons: Object.keys(icons).sort(),
      heroes: Object.fromEntries(
        Object.entries(heroes).map(([hero, variants]) => [
          hero,
          Object.keys(variants).sort()
        ])
      ),
      textures: names
    },
    null,
    2
  ) + '\n'
);

function pinText(locale: CatalogLocale, text: Text) {
  const localized: Text['cards'] = {};
  const enchantments: Text['enchantments'] = [];
  const positions = new Map<number, number>();
  for (const id of [...catalogIds].sort()) {
    const card = text.cards[id];
    if (!card) continue;
    const effects: Record<string, number> = {};
    for (const [name, previous] of Object.entries(card.enchantments)) {
      let position = positions.get(previous);
      if (position === undefined) {
        position = enchantments.length;
        positions.set(previous, position);
        enchantments.push(text.enchantments[previous]);
      }
      effects[name] = position;
    }
    localized[id] = { ...card, enchantments: effects };
  }
  const data = JSON.stringify({
    version: catalogVersions.text,
    cards: localized,
    enchantments,
    names: subset(text.names ?? {}, catalogIds),
    tagLabels: text.tagLabels
  });
  const file = localeFileName(
    'text',
    locale,
    createHash('sha256').update(data).digest('hex')
  );
  writeFileSync(dir + file, data);
  return file;
}

function pinEncounters(locale: CatalogLocale, payload: EncountersPayload) {
  const data = JSON.stringify({
    version: catalogVersions.encounters,
    locale,
    cardMeta: subset(payload.cardMeta ?? {}, catalogIds),
    encounters: subset(payload.encounters, catalogIds)
  });
  const file = localeFileName(
    'encounters',
    locale,
    createHash('sha256').update(data).digest('hex')
  );
  writeFileSync(dir + file, data);
  return file;
}

const pinnedEncounters =
  encEn && encZh
    ? { en: pinEncounters('en', encEn), zh: pinEncounters('zh', encZh) }
    : undefined;

writeFileSync(
  dir + 'index.json',
  JSON.stringify(
    {
      version: index.version,
      game: index.game,
      cards: art,
      encounterArt,
      names: subset(index.names, catalogIds),
      fx,
      ...(Object.keys(index.socketFx).length
        ? { socketFx: index.socketFx }
        : {}),
      icons,
      cardChrome,
      heroes,
      text: { en: pinText('en', en), zh: pinText('zh', zh) },
      ...(pinnedEncounters ? { encounters: pinnedEncounters } : {})
    },
    null,
    2
  ) + '\n'
);
writeFileSync(
  'src/demo-data/definition.json',
  JSON.stringify(
    {
      id: detailId,
      tags: { zh: zh.tagLabels, en: en.tagLabels },
      cards: Object.fromEntries(
        [...ids, ...skills.map((s) => s.id)].map((id) => [
          id,
          { zh: definition(zh, id), en: definition(en, id) }
        ])
      )
    },
    null,
    2
  ) + '\n'
);
