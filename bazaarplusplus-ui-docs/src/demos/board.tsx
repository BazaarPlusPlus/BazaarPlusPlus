import {
  Board,
  SkillStrip,
  gameTerms,
  useCardCatalog
} from '@bazaarplusplus/ui/game';
import { card, pinned, pinnedSkills } from '../cards';
import type { DemoProps } from '../copy';
export default function BoardDemo({ lang }: DemoProps) {
  const terms = gameTerms[lang];
  const { card: catalogCard } = useCardCatalog();
  const obs = {
    emptyLabel: terms.emptyBoard,
    missingLabel: terms.missingBoard
  };
  const cards = ['Small', 'Medium', 'Large'].map((size, i) =>
    Object.assign(
      card(
        lang,
        pinned.find((p) => p.size === size)!
      ),
      { slot: [0, 2, 5][i], onOpen: () => {} }
    )
  );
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
  const missingArt = {
    ...skills[0],
    id: 'no-art',
    art: null,
    onOpen: undefined,
    preview: undefined
  };
  return (
    <div className="grid gap-4">
      <Board cards={cards} {...obs} />
      <Board cards={[]} {...obs} />
      <Board cards={null} {...obs} />
      <SkillStrip
        cards={[...skills, missingArt]}
        emptyLabel={terms.emptySkills}
        missingLabel={terms.missingSkills}
        label={terms.skills}
      />
      <SkillStrip
        cards={[]}
        emptyLabel={terms.emptySkills}
        missingLabel={terms.missingSkills}
        label={terms.skills}
      />
    </div>
  );
}
