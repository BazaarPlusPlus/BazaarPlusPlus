import { describe, expect, it } from 'vite-plus/test';
import {
  groupVisitsByDay,
  playbackSteps,
  projectDayViews,
  recordedEnchantment,
  tierRank
} from '../src/game/replay-projection';
import type { ReplayBattle } from '../src/game/Decisions';
import type {
  ReplayCardRef,
  ReplayStep,
  ReplayVisit
} from '../src/game/replay-types';

const card = (
  instanceId: string,
  tier: string | null = 'Bronze',
  enchant: string | null = null
): ReplayCardRef => ({
  instanceId,
  templateId: `tpl-${instanceId}`,
  type: 'Item',
  tier,
  enchant,
  size: 1,
  tag: null,
  price: null
});

const socket = (instanceId: string): ReplayCardRef => ({
  ...card(instanceId),
  type: 'SocketEffect',
  templateId: '38686c0c-ef93-4fb3-81ce-4f5f6d918f11'
});

const step = (overrides: Partial<ReplayStep> = {}): ReplayStep => ({
  seq: 0,
  verb: 'bought',
  count: 1,
  card: null,
  result: null,
  status: null,
  amount: null,
  moment: null,
  ...overrides
});

const visit = (
  order: number,
  day: number | null,
  kind: ReplayVisit['visit']['kind'],
  steps: ReplayStep[],
  battleId: string | null = null
): ReplayVisit => ({
  visit: {
    order,
    day,
    hour: 1,
    kind,
    encounter: null,
    battleId,
    gold: null,
    health: null,
    gap: false
  },
  steps
});

describe('replay-projection', () => {
  it('ranks card tiers in ascending order', () => {
    expect(tierRank(null)).toBe(-1);
    expect(tierRank('Bronze')).toBe(0);
    expect(tierRank('Silver')).toBe(1);
    expect(tierRank('Gold')).toBe(2);
    expect(tierRank('Diamond')).toBe(3);
    expect(tierRank('Legendary')).toBe(4);
  });

  it('groups visits by day and attaches null-day visits to adjacent days', () => {
    expect(groupVisitsByDay([visit(0, null, 'event', [])])).toBeNull();
    const groups = groupVisitsByDay([
      visit(0, null, 'event', []),
      visit(1, 1, 'shop', []),
      visit(2, null, 'pvp', []),
      visit(3, 2, 'shop', [])
    ]);
    expect(groups).toEqual([
      { day: 1, visitIndices: [0, 1, 2] },
      { day: 2, visitIndices: [3] }
    ]);
  });

  it('strips redundant pre-battle PvP choose steps in playbackSteps', () => {
    const pvp = visit(0, 1, 'pvp', [
      step({
        verb: 'chose',
        card: { ...card('pvp-enc'), type: 'PvpEncounter' }
      }),
      step({ verb: 'pvp', status: null })
    ]);
    expect(playbackSteps(pvp)).toHaveLength(1);
    expect(playbackSteps(pvp)[0]?.verb).toBe('pvp');
  });

  it('detects recorded enchantments from step result or snapshot delta', () => {
    const before = card('c1', 'Gold', null);
    const fromResult = recordedEnchantment(
      step({ verb: 'enchanted', card: before, result: 'Fiery' })
    );
    expect(fromResult?.enchant).toBe('Fiery');

    const fromSnapshot = recordedEnchantment(
      step({
        verb: 'enchanted',
        card: before,
        moment: {
          responseSeq: 1,
          snapshot: {
            board: [{ ...card('c1', 'Gold', 'Toxic'), slot: 0, size: 1 }],
            stash: [],
            skills: [],
            gold: 10,
            health: 200,
            level: 3
          },
          encounter: null,
          offer: null,
          chosen: null
        }
      })
    );
    expect(fromSnapshot?.enchant).toBe('Toxic');
  });

  it('projects day W-L records and board/skill/enchantment diffs across days', () => {
    const day1 = visit(
      0,
      1,
      'pvp',
      [
        step({
          verb: 'pvp',
          moment: {
            responseSeq: 1,
            snapshot: {
              board: [
                { ...card('a', 'Bronze'), slot: 0, size: 1 },
                { ...socket('se-day-1'), slot: 0, size: 1 }
              ],
              stash: [],
              skills: [card('sk1', 'Bronze')],
              gold: 5,
              health: 150,
              level: 2
            },
            encounter: null,
            offer: null,
            chosen: null
          }
        })
      ],
      'b1'
    );
    const day2 = visit(
      1,
      2,
      'pvp',
      [
        step({
          verb: 'pvp',
          moment: {
            responseSeq: 1,
            snapshot: {
              board: [
                { ...card('a', 'Silver', 'Shiny'), slot: 0, size: 1 },
                { ...card('b', 'Bronze'), slot: 1, size: 1 },
                { ...socket('se-day-2'), slot: 0, size: 1 }
              ],
              stash: [],
              skills: [card('sk1', 'Bronze'), card('sk2', 'Silver')],
              gold: 8,
              health: 220,
              level: 4
            },
            encounter: null,
            offer: null,
            chosen: null
          }
        })
      ],
      'b2'
    );

    const battles = new Map<string, ReplayBattle>([
      [
        'b1',
        {
          encounterId: null,
          opponentHero: 'Vanessa',
          pvp: true,
          outcome: 'win'
        }
      ],
      [
        'b2',
        {
          encounterId: null,
          opponentHero: 'Dooley',
          pvp: true,
          outcome: 'loss'
        }
      ]
    ]);

    const projected = projectDayViews([day1, day2], battles)!;
    expect(projected).toHaveLength(2);
    expect(projected[0]?.record).toBe('1–0');
    expect(projected[0]?.skills.map((s) => s.instanceId)).toEqual(['sk1']);

    expect(projected[1]?.record).toBe('1–1');
    expect(projected[1]?.added.map((c) => c.instanceId)).toEqual(['b']);
    expect(projected[1]?.upgraded.map((c) => c.instanceId)).toEqual(['a']);
    expect(projected[1]?.enchanted.map((c) => c.instanceId)).toEqual(['a']);
    expect(projected[1]?.skills.map((s) => s.instanceId)).toEqual(['sk2']);
    expect(projected[1]?.removed).toEqual([]);
  });
});
