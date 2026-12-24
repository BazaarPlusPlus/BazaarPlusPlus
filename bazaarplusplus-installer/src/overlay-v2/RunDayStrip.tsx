import { HeroBadge, heroName, useCardCatalog } from '@bazaarplusplus/ui/game';
import { Check, Ellipsis, X } from 'lucide-react';
import type { Battle, Run } from './state';

export function RunDayStrip({
  run,
  battles,
  live
}: {
  run: Run;
  battles: Battle[];
  live: boolean;
}) {
  const { locale } = useCardCatalog();
  const zh = locale === 'zh';
  const current =
    live &&
    run.day != null &&
    !battles.some((battle) => battle.day === run.day);
  if (battles.length === 0 && !current) {
    return null;
  }
  return (
    <section
      className="glass day-strip"
      aria-label={zh ? '每日战绩' : 'Daily record'}
    >
      <ol className="days">
        {battles.map((battle) => {
          const opponent = heroName(battle.opponent_hero || '—', locale);
          const won = battle.result === 'win';
          const result = won ? (zh ? '胜' : 'Win') : zh ? '负' : 'Loss';
          const day = `D${battle.day ?? '–'}`;
          return (
            <li
              className="day"
              data-result={battle.result}
              key={battle.battle_id}
              aria-label={`${day} · ${opponent} · ${result}`}
            >
              {day}
              <HeroBadge
                heroKey={battle.opponent_hero ?? ''}
                name={opponent}
                variant="portrait"
              />
              <span className="mark" aria-hidden="true">
                {won ? <Check /> : <X />}
              </span>
            </li>
          );
        })}
        {current && (
          <li className="day" aria-current="step">
            D{run.day}
            <Ellipsis aria-hidden="true" />
          </li>
        )}
      </ol>
    </section>
  );
}
