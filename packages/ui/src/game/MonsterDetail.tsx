import { useMemo } from 'react';
import { cx } from '../cx';
import { Board, SkillStrip } from './Board';
import { CardChip, TierLabel, type GameCard } from './Card';
import { useOptionalCardCatalog } from './catalog';
import { EncounterArt } from './EncounterTile';
import type { EncounterDefinition } from './encounter-types';
import { fillTerm, gameTerms, type GameLocale } from './terms';
import type { CardSize } from './types';

export function MonsterDetail({
  encounter,
  definition,
  titleId,
  preview = false,
  locale = 'en',
  className
}: {
  encounter: GameCard;
  definition?: EncounterDefinition;
  titleId?: string;
  /** Compact summary for hover preview boxes. */
  preview?: boolean;
  locale?: GameLocale;
  className?: string;
}) {
  const catalog = useOptionalCardCatalog();
  const terms = catalog?.terms ?? gameTerms[locale];
  const encTerms = terms.encounter;
  const monster = definition?.monster;
  const title = definition?.title || encounter.name;
  const tier = definition?.tier ?? encounter.tier;
  const tierLabel = tier ? terms.tiers[tier] : encounter.tierLabel;

  const boardCards = useMemo<
    Array<GameCard & { id: string; slot: number | null; size: CardSize }>
  >(() => {
    if (!monster?.board.length || !catalog) return [];
    return monster.board.map((item, index) => {
      const size: CardSize = item.size ?? 2;
      const base = catalog.card({
        templateId: item.templateId,
        type: 'Item',
        tier: item.tier,
        enchant: item.enchant ?? null,
        size
      });
      const id = `${item.templateId}-${item.socket ?? index}`;
      const slot = item.socket ?? null;
      return item.stats
        ? { ...base, id, slot, size, stats: item.stats }
        : { ...base, id, slot, size };
    });
  }, [monster, catalog]);

  const skillCards = useMemo<Array<GameCard & { id: string }>>(() => {
    if (!monster?.skills?.length || !catalog) return [];
    return monster.skills.map((skill, index) => ({
      ...catalog.card({
        templateId: skill.templateId,
        type: 'Skill',
        tier: skill.tier,
        enchant: null
      }),
      id: `${skill.templateId}-${index}`
    }));
  }, [monster, catalog]);

  const drops = useMemo<Array<{ key: string; card: GameCard }>>(() => {
    if (!monster) return [];
    const seen = new Set<string>();
    const out: Array<{ key: string; card: GameCard }> = [];
    for (let i = 0; i < monster.board.length; i++) {
      const id = monster.board[i].templateId.toLowerCase();
      const card = boardCards[i];
      if (seen.has(id) || !card) continue;
      seen.add(id);
      out.push({ key: id, card });
    }
    const skills = monster.skills ?? [];
    for (let i = 0; i < skills.length; i++) {
      const id = skills[i].templateId.toLowerCase();
      const card = skillCards[i];
      if (seen.has(id) || !card) continue;
      seen.add(id);
      out.push({ key: id, card });
    }
    return out;
  }, [monster, boardCards, skillCards]);

  const healthIcon = catalog?.icon('stat-health') ?? catalog?.icon('health');
  const goldIcon = catalog?.icon('stat-coins') ?? catalog?.icon('coins');
  const xpIcon = catalog?.icon('xp');

  return (
    <article
      className={cx('bpp-encounter-detail bpp-monster-detail', className)}
      data-preview={preview || undefined}
    >
      <header className="bpp-encounter-detail-head">
        <EncounterArt encounter={encounter} />
        <div className="bpp-encounter-detail-title">
          <div className="bpp-encounter-detail-badges">
            <span className="bpp-encounter-kind-pill" data-kind="monster">
              {encTerms.kinds.monster}
            </span>
            {monster && monster.level > 0 && (
              <span className="bpp-encounter-meta-pill">
                {fillTerm(encTerms.level, { n: monster.level })}
              </span>
            )}
            <TierLabel label={tierLabel} />
          </div>
          <h2 id={titleId}>{title}</h2>
          {monster && (
            <ul className="bpp-monster-stats">
              {monster.health > 0 && (
                <li className="bpp-monster-stat" data-stat="health">
                  {healthIcon && (
                    <img
                      className="bpp-monster-stat-icon"
                      src={healthIcon}
                      alt=""
                      width={16}
                      height={16}
                    />
                  )}
                  <span>
                    {fillTerm(encTerms.health, { n: monster.health })}
                  </span>
                </li>
              )}
              {monster.gold > 0 && (
                <li className="bpp-monster-stat" data-stat="gold">
                  {goldIcon && (
                    <img
                      className="bpp-monster-stat-icon"
                      src={goldIcon}
                      alt=""
                      width={16}
                      height={16}
                    />
                  )}
                  <span>
                    {fillTerm(encTerms.goldReward, { n: monster.gold })}
                  </span>
                </li>
              )}
              {monster.xp > 0 && (
                <li className="bpp-monster-stat" data-stat="xp">
                  {xpIcon && (
                    <img
                      className="bpp-monster-stat-icon"
                      src={xpIcon}
                      alt=""
                      width={16}
                      height={16}
                    />
                  )}
                  <span>{fillTerm(encTerms.xpReward, { n: monster.xp })}</span>
                </li>
              )}
            </ul>
          )}
        </div>
      </header>

      {!monster ? (
        <p className="bpp-detail-empty">{encTerms.unavailable}</p>
      ) : preview ? (
        <div className="bpp-encounter-preview-summary">
          <span>
            {fillTerm(encTerms.itemsCount, { n: monster.board.length })}
          </span>
          {(monster.skills?.length ?? 0) > 0 && (
            <span>
              {fillTerm(encTerms.skillsCount, {
                n: monster.skills?.length ?? 0
              })}
            </span>
          )}
        </div>
      ) : (
        <div className="bpp-monster-sections">
          {boardCards.length > 0 && (
            <section className="bpp-encounter-section">
              <h3>{encTerms.board}</h3>
              <Board
                cards={boardCards}
                emptyLabel={terms.emptyBoard}
                missingLabel={terms.missingBoard}
              />
            </section>
          )}
          {skillCards.length > 0 && (
            <section className="bpp-encounter-section">
              <h3>{encTerms.skills}</h3>
              <SkillStrip
                cards={skillCards}
                label={encTerms.skills}
                emptyLabel={terms.emptySkills}
                missingLabel={terms.missingSkills}
              />
            </section>
          )}
          {drops.length > 0 && (
            <section className="bpp-encounter-section">
              <h3>{encTerms.drops}</h3>
              <div className="bpp-monster-drops">
                {drops.map(({ key, card }) => (
                  <CardChip key={key} card={card} title={card.name} />
                ))}
              </div>
            </section>
          )}
        </div>
      )}
    </article>
  );
}
