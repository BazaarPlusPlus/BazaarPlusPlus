import {
  DayChanges,
  DecisionAction,
  DecisionHour,
  RunStat,
  fillTerm,
  useCardCatalog,
  type CardTier,
  type GameCard,
  type ReplayStepView,
  type ReplayVerb
} from '@bazaarplusplus/ui/game';
import { type DemoProps, translate } from '../copy';
import { encounters } from '../demo-data/encounters';

function changed(id: string, subject: GameCard) {
  return [{ id, card: subject, title: subject.name }];
}

export default function RunDecisions({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const { card, terms } = useCardCatalog();
  const labels = terms.replay;
  const ande = card({ ...encounters[1], enchant: null });
  const item = (templateId: string, name: string, tier: CardTier = 'Bronze') =>
    card({
      templateId,
      name,
      tier,
      enchant: null,
      type: 'Item',
      size: 1
    });
  const fish = item('4caeadbe-7637-4e40-805d-39d4bfc08816', 'Flying Fish');
  const shrimp = item('d5110378-323c-4af3-93e5-dca3451b3ea8', 'Mantis Shrimp');
  const decision = (
    kind: ReplayVerb,
    subject: GameCard | null,
    price: string | null = null
  ): ReplayStepView => ({
    kind,
    verb: labels.verbs[kind],
    card: subject && { card: subject, title: subject.name },
    amount:
      price &&
      fillTerm(kind === 'rerolled' ? labels.goldCost : labels.gold, {
        n: price
      }),
    amountValue: price ?? undefined,
    result: null,
    status: null
  });
  const hour = fillTerm(labels.hour, { n: 1 });
  const day = fillTerm(terms.day, { n: 1 });

  return (
    <div className="grid gap-6">
      <section className="grid gap-3" aria-labelledby="decision-actions">
        <h2 id="decision-actions" className="text-bpp-title">
          {t('动作标记', 'Decision actions')}
        </h2>
        <div className="flex flex-wrap gap-2">
          {(
            [
              'start',
              'chose',
              'bought',
              'rerolled',
              'sold',
              'picked',
              'moved',
              'skill',
              'upgraded',
              'enchanted',
              'left',
              'other'
            ] as const
          ).map((kind) => (
            <DecisionAction key={kind} kind={kind} label={labels.verbs[kind]} />
          ))}
          <DecisionAction kind="pvp" label={labels.kinds.pvp} />
        </div>
      </section>
      <section
        className="grid gap-3 border-t border-bpp-line pt-6"
        aria-labelledby="run-stats"
      >
        <h2 id="run-stats" className="text-bpp-title">
          {t('回放数值', 'Run stats')}
        </h2>
        <div className="flex flex-wrap gap-2">
          <RunStat kind="level" label={labels.level} value={1} />
          <RunStat kind="health" label={labels.healthTotal} value={300} />
          <RunStat kind="gold" label={labels.goldTotal} value={9} />
          <RunStat
            kind="gold"
            value={fillTerm(labels.net, { n: '−6' })}
            displayValue="−6"
            tone="loss"
          />
          <RunStat
            kind="health"
            label={labels.healthTotal}
            value={null}
            missingLabel={labels.unknown}
          />
        </div>
      </section>
      <section
        className="grid min-w-0 gap-3 border-t border-bpp-line pt-6"
        aria-labelledby="day-changes"
      >
        <h2 id="day-changes" className="text-bpp-title">
          {t('每日变更', 'Daily changes')}
        </h2>
        <DayChanges
          changes={{
            added: changed('fish', fish),
            upgraded: changed(
              'shrimp',
              item(
                'd5110378-323c-4af3-93e5-dca3451b3ea8',
                'Mantis Shrimp',
                'Silver'
              )
            ),
            enchanted: changed(
              'piranha',
              card({
                templateId: '840b6bc5-4786-40bc-b864-cc5c2b78641a',
                name: 'Piranha',
                type: 'Item',
                tier: 'Silver',
                size: 1,
                enchant: 'Shielded'
              })
            ),
            skills: changed(
              'chemical-fire',
              card({
                templateId: '3715da61-af37-49c6-aa7d-68804484b685',
                name: 'Chemical Fire',
                type: 'Skill',
                tier: 'Silver',
                enchant: null
              })
            ),
            removed: changed(
              'seaweed',
              item('88e65c34-6865-4222-8eec-c18d48b2aa8d', 'Seaweed')
            )
          }}
          labels={{
            ...labels,
            enchanted: labels.verbs.enchanted,
            skills: terms.skills
          }}
        />
      </section>
      <section
        className="grid gap-3 border-t border-bpp-line pt-6"
        aria-labelledby="hour-decisions"
      >
        <h2 id="hour-decisions" className="text-bpp-title">
          {t('单小时决策', 'Decisions in one hour')}
        </h2>
        <ol className="m-0 max-w-xl list-none p-0 text-bpp-small">
          <DecisionHour
            day={day}
            hour={hour}
            visits={[
              {
                key: 'ande',
                day,
                hour,
                encounter: ande,
                title: fillTerm(labels.visited, { name: ande.name }),
                gold: {
                  positive: false,
                  text: fillTerm(labels.net, { n: '−6' }),
                  value: '−6'
                },
                health: null,
                gap: null,
                steps: [
                  decision('chose', ande),
                  decision('bought', shrimp, '2'),
                  decision('rerolled', null, '2'),
                  {
                    ...decision('bought', fish, '2'),
                    result: terms.tiers.Silver,
                    tierUpgrade: true
                  }
                ]
              }
            ]}
          />
        </ol>
      </section>
    </div>
  );
}
