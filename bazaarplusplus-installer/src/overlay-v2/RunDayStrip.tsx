import { Badge } from '@bazaarplusplus/ui';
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
  const wins =
    run.victories ?? battles.filter((b) => b.result === 'win').length;
  const losses =
    run.losses ?? battles.filter((b) => b.result === 'loss').length;
  const current =
    live &&
    run.day != null &&
    !battles.some((battle) => battle.day === run.day);
  const status = live ? (zh ? '进行中' : 'Live') : zh ? '已结算' : 'Finished';
  return (
    <section
      className="glass day-strip"
      aria-label={zh ? '每日战绩' : 'Daily record'}
    >
      <header className="run-header">
        <HeroBadge
          heroKey={run.hero ?? ''}
          name={heroName(run.hero || '—', locale)}
          variant="portrait"
        />
        <Badge tone={live ? 'ok' : 'neutral'}>{status}</Badge>
        <div className="record">
          <strong>
            {zh ? `${wins}胜 · ${losses}负` : `${wins}W · ${losses}L`}
          </strong>
          {run.prestige != null && (
            <span className="prestige">♥ {run.prestige}</span>
          )}
          {run.player_rating != null && (
            <span className="rating">{run.player_rating}</span>
          )}
        </div>
      </header>
      {(battles.length > 0 || current) && (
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
      )}
    </section>
  );
}
