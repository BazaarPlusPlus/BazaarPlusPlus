// @vitest-environment jsdom

import { renderToString } from 'react-dom/server';
import { describe, expect, it } from 'vite-plus/test';
import { Board } from '../src/game/Board';
import {
  hasResolvedSocketLines,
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
    const goldOnlyLine = [
      {
        available: true,
        resolved: 'full' as const,
        tiers: ['Gold' as const],
        segments: [
          { text: 'Cooldown reduced by ' },
          { token: '{aura.0}', unit: 'percent' as const, tiers: { Gold: 10 } },
          { text: '%' }
        ]
      }
    ];
    expect(hasResolvedSocketLines(goldOnlyLine, 'Diamond')).toBe(true);
    expect(resolvedSocketTooltip(goldOnlyLine, 'Diamond')).toBe(
      'Cooldown reduced by 10%'
    );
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
    expect(html).toMatch(/♪\s*(?:<!-- -->)?A/);
    expect(html).not.toMatch(/♪\s*(?:<!-- -->)?♪/);
  });

  it('keeps the note badge legible with an attribute fallback icon', () => {
    const shield = socketEffectMeta(
      '38686c0c-ef93-4fb3-81ce-4f5f6d918f11',
      'en'
    )!;
    const html = renderToString(
      <Board
        cards={[
          { ...base, id: 'effect', slot: 1, size: 1, socketEffect: shield }
        ]}
        emptyLabel="Empty"
        missingLabel="Missing"
      />
    );
    expect(html).toContain('bpp-socket-effect-icon-fallback');
    expect(html).toContain('🛡');
    expect(html).toMatch(/♪\s*(?:<!-- -->)?D/);
  });

  it('does not duplicate the music glyph for a Tempo note fallback', () => {
    const tempo = socketEffectMeta(
      '681de13d-5388-4638-b2e7-20bc566fdda1',
      'en'
    )!;
    const html = renderToString(
      <Board
        cards={[
          { ...base, id: 'effect', slot: 1, size: 1, socketEffect: tempo }
        ]}
        emptyLabel="Empty"
        missingLabel="Missing"
      />
    );
    expect(html).toContain('↯');
    expect(html).not.toMatch(/♫\s*(?:<!-- -->)?♪/);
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

  it('keeps multiple effects in the same socket column', () => {
    const effects = knownSocketEffectIds.slice(0, 2).map((id, index) =>
      Object.assign({}, base, {
        id: `effect-${index}`,
        slot: 2,
        size: 1 as const,
        socketEffect: socketEffectMeta(id, 'en')!
      })
    );
    const html = renderToString(
      <Board
        cards={[]}
        socketEffects={effects}
        emptyLabel="Empty"
        missingLabel="Missing"
      />
    );
    expect((html.match(/class="bpp-socket-effect"/g) ?? []).length).toBe(2);
    expect(html.match(/class="bpp-board-socket-slot"/g)?.length).toBe(1);
  });
});
