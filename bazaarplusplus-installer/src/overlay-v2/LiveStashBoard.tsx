import { useCardCatalog, type CardFrameMode } from '@bazaarplusplus/ui/game';
import { CardBoard } from '../features/shared/CardBoard';
import type { OverlayState } from './state';

const STASH_SLOTS = 10;
// Item columns aim for the width of 8 of the 10 slots (cards 25% taller).
const STASH_ITEM_UNITS = 8;
// Empty or locked sockets never shrink below 30% of an item column.
const MIN_EMPTY_WEIGHT = 0.3;

/**
 * Empty and locked stash sockets carry no information on stream, so they
 * shrink to slim placeholders and hand their width to the items. Cards keep
 * a stable, taller height until the stash is nearly full.
 */
export function stashColumnTemplate(
  cards: OverlayState['stash_cards']
): string | undefined {
  const occupied = Array.from({ length: STASH_SLOTS }, () => false);
  for (const card of cards) {
    const size = card.size === 2 || card.size === 3 ? card.size : 1;
    const start = Math.min(card.slot ?? 0, STASH_SLOTS - size);
    for (let slot = start; slot < start + size; slot += 1) {
      occupied[slot] = true;
    }
  }
  const filled = occupied.filter(Boolean).length;
  const empty = STASH_SLOTS - filled;
  if (filled === 0 || empty === 0) return undefined;
  const weight = Math.min(
    1,
    Math.max(MIN_EMPTY_WEIGHT, (STASH_ITEM_UNITS - filled) / empty)
  );
  const emptyColumn = `minmax(0, ${Math.round(weight * 1000) / 1000}fr)`;
  return occupied
    .map((isFilled) => (isFilled ? 'minmax(0, 1fr)' : emptyColumn))
    .join(' ');
}

export function LiveStashBoard({
  state,
  frame
}: {
  state: OverlayState;
  frame: CardFrameMode;
}) {
  const catalog = useCardCatalog();
  const zh = catalog.locale === 'zh';
  const { stash_cards: cards, unlocked_stash_sockets_mask: mask } = state;
  if (!state.stash_available || mask == null) {
    return (
      <div className="v2-empty-state">
        <p className="v2-empty-detail">
          {zh ? '等待背包数据…' : 'Waiting for stash…'}
        </p>
      </div>
    );
  }
  const columns = stashColumnTemplate(cards);
  return (
    <div className="v2-panel v2-current-row v2-stash-row">
      <div className="v2-rail" aria-hidden="true">
        <span className="v2-rail-label v2-rail-vertical">STASH</span>
      </div>
      <div className="v2-current-main">
        <CardBoard
          cards={cards}
          frame={frame}
          unlockedSocketsMask={mask}
          ariaLabel={zh ? '背包' : 'Stash'}
          emptyLabel={zh ? '背包为空' : 'Empty stash'}
          className={`v2-board-embedded${columns ? ' v2-stash-compact' : ''}`}
          style={columns ? { gridTemplateColumns: columns } : undefined}
        />
      </div>
    </div>
  );
}
