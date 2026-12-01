import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { join } from 'node:path';
import type {
  CardFilterMeta,
  EncounterDefinition,
  ReplayBattle,
  ReplayCardRef,
  ReplayVisit
} from '@bazaarplusplus/ui/game';
import type { FxMaterial } from '../../packages/ui/src/game/enchantment-fx/program';
import type { CardDefinition } from '../../packages/ui/src/game/CardDetail';
import run from '../src/demo-data/run.json';
import replayFixture from '../src/demo-data/replay.json';
import { cardTiers } from '../../packages/ui/src/game/types';
import { publishedCardSource } from '../../packages/ui/src/game/catalog';
import { encounters } from '../src/demo-data/encounters';

const origin = publishedCardSource.base;
// The specs serve this directory in place of the published set.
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
const index = JSON.parse(raw.toString()) as {
  version: number;
  cards: Files;
  fx?: Files;
  game: unknown;
  text: Files;
  encounters?: Files;
  names: Files;
  icons?: Files;
  cardChrome?: Files;
  heroes?: Record<string, { portrait?: string; emblem?: string }>;
  encounterArt?: Record<
    string,
    { background: string; portrait: string; fullBleed?: boolean }
  >;
};
const { fx: fxIndex, icons, cardChrome, heroes } = index;
if (!fxIndex || !Object.keys(fxIndex).length)
  throw new Error('Card Art index has no Enchantment FX');
if (index.version < 4 || !icons || !heroes)
  throw new Error(
    'Use a v4 Card Catalog, or pass a local v4 export directory.'
  );
if (!cardChrome || !Object.keys(cardChrome).length)
  throw new Error(
    'The Card Catalog is missing cardChrome; pass a local export directory built with cardChrome.'
  );
if (Object.values(heroes).some(({ portrait, emblem }) => !portrait || !emblem))
  throw new Error('The Card Catalog is missing hero portraits or emblems.');
const zh = JSON.parse((await fetchFile(index.text.zh)).toString()) as Text;
const en = JSON.parse((await fetchFile(index.text.en)).toString()) as Text;
type EncountersPayload = {
  version: number;
  locale: string;
  cardMeta?: Record<string, CardFilterMeta>;
  encounters: Record<string, EncounterDefinition>;
};
const encZh = index.encounters?.zh
  ? (JSON.parse(
      (await fetchFile(index.encounters.zh)).toString()
    ) as EncountersPayload)
  : null;
const encEn = index.encounters?.en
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
// One real skill per starting tier for the skill strip.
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

// Collect every catalog entry the shared replay can ask for, including offers.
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
    if (ref.enchant && fxIndex?.[id]) fxIds.add(id);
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
      if (item.enchant && fxIndex?.[id]) fxIds.add(id);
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
const encounterArt = subset(index.encounterArt ?? {}, catalogIds);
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
  if (hero.portrait) files.add(hero.portrait);
  if (hero.emblem) files.add(hero.emblem);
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

function pinText(locale: 'en' | 'zh', text: Text) {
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
    version: 2,
    cards: localized,
    enchantments,
    names: subset(text.names ?? {}, catalogIds),
    tagLabels: text.tagLabels
  });
  const digest = createHash('sha256').update(data).digest('hex').slice(0, 20);
  const file = `text-${locale}-${digest}.json`;
  writeFileSync(dir + file, data);
  return file;
}

function pinEncounters(locale: 'en' | 'zh', payload: EncountersPayload) {
  const data = JSON.stringify({
    version: 1,
    locale,
    cardMeta: subset(payload.cardMeta ?? {}, catalogIds),
    encounters: subset(payload.encounters, catalogIds)
  });
  const digest = createHash('sha256').update(data).digest('hex').slice(0, 20);
  const file = `encounters-${locale}-${digest}.json`;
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
// Definitions for every pinned card and skill: the detail demo and the hover previews read them.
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
