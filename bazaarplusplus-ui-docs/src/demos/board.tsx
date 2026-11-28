import {
  Board,
  SkillStrip,
  gameTerms,
  useCardCatalog
} from '@bazaarplusplus/ui/game';
import { card, pinned, pinnedSkills } from '../cards';
import { translate, type DemoProps } from '../copy';
export default function BoardDemo({ lang }: DemoProps) {
  const terms = gameTerms[lang];
  const { card: catalogCard } = useCardCatalog();
  const boardLabels = {
    emptyLabel: terms.emptyBoard,
    missingLabel: terms.missingBoard
  };
  const skillLabels = {
    emptyLabel: terms.emptySkills,
    missingLabel: terms.missingSkills,
    label: terms.skills
  };
  const cards = [
    { size: 'Small', tier: 'Bronze', slot: 0 },
    { size: 'Medium', tier: 'Silver', slot: 1 },
    { size: 'Large', tier: 'Diamond', slot: 4 },
    { size: 'Medium', tier: 'Gold', slot: 8 }
  ].map(({ size, tier, slot }) => {
    const sample = pinned.find((p) => p.size === size && p.tier === tier)!;
    const slots = card(lang, sample).size;
    return Object.assign(
      catalogCard({
        templateId: sample.id,
        name: sample[lang],
        tier,
        size: slots,
        enchant: null
      }),
      { id: sample.id, slot, size: slots }
    );
  });
  const skills = pinnedSkills.map((skill) =>
    Object.assign(
      catalogCard({
        templateId: skill.id,
        type: 'Skill',
        name: skill[lang],
        tier: skill.tier,
        enchant: null
      }),
      { id: skill.id }
    )
  );
  return (
    <div className="grid gap-6">
      <div className="bpp-loadout">
        <section className="grid min-w-0 gap-2">
          <h2 className="text-sm font-semibold">{terms.replay.board}</h2>
          <Board cards={cards} {...boardLabels} />
        </section>
        <section className="bpp-loadout-skills grid min-w-0 gap-2">
          <h2 className="text-sm font-semibold">{terms.skills}</h2>
          <SkillStrip cards={skills} {...skillLabels} />
        </section>
      </div>
      <details className="border-t border-line pt-3 text-sm text-text-2">
        <summary className="cursor-pointer">
          {translate(
            lang,
            '空阵容与未记录状态',
            'Empty and unavailable states'
          )}
        </summary>
        <div className="mt-3 grid gap-3 md:grid-cols-2">
          <div className="bpp-loadout content-start">
            <Board cards={[]} {...boardLabels} />
            <div className="bpp-loadout-skills">
              <SkillStrip cards={[]} {...skillLabels} />
            </div>
          </div>
          <div className="bpp-loadout content-start">
            <Board cards={null} {...boardLabels} />
            <div className="bpp-loadout-skills">
              <SkillStrip cards={null} {...skillLabels} />
            </div>
          </div>
        </div>
      </details>
    </div>
  );
}
