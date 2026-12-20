// @vitest-environment jsdom

import { renderToString } from 'react-dom/server';
import { describe, expect, it } from 'vite-plus/test';
import { Board } from '../src/game/Board';
import {
  knownSocketEffectIds,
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
});
