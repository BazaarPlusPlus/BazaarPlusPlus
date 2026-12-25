import {
  CardTile,
  liveCardStats,
  useCardCatalog,
  type CardFrameMode
} from '@bazaarplusplus/ui/game';
import { LockKeyhole } from 'lucide-react';
import type { CSSProperties } from 'react';
import type { HistoryBattleCard } from '../../types/backend';

export function CardBoard({
  cards,
  frame,
  unlockedSocketsMask,
  ariaLabel,
  emptyLabel,
  className,
  style
}: {
  cards: (Omit<HistoryBattleCard, 'name'> & { name: string | null })[];
  frame: CardFrameMode;
  unlockedSocketsMask?: number | null;
  ariaLabel: string;
  emptyLabel?: string;
  className: string;
  style?: CSSProperties;
}) {
  const placements = cards.map((item) => {
    const size = item.size === 2 || item.size === 3 ? item.size : 1;
    return { ...item, size, slot: Math.min(item.slot ?? 0, 10 - size) };
  });
  const catalog = useCardCatalog();
  const zh = catalog.locale === 'zh';
  return (
    <section
      className={`bpp-board ${className}`}
      data-fx="1"
      aria-label={ariaLabel}
      style={style}
    >
      {Array.from({ length: 10 }, (_, slot) => {
        const occupied = placements.some(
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
      {placements.map((item) => {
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
                stats: liveCardStats(item.attributes),
                fx: card.fx,
                onOpen: undefined,
                preview: undefined
              }}
            />
          </div>
        );
      })}
      {!cards.length && emptyLabel && (
        <span className="bpp-board-empty">{emptyLabel}</span>
      )}
    </section>
  );
}
