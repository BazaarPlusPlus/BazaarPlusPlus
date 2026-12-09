import { CardTile, SkillTile, type GameCard } from './Card';
import { TierUpgradeIcon, VerbIcon } from './game-icons';
import { useOptionalCardCatalog } from './catalog';
import { gameTerms } from './terms';

export type ReplayDayDiffCard = {
  id: string;
  card: GameCard;
  title: string;
};

type DayChangeKind = 'added' | 'upgraded' | 'enchanted' | 'skills' | 'removed';

/** The cards and skills changed during the day. */
export function DayChanges({
  changes,
  labels
}: {
  changes: Partial<Record<DayChangeKind, readonly ReplayDayDiffCard[]>>;
  labels: Record<Exclude<DayChangeKind, 'enchanted'>, string> & {
    enchanted?: string;
    empty?: string;
  };
}) {
  const catalog = useOptionalCardCatalog();
  const terms = catalog?.terms ?? gameTerms.en;
  const groups = [
    { key: 'added', icon: <VerbIcon verb="picked" /> },
    { key: 'upgraded', icon: <TierUpgradeIcon /> },
    { key: 'enchanted', icon: <VerbIcon verb="enchanted" /> },
    { key: 'skills', icon: <VerbIcon verb="skill" /> },
    { key: 'removed', icon: <VerbIcon verb="sold" /> }
  ] as const;
  const visible = groups.filter(({ key }) => changes[key]?.length);

  return (
    <div className="bpp-day-summary-diffs">
      {!visible.length && (
        <span className="bpp-day-diff-empty">
          {labels.empty ?? terms.replay.changesEmpty}
        </span>
      )}
      {visible.map(({ key, icon }) => (
        <div key={key} className="bpp-day-diff-group" data-diff={key}>
          <span className="bpp-day-diff-label">
            {icon}
            <span>{labels[key] ?? terms.replay.verbs.enchanted}</span>
          </span>
          <div className="bpp-day-diff-cards">
            {changes[key]?.map((item) =>
              key === 'skills' || item.card.isSkill ? (
                <SkillTile
                  key={item.id}
                  card={item.card}
                  title={item.title}
                  showName
                />
              ) : (
                <CardTile
                  key={item.id}
                  card={item.card}
                  title={item.title}
                  nameLayout="beside"
                  compact
                />
              )
            )}
          </div>
        </div>
      ))}
    </div>
  );
}
