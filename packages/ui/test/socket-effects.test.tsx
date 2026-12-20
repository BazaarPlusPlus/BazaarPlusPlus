// @vitest-environment jsdom

import { renderToString } from 'react-dom/server';
import { describe, expect, it } from 'vite-plus/test';
import { Board } from '../src/game/Board';
import {
  knownSocketEffectIds,
  resolvedSocketTooltip,
  socketEffectMeta
} from '../src/game/socket-effects';
import type { GameCard } from '../src/game/Card';

const base: Omit<GameCard, 'id'> = {
  name: 'Item',
  art: null,
  tier: 'Gold',
  tierLabel: 'Gold',
  enchant: null,
  enchantLabel: '',
  size: 2
};

describe('socket effects', () => {
  it('has resolved fallback titles and tooltip text for every known effect in both locales', () => {
    for (const id of knownSocketEffectIds) {
      for (const locale of ['en', 'zh'] as const) {
        const effect = socketEffectMeta(id, locale);
        expect(effect?.title).toBeTruthy();
        expect(effect?.tooltip).toBeTruthy();
        expect(effect?.tooltip).not.toMatch(/\{[^}]+\}/);
      }
    }
    expect(
      socketEffectMeta('c017c0dd-af3c-47e0-b510-3661d9dcd7f2', 'zh')?.title
    ).toBe('火位');
    expect(
      socketEffectMeta('d5515ae3-b98d-4272-8add-82f441969ffe', 'zh')?.title
    ).toBe('冰位');
  });

  it('keeps catalog keywords and resolved percentage values in compact tooltips', () => {
    expect(
      resolvedSocketTooltip(
        [
          {
            available: true,
            resolved: 'full',
            tiers: ['Gold'],
            segments: [
              { text: '此处的' },
              { keyword: 'Shield', label: '护盾' },
              { text: '物品冷却时间缩短 ' },
              {
                token: '{aura.0}',
                unit: 'percent',
                tiers: { Gold: 10 }
              },
              { text: '%' }
            ]
          }
        ],
        'Gold'
      )
    ).toBe('此处的护盾物品冷却时间缩短 10%');
  });

  it('renders effects below the board grid and excludes them from occupancy', () => {
    const effect = socketEffectMeta(knownSocketEffectIds[0], 'en')!;
    const html = renderToString(
      <Board
        cards={[
          { ...base, id: 'item', slot: 1, size: 2 },
          { ...base, id: 'effect', slot: 9, size: 1, socketEffect: effect }
        ]}
        emptyLabel="Empty"
        missingLabel="Missing"
      />
    );
    expect(html).toContain('bpp-board-socket-slot');
    expect(html).toContain('grid-column:10');
    expect(html).toContain('A Note');
    expect((html.match(/bpp-board-card/g) ?? []).length).toBe(1);
    expect(html).toContain('data-occupied="false"');
  });

  it('accepts explicit socketEffects while ignoring entries without metadata', () => {
    const effect = socketEffectMeta(knownSocketEffectIds[1], 'zh')!;
    const html = renderToString(
      <Board
        cards={[{ ...base, id: 'item', slot: 0, size: 2 }]}
        socketEffects={[
          { ...base, id: 'effect', slot: 0, size: 1, socketEffect: effect },
          { ...base, id: 'ignored', slot: 1, size: 1 }
        ]}
        emptyLabel="Empty"
        missingLabel="Missing"
      />
    );
    expect((html.match(/class="bpp-socket-effect"/g) ?? []).length).toBe(1);
    expect(html).toContain('音符 B（灼烧）');
  });
});
