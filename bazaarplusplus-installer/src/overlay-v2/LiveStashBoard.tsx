import { useCardCatalog, type CardFrameMode } from '@bazaarplusplus/ui/game';
import { CardBoard } from '../features/shared/CardBoard';
import type { OverlayState } from './state';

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
          showStats={false}
          ariaLabel={zh ? '背包' : 'Stash'}
          emptyLabel={zh ? '背包为空' : 'Empty stash'}
          className="v2-board-embedded"
        />
      </div>
    </div>
  );
}
