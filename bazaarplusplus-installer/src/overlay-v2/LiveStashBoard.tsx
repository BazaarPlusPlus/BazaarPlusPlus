import {
  CardTile,
  cardStatsFromAttributes,
  useCardCatalog,
  type CardStats
} from '@bazaarplusplus/ui/game';
import { LockKeyhole } from 'lucide-react';
import type { OverlayOptions } from './options';
import type { OverlayState, StashCard } from './state';

export function liveStats(
  attributes: StashCard['attributes']
): CardStats | undefined {
  const stats = cardStatsFromAttributes(attributes);
  const max = attributes.AmmoMax;
  return max > 0
    ? { ...stats, ammo: { current: attributes.Ammo ?? max, max } }
    : stats;
}

export function LiveStashBoard({
  state,
  options
}: {
  state: OverlayState;
  options: OverlayOptions;
}) {
  const catalog = useCardCatalog();
  const zh = catalog.locale === 'zh';
  const { stash_cards: cards, unlocked_stash_sockets_mask: mask } = state;
  if (!state.stash_available || mask == null) {
    return (
      <div className="glass notice">
        {zh ? '等待背包数据…' : 'Waiting for stash…'}
      </div>
    );
  }
  return (
    <section
      className="glass bpp-board"
      data-fx={options.fx}
      aria-label={zh ? '背包' : 'Stash'}
    >
      {Array.from({ length: 10 }, (_, slot) => {
        const occupied = cards.some(
          (card) => slot >= card.slot && slot < card.slot + card.size
        );
        const locked = (mask & (1 << slot)) === 0;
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
              frame={options.frame}
              card={{
                ...card,
                name: zh && item.name_zh ? item.name_zh : card.name,
                stats: liveStats(item.attributes),
                fx: options.fx === '1' ? card.fx : undefined,
                onOpen: undefined,
                preview: undefined
              }}
            />
            <span className="bpp-board-span" aria-hidden="true" />
          </div>
        );
      })}
      {!cards.length && (
        <span className="bpp-board-empty">
          {zh ? '背包为空' : 'Empty stash'}
        </span>
      )}
    </section>
  );
}
