import { cx } from '../cx';
import { CardTile, SkillTile, tierClass, type GameCard } from './Card';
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
  emptyLabel,
  missingLabel,
  frame = 'auto',
  className
}: Observation<BoardCard> & { frame?: CardFrameMode; className?: string }) {
  if (!cards)
    return (
      <div className={cx('bpp-board-state', className)}>{missingLabel}</div>
    );
  const placements = cards.map((card) => {
    const span = Math.min(3, Math.max(1, card.size));
    const start = Math.min(slotCount - span, Math.max(0, card.slot ?? 0));
    return { card, start, span };
  });
  return (
    <div className={cx('bpp-board', className)}>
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
      {placements.map(({ card, start, span }) => (
        <div
          className={`bpp-board-card ${tierClass(card.tier)}`}
          key={card.id}
          style={{ gridColumn: `${start + 1} / span ${span}` }}
        >
          <CardTile card={card} frame={frame} />
          <span aria-hidden="true" className="bpp-board-span" />
        </div>
      ))}
      {!cards.length && <span className="bpp-board-empty">{emptyLabel}</span>}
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
  const ranked = cards.toSorted(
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
