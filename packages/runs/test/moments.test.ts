import { expect, test } from 'vite-plus/test';
import { projectDecisions } from '../message-stream/project';
import { MessageStream } from '../message-stream/stream';
import {
  command,
  enumValue,
  eventTag,
  gameSim,
  message,
  SCHEMA
} from './fixtures/game-messages';
import { encodeMessagePack } from './fixtures/encode';

const template = 'aaaaaaaa-0000-0000-0000-000000000001';
const replacement = 'bbbbbbbb-0000-0000-0000-000000000002';
const player = enumValue('ECombatantId', 'Player'),
  hand = enumValue('EInventorySection', 'Hand'),
  stash = enumValue('EInventorySection', 'Stash'),
  item = enumValue('ECardType', 'Item');
const original = [
  'a',
  template,
  new Map(),
  enumValue('EEnchantmentType', 'Fiery'),
  [],
  [],
  [],
  enumValue('ETier', 'Gold'),
  item,
  enumValue('ECardSize', 'Small'),
  player,
  1,
  hand
];
function baseline(cards: unknown) {
  return encodeMessagePack([
    4,
    [
      [
        null,
        null,
        [
          enumValue('EHero', 'Vanessa'),
          new Map([[enumValue('EPlayerAttributeType', 'Gold'), 7]])
        ],
        cards
      ],
      'sync'
    ]
  ]);
}
async function replay(responses: Uint8Array[]) {
  const frames = responses.flatMap((bytes, i) => [
    command(2 * i + 1, 'SendMoveItem'),
    message(2 * i + 2, bytes, 2 * i + 1)
  ]);
  const path = await projectDecisions(
    new MessageStream(frames, SCHEMA, 'desktop'),
    [],
    0
  );
  return [...path.moments.values()].map((m) => m.snapshot);
}
const event = (name: string, args: unknown[]) =>
  gameSim({ events: [[eventTag(name), args]] });

test('a truncated placement cannot establish inventory, while observed totals and a later complete sync survive', async () => {
  const [partial, unreadable, empty, complete] = await replay([
    baseline([original.slice(0, 10)]),
    baseline(42),
    baseline([]),
    baseline([original])
  ]);
  expect(partial).toMatchObject({
    board: null,
    stash: null,
    skills: null,
    gold: 7
  });
  expect(unreadable).toMatchObject({
    board: null,
    stash: null,
    skills: null,
    gold: 7
  });
  expect(empty).toMatchObject({ board: [], stash: [], skills: [] });
  expect(complete?.board).toHaveLength(1);
});

test('an incomplete socket effect is ignored without invalidating a valid item board', async () => {
  const socket: unknown[] = [...original];
  socket[0] = 'socket';
  socket[1] = 'c017c0dd-af3c-47e0-b510-3661d9dcd7f2';
  socket[8] = enumValue('ECardType', 'SocketEffect');
  socket[9] = null;
  socket[12] = null;
  const [snapshot] = await replay([baseline([original, socket])]);
  expect(snapshot?.board).toHaveLength(1);
  expect(snapshot?.board?.[0].instanceId).toBe('a');
});

test('a size-less Hand socket effect defaults to one slot in sync and spawn updates', async () => {
  const socket: unknown[] = [...original];
  socket[0] = 'socket';
  socket[1] = 'c017c0dd-af3c-47e0-b510-3661d9dcd7f2';
  socket[8] = enumValue('ECardType', 'SocketEffect');
  socket[9] = null;
  socket[10] = player;
  socket[11] = 3;
  socket[12] = hand;
  const [sync] = await replay([baseline([socket])]);
  expect(sync?.board).toContainEqual(
    expect.objectContaining({
      instanceId: 'socket',
      size: 1,
      slot: 3,
      type: 'SocketEffect'
    })
  );

  const [, spawned] = await replay([
    baseline([]),
    gameSim({
      events: [
        [
          eventTag('GameSimEventCardSpawned'),
          [
            'socket',
            'c017c0dd-af3c-47e0-b510-3661d9dcd7f2',
            enumValue('ECardType', 'SocketEffect'),
            player,
            hand,
            enumValue('EContainerSocketId', 'Socket_3')
          ]
        ]
      ]
    })
  ]);
  expect(spawned?.board).toContainEqual(
    expect.objectContaining({
      instanceId: 'socket',
      size: 1,
      slot: 3,
      type: 'SocketEffect'
    })
  );
});

test('move to stash socket zero, same-instance transform, reversion and disposal retain only observed facts', async () => {
  const record = ['a', template, item, player, stash, 0];
  const [start, moved, transformed, reverted, normal, disposed, sparse] =
    await replay([
      baseline([original]),
      event('GameSimEventCardMoved', ['a', player, stash, 0]),
      event('GameSimEventCardTransformed', [
        'exec',
        'a',
        [['a', replacement, item, player, stash, 0]]
      ]),
      event('GameSimEventCardTransformReverted', [record, ['a']]),
      event('GameSimEventCardEnchanted', ['a', null, true]),
      event('GameSimEventCardDisposed', ['a', 0]),
      gameSim({ prices: { a: 4 } })
    ]);
  expect(start?.board?.[0]).toMatchObject({ slot: 1, tier: 'Gold' });
  expect(moved?.board).toEqual([]);
  expect(moved?.stash?.[0]).toMatchObject({ slot: 0, enchant: 'Fiery' });
  expect(transformed?.stash).toBeNull();
  expect(reverted?.stash?.[0]).toMatchObject({
    slot: 0,
    size: 1,
    templateId: template,
    tier: 'Gold',
    enchant: 'Fiery'
  });
  expect(normal?.stash?.[0].enchant).toBeNull();
  expect(disposed?.stash).toEqual([]);
  expect(sparse?.stash).toBe(disposed?.stash);
});

test('skills follow observed acquisition order and exclude an opponent equip', async () => {
  const skill = (id: string) =>
    [
      ...original.slice(0, 8),
      enumValue('ECardType', 'Skill'),
      original[9],
      null,
      null,
      null
    ].map((value, i) => (i === 0 ? id : value));
  const [, first, second, opponent] = await replay([
    baseline([skill('a'), skill('b'), skill('c')]),
    event('GameSimEventPlayerSkillEquipped', ['b', player]),
    event('GameSimEventPlayerSkillEquipped', ['a', player]),
    event('GameSimEventPlayerSkillEquipped', [
      'c',
      enumValue('ECombatantId', 'Opponent')
    ])
  ]);
  expect(first?.skills?.map((c) => c.instanceId)).toEqual(['b']);
  expect(second?.skills?.map((c) => c.instanceId)).toEqual(['b', 'a']);
  expect(opponent?.skills).toBe(second?.skills);
});

test('skill chips freeze the observed size across sparse updates and template replacement', async () => {
  const skill = enumValue('ECardType', 'Skill');
  const [sync, resized, sparse, replaced] = await replay([
    baseline([[...original.slice(0, 8), skill, ...original.slice(9)]]),
    gameSim({ sizes: { a: 'Large' } }),
    gameSim({ prices: { a: 4 } }),
    event('GameSimEventCardDealt', ['a', replacement, skill])
  ]);
  expect(
    [sync, resized, sparse, replaced].map((s) => s?.skills?.[0]?.size)
  ).toEqual([1, 3, 3, null]);
});
