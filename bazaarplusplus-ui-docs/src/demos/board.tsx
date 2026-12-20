import { useState } from 'react';
import { SegmentedControl } from '@bazaarplusplus/ui';
import {
  Board,
  SkillStrip,
  gameTerms,
  useCardCatalog,
  type CardFrameMode,
  type CardSize,
  type CardStats,
  type CardTier
} from '@bazaarplusplus/ui/game';
import { pinnedSkills } from '../cards';
import { translate, type DemoProps } from '../copy';

const sampleSlots: readonly {
  templateId: string;
  zh: string;
  en: string;
  size: CardSize;
  tier: CardTier;
  slot: number;
  stats: CardStats;
}[] = [
  {
    templateId: '13f852ba-1d3d-4c1a-b6db-79072e0b19d0',
    zh: '燃烧响炮',
    en: 'Pop Snappers',
    size: 1,
    tier: 'Bronze',
    slot: 0,
    stats: {
      gems: [{ kind: 'burn', value: 4 }],
      ammo: { current: 3, max: 3 }
    }
  },
  {
    templateId: 'f08af933-8712-44fe-9542-338e0fec0a45',
    zh: '衔尾蛇雕像',
    en: 'Ouroboros Statue',
    size: 2,
    tier: 'Silver',
    slot: 1,
    stats: {
      gems: [
        { kind: 'poison', value: 5 },
        { kind: 'regen', value: 3 }
      ]
    }
  },
  {
    templateId: 'c264f900-4482-4f8c-b99d-22a5a529fb2a',
    zh: '火炮阵列',
    en: 'Cannonade',
    size: 3,
    tier: 'Diamond',
    slot: 4,
    stats: {
      gems: [{ kind: 'damage', value: 300 }],
      multicast: 3
    }
  },
  {
    templateId: 'fe0b67aa-9eaf-472e-bf7a-00a932919084',
    zh: '舞台鞋',
    en: 'Kicks',
    size: 2,
    tier: 'Gold',
    slot: 7,
    stats: {
      gems: [
        { kind: 'heal', value: 10 },
        { kind: 'shield', value: 10 }
      ]
    }
  }
];

export default function BoardDemo({ lang }: DemoProps) {
  const [frameMode, setFrameMode] = useState<CardFrameMode>('auto');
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
  const cards = sampleSlots.map((sample) =>
    Object.assign(
      catalogCard({
        templateId: sample.templateId,
        name: sample[lang],
        tier: sample.tier,
        size: sample.size,
        enchant: null
      }),
      {
        id: sample.templateId,
        slot: sample.slot,
        size: sample.size,
        stats: sample.stats
      }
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
  const socket = (templateId: string, slot: number) =>
    Object.assign(
      catalogCard({
        templateId,
        type: 'SocketEffect',
        tier: 'Gold',
        enchant: null
      }),
      { id: `socket-${templateId}`, slot, size: 1 }
    );
  const mixedSocketCards = [
    ...cards,
    socket('38686c0c-ef93-4fb3-81ce-4f5f6d918f11', 1),
    socket('04eca54a-69bf-4874-8b6d-56d284bb58be', 3)
  ];
  const separatedSocketEffects = [
    socket('c017c0dd-af3c-47e0-b510-3661d9dcd7f2', 5),
    socket('d5515ae3-b98d-4272-8add-82f441969ffe', 7),
    socket('a9adbfdc-567e-4fe6-a9e3-7eded0bc1279', 9)
  ];
  return (
    <div className="grid min-w-0 grid-cols-1 gap-6">
      <div className="bpp-loadout">
        <section className="grid min-w-0 gap-2">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h2 className="text-sm font-semibold">{terms.replay.board}</h2>
            <SegmentedControl
              name="board-frame"
              label={translate(lang, '卡框样式', 'Card frame style')}
              options={[
                {
                  value: 'auto',
                  label: translate(lang, '游戏卡框', 'Game frames')
                },
                {
                  value: 'css',
                  label: translate(lang, '简约卡框', 'Minimal frames')
                }
              ]}
              value={frameMode}
              onChange={setFrameMode}
            />
          </div>
          <Board cards={cards} frame={frameMode} {...boardLabels} />
        </section>
        <section className="bpp-loadout-skills grid min-w-0 gap-2">
          <h2 className="text-sm font-semibold">{terms.skills}</h2>
          <SkillStrip cards={skills} frame={frameMode} {...skillLabels} />
        </section>
      </div>
      <section className="grid min-w-0 gap-2 border-t border-bpp-line pt-4">
        <h2 className="text-sm font-semibold">
          {translate(lang, '槽位效果', 'Board socket effects')}
        </h2>
        <p className="text-sm text-bpp-text-2">
          {translate(
            lang,
            '混合传入 D/F 音符，另以 socketEffects 传入炉灶、冷却器和空槽位的 A 音符。',
            'D/F Notes are mixed into cards. Stove, Cooler, and an A Note on an empty slot use socketEffects.'
          )}
        </p>
        <Board
          cards={mixedSocketCards}
          socketEffects={separatedSocketEffects}
          frame={frameMode}
          {...boardLabels}
        />
        <Board
          cards={cards}
          socketEffects={separatedSocketEffects}
          frame={frameMode}
          {...boardLabels}
        />
      </section>
      <details className="border-t border-bpp-line pt-3 text-sm text-bpp-text-2">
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
