import { cx } from '../cx';
import {
  CardSocketFx,
  CardTile,
  SkillTile,
  SocketEffectBadge,
  tierClass,
  type GameCard
} from './Card';
import { cardTiers, type CardFrameMode, type CardSize } from './types';

const slotCount = 10;

type Skill = GameCard & { id: string };
type BoardCard = Skill & { slot: number | null; size: CardSize };
type Observation<T> = {
  cards: readonly T[] | null;
  missingLabel: string;
  emptyLabel: string;
};

export function Board({
  cards,
  socketEffects,
  emptyLabel,
  missingLabel,
  frame = 'auto',
  className
}: Observation<BoardCard> & {
  socketEffects?: readonly BoardCard[] | null;
  frame?: CardFrameMode;
  className?: string;
}) {
  if (!cards)
    return (
      <div className={cx('bpp-board-state', className)}>{missingLabel}</div>
    );
  const itemCards = cards.filter((card) => !card.socketEffect);
  const effectCards = [
    ...cards.filter((card) => card.socketEffect),
    ...(socketEffects ?? []).filter((card) => card.socketEffect)
  ].filter(
    (card, index, all) =>
      all.findIndex((entry) => entry.id === card.id) === index
  );
  const bySlot = Array.from({ length: slotCount }, (_, slot) =>
    effectCards.filter((card) => card.slot === slot)
  );
  const placements = itemCards.map(({ socketFx: override, ...card }) => {
    const span = Math.min(3, Math.max(1, card.size));
    const start = Math.min(slotCount - span, Math.max(0, card.slot ?? 0));
    if (override !== undefined)
      return { card, start, span, socketFx: override };
    const socketFx = bySlot.slice(start, start + span).flatMap((effects) =>
      effects.flatMap(({ socketEffect }) => {
        const attribute = socketEffect?.attribute;
        return attribute === 'heated' || attribute === 'chilled'
          ? [attribute]
          : [];
      })
    );
    return { card, start, span, socketFx: socketFx.length ? socketFx : null };
  });
  return (
    <div
      className={cx('bpp-board', className)}
      data-has-socket-effects={effectCards.length ? 'true' : undefined}
    >
      {Array.from({ length: slotCount }, (_, slot) => {
        const occupied = placements.some(
          ({ start, span }) => slot >= start && slot < start + span
        );
        return (
          <span
            key={slot}
            aria-hidden="true"
            className="bpp-board-slot"
            data-occupied={occupied}
            style={{ gridColumn: slot + 1 }}
          />
        );
      })}
      {placements.map(({ card, start, span, socketFx }) => (
        <div
          className={`bpp-board-card ${tierClass(card.tier)}`}
          key={card.id}
          style={{ gridColumn: `${start + 1} / span ${span}` }}
        >
          {socketFx && <CardSocketFx card={card} attributes={socketFx} board />}
          <CardTile card={card} frame={frame} />
          <span aria-hidden="true" className="bpp-board-span" />
        </div>
      ))}
      {effectCards.length > 0 &&
        Array.from({ length: slotCount }, (_, slot) => {
          const effects = effectCards.filter(
            (card) =>
              Math.min(slotCount - 1, Math.max(0, card.slot ?? 0)) === slot
          );
          if (!effects.length) return null;
          return (
            <div
              key={`socket-${slot}`}
              className="bpp-board-socket-slot"
              style={{ gridColumn: slot + 1 }}
              data-slot={slot}
            >
              {effects.map((card) => (
                <SocketEffectBadge key={card.id} card={card} />
              ))}
            </div>
          );
        })}
      {!cards.length && !effectCards.length && (
        <span className="bpp-board-empty">{emptyLabel}</span>
      )}
    </div>
  );
}

export function SkillStrip({
  cards,
  emptyLabel,
  missingLabel,
  label,
  compact = false,
  frame = 'auto',
  className
}: Observation<Skill> & {
  label: string;
  compact?: boolean;
  frame?: CardFrameMode;
  className?: string;
}) {
  if (!cards?.length)
    return (
      <span className={cx('bpp-skill-state', className)}>
        {cards ? emptyLabel : missingLabel}
      </span>
    );
  // oxlint-disable-next-line unicorn/no-array-sort -- Older WebView2 needs sort on a copy.
  const ranked = [...cards].sort(
    (a, b) =>
      cardTiers.findIndex((tier) => tier === b.tier) -
      cardTiers.findIndex((tier) => tier === a.tier)
  );
  return (
    <ul
      // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
      role="list"
      // oxlint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- Allow keyboard scrolling even when skill tiles are static.
      tabIndex={0}
      aria-label={label}
      className={cx('bpp-skill-strip', className)}
      data-compact={compact || undefined}
    >
      {ranked.map((card) => (
        <li key={card.id}>
          <SkillTile card={card} showName={!compact} frame={frame} />
        </li>
      ))}
    </ul>
  );
}
