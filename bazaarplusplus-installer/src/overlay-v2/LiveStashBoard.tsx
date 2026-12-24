import {
  CardTile,
  cardStatsFromAttributes,
  useCardCatalog,
  type CardFrameMode,
  type CardStats
} from '@bazaarplusplus/ui/game';
import { LockKeyhole } from 'lucide-react';
import type { OverlayCard, OverlayState } from './state';

export function liveStats(
  attributes: OverlayCard['attributes']
): CardStats | undefined {
  const stats = cardStatsFromAttributes(attributes);
  const max = attributes.AmmoMax;
  return max > 0
    ? { ...stats, ammo: { current: attributes.Ammo ?? max, max } }
    : stats;
}

export function CardBoard({
  cards,
  frame,
  unlockedSocketsMask,
  ariaLabel,
  emptyLabel,
  embedded = false
}: {
  cards: OverlayCard[];
  frame: CardFrameMode;
  unlockedSocketsMask?: number | null;
  ariaLabel: string;
  emptyLabel?: string;
  embedded?: boolean;
}) {
  const catalog = useCardCatalog();
  const zh = catalog.locale === 'zh';
  return (
    <section
      className={`bpp-board ${embedded ? 'v2-board-embedded' : 'v2-panel bpp-v2-board'}`}
      data-fx="1"
      aria-label={ariaLabel}
    >
      {Array.from({ length: 10 }, (_, slot) => {
        const occupied = cards.some(
          (card) => slot >= card.slot && slot < card.slot + card.size
        );
        const locked =
          unlockedSocketsMask != null &&
          (unlockedSocketsMask & (1 << slot)) === 0;
        return (
          <span
            key={slot}
            className="bpp-board-slot"
            data-occupied={occupied}
            data-locked={locked}
            aria-hidden="true"
            style={{ gridColumn: slot + 1 }}
          >
            {locked && !occupied && <LockKeyhole size={17} />}
          </span>
        );
      })}
      {cards.map((item) => {
        const card = catalog.card({
          templateId: item.template_id,
          instanceId: item.instance_id,
          size: item.size,
          tier: item.tier,
          enchant: item.enchant,
          name: item.name
        });
        return (
          <div
            key={item.instance_id}
            className={`bpp-board-card ${card.tier ? 'bpp-tier-' + card.tier.toLowerCase() : ''}`}
            style={{ gridColumn: `${item.slot + 1} / span ${item.size}` }}
          >
            <CardTile
              frame={frame}
              card={{
                ...card,
                name: zh && item.name_zh ? item.name_zh : card.name,
                stats: liveStats(item.attributes),
                fx: card.fx,
                onOpen: undefined,
                preview: undefined
              }}
            />
            <span className="bpp-board-span" aria-hidden="true" />
          </div>
        );
      })}
      {!cards.length && emptyLabel && (
        <span className="bpp-board-empty">{emptyLabel}</span>
      )}
    </section>
  );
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
          embedded
        />
      </div>
    </div>
  );
}
