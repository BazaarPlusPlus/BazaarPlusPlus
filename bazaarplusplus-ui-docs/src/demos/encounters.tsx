import { SegmentedControl } from '@bazaarplusplus/ui';
import {
  EncounterDetail,
  EncounterTile,
  MonsterDetail,
  useCardCatalog,
  useEncounterCatalog
} from '@bazaarplusplus/ui/game';
import { useState } from 'react';
import { type DemoProps, translate } from '../copy';
import { encounters } from '../demo-data/encounters';

export default function Encounters({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const { card, terms } = useCardCatalog();
  const { encounters: encounterDefs } = useEncounterCatalog();
  const samples = encounters.map((sample) => {
    const def = encounterDefs?.[sample.templateId.toLowerCase()];
    const meta = def
      ? terms.encounter.kinds[def.kind]
      : terms.replay.kinds[sample.kind];
    return {
      id: sample.templateId,
      encounter: card({ ...sample, enchant: null }),
      definition: def,
      meta
    };
  });
  const rewards = (
    samples.find((sample) => sample.definition?.options?.length)?.definition
      ?.options ?? []
  )
    .slice(0, 3)
    .map((option) => ({
      id: option.id,
      encounter: card({
        templateId: option.id,
        name: option.title,
        type: 'EncounterStep',
        tier: null,
        enchant: null
      })
    }));
  const [adira] = samples;
  const pyro =
    samples.find((s) => s.id === '45c473f5-25bd-4c1c-8357-cfe460c58f69') ??
    samples[2];
  const detailSamples = samples.filter((s) => s.id !== pyro.id);
  const [activeDetailId, setActiveDetailId] = useState<string>(
    detailSamples[0].id
  );
  const activeDetail =
    detailSamples.find((s) => s.id === activeDetailId) ?? detailSamples[0];

  return (
    <div className="grid min-w-0 grid-cols-1 gap-6">
      <section
        className="grid min-w-0 gap-4"
        aria-labelledby="encounter-gallery"
      >
        <h2 className="text-bpp-title" id="encounter-gallery">
          {t('独立展示', 'Standalone tiles')}
        </h2>
        <div className="flex flex-wrap items-start gap-3">
          {samples.map(({ id, encounter, meta }) => (
            <EncounterTile key={id} encounter={encounter} meta={meta} />
          ))}
        </div>
        <div className="flex flex-wrap items-start gap-3">
          {rewards.map(({ id, encounter }) => (
            <EncounterTile key={id} encounter={encounter} />
          ))}
        </div>
      </section>
      <section
        className="grid gap-4 border-t border-bpp-line pt-6"
        aria-labelledby="monster-detail-demo"
      >
        <h2 className="text-bpp-title" id="monster-detail-demo">
          {t('野怪详情（阵容与技能）', 'Monster detail (board and skills)')}
        </h2>
        <div className="min-w-0 rounded-bpp-inner border border-bpp-line bg-bpp-canvas p-4">
          <MonsterDetail
            encounter={pyro.encounter}
            definition={pyro.definition}
            locale={lang}
          />
        </div>
      </section>
      <section
        className="grid min-w-0 gap-4 border-t border-bpp-line pt-6"
        aria-labelledby="encounter-detail-demo"
      >
        <div className="flex min-w-0 flex-wrap items-center justify-between gap-3">
          <h2 className="text-bpp-title" id="encounter-detail-demo">
            {t(
              '训练师、商人、事件与祭坛详情',
              'Trainer, merchant, event, and pedestal detail'
            )}
          </h2>
          <div className="max-w-full overflow-x-auto">
            <SegmentedControl
              name="encounter-detail-sample"
              label={t('选择遭遇类型', 'Select encounter')}
              value={activeDetail.id}
              onChange={setActiveDetailId}
              options={detailSamples.map((s) => ({
                value: s.id,
                label: s.encounter.name
              }))}
            />
          </div>
        </div>
        <div className="min-w-0 rounded-bpp-inner border border-bpp-line bg-bpp-canvas p-4">
          <EncounterDetail
            encounter={activeDetail.encounter}
            definition={activeDetail.definition}
            locale={lang}
          />
        </div>
      </section>
      <section
        className="grid gap-4 border-t border-bpp-line pt-6"
        aria-labelledby="encounter-compact"
      >
        <h2 className="text-bpp-title" id="encounter-compact">
          {t('回放中的紧凑展示', 'Compact replay tiles')}
        </h2>
        <ul className="flex flex-wrap gap-x-6 gap-y-3 rounded-bpp-inner bg-bpp-sidebar p-3">
          {samples.map(({ id, encounter, meta }) => (
            <li key={id}>
              <EncounterTile compact encounter={encounter} meta={meta} />
            </li>
          ))}
          {rewards.map(({ id, encounter }) => (
            <li key={id}>
              <EncounterTile compact encounter={encounter} />
            </li>
          ))}
        </ul>
      </section>
      <section
        className="grid gap-4 border-t border-bpp-line pt-6"
        aria-labelledby="encounter-fallback"
      >
        <h2 className="text-bpp-title" id="encounter-fallback">
          {t('旧合成图与缺图', 'Composite art and missing art')}
        </h2>
        <div className="flex flex-wrap gap-3">
          <EncounterTile
            encounter={{ ...adira.encounter, encounterArt: undefined }}
          />
          <EncounterTile
            encounter={{
              name: t('未知遭遇', 'Unknown encounter'),
              art: null,
              tier: null,
              tierLabel: ''
            }}
          />
        </div>
      </section>
    </div>
  );
}
