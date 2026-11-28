import { useId, useState } from 'react';
import { CardTile, SkillTile, tierClass, type GameCard } from './Card';
import { useOptionalCardCatalog } from './catalog';
import { ChevronDownIcon } from './game-icons';
import { fillTerm, gameTerms } from './terms';
import { cardTiers, type CardSize } from './types';

const slotCount = 10;
const visibleSkillCount = 4;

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
  missingLabel
}: Observation<BoardCard>) {
  if (!cards) return <div className="bpp-board-state">{missingLabel}</div>;
  const placements = cards.map((card) => {
    const span = Math.min(3, Math.max(1, card.size));
    const start = Math.min(slotCount - span, Math.max(0, card.slot ?? 0));
    return { card, start, span };
  });
  return (
    <div className="bpp-board">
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
          <CardTile card={card} />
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
  compact = false
}: Observation<Skill> & { label: string; compact?: boolean }) {
  const [expanded, setExpanded] = useState(false);
  const listId = useId();
  const terms = useOptionalCardCatalog()?.terms ?? gameTerms.en;
  if (!cards?.length)
    return (
      <span className="bpp-skill-state">
        {cards ? emptyLabel : missingLabel}
      </span>
    );
  const remaining = cards.length - visibleSkillCount;
  const ranked = cards.toSorted(
    (a, b) =>
      cardTiers.findIndex((tier) => tier === b.tier) -
      cardTiers.findIndex((tier) => tier === a.tier)
  );
  const entries = ranked.map((card) => (
    <li key={card.id}>
      <SkillTile card={card} showName={!compact} />
    </li>
  ));
  return (
    <ul
      // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
      role="list"
      id={listId}
      aria-label={label}
      className="bpp-skill-strip"
      data-compact={compact || undefined}
    >
      {entries.slice(0, visibleSkillCount)}
      {remaining > 0 && (
        <li>
          <button
            type="button"
            className="bpp-skill-toggle"
            aria-expanded={expanded}
            aria-controls={listId}
            onClick={() => setExpanded((open) => !open)}
          >
            {expanded
              ? terms.fewerSkills
              : fillTerm(terms.moreSkills, { n: remaining })}
            <ChevronDownIcon size={14} />
          </button>
        </li>
      )}
      {expanded && entries.slice(visibleSkillCount)}
    </ul>
  );
}
