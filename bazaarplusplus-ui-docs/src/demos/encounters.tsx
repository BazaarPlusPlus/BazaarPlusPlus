import { EncounterTile, useCardCatalog } from '@bazaarplusplus/ui/game';
import { type DemoProps, translate } from '../copy';
import { encounters } from '../demo-data/encounters';

export default function Encounters({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const { card, terms } = useCardCatalog();
  const samples = encounters.map((sample) => ({
    id: sample.templateId,
    encounter: card({ ...sample, enchant: null }),
    meta: terms.replay.kinds[sample.kind]
  }));
  const [adira] = samples;

  return (
    <div className="grid gap-6">
      <section className="grid gap-4" aria-labelledby="encounter-gallery">
        <h2 className="text-title" id="encounter-gallery">
          {t('独立展示', 'Standalone tiles')}
        </h2>
        <div className="flex flex-wrap items-start gap-3">
          {samples.map(({ id, encounter, meta }) => (
            <EncounterTile key={id} encounter={encounter} meta={meta} />
          ))}
        </div>
      </section>
      <section
        className="grid gap-4 border-t border-line pt-6"
        aria-labelledby="encounter-compact"
      >
        <h2 className="text-title" id="encounter-compact">
          {t('回放中的紧凑展示', 'Compact replay tiles')}
        </h2>
        <ul className="flex flex-wrap gap-x-6 gap-y-3 rounded-inner bg-sidebar p-3">
          {samples.map(({ id, encounter, meta }) => (
            <li key={id}>
              <EncounterTile compact encounter={encounter} meta={meta} />
            </li>
          ))}
        </ul>
      </section>
      <section
        className="grid gap-4 border-t border-line pt-6"
        aria-labelledby="encounter-fallback"
      >
        <h2 className="text-title" id="encounter-fallback">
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
