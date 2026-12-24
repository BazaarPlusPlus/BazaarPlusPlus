import type { CSSProperties } from 'react';
import {
  HeroBadge,
  heroColor,
  heroName,
  useCardCatalog
} from '@bazaarplusplus/ui/game';
import type { Battle, Run } from './state';

const BASE_DAY_COLUMNS = 13;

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
  const itemCount = battles.length + (current ? 1 : 0);
  if (itemCount === 0) {
    return null;
  }
  const cols = Math.max(BASE_DAY_COLUMNS, itemCount);
  return (
    <section
      className="v2-panel v2-current-row v2-day-strip"
      aria-label={zh ? '当前局每日对阵' : 'Current run daily opponents'}
    >
      <div className="v2-rail" aria-hidden="true">
        <span className="v2-rail-label">VS</span>
      </div>
      <ol
        className="v2-days"
        style={{ '--v2-day-cols': cols } as CSSProperties}
      >
        {battles.map((battle) => {
          const opponent = heroName(battle.opponent_hero || '—', locale);
          const won = battle.result === 'win';
          const result = won ? (zh ? '胜' : 'Win') : zh ? '负' : 'Loss';
          const dayNum = battle.day != null ? String(battle.day) : '–';
          const dayLabel = zh ? `第 ${dayNum} 天` : `Day ${dayNum}`;
          return (
            <li
              className="v2-day"
              data-result={battle.result}
              key={battle.battle_id}
              aria-label={`${dayLabel} · ${opponent} · ${result}`}
              style={
                {
                  '--v2-hero-color': heroColor(battle.opponent_hero ?? '')
                } as CSSProperties
              }
            >
              <span className="v2-day-num" aria-hidden="true">
                {dayNum}
              </span>
              <span className="v2-day-portrait">
                <HeroBadge
                  heroKey={battle.opponent_hero ?? ''}
                  name={opponent}
                  variant="portrait"
                />
              </span>
              <span className="v2-day-bar" aria-hidden="true" />
            </li>
          );
        })}
        {current && (
          <li
            className="v2-day v2-day-pending"
            aria-current="step"
            aria-label={
              zh ? `第 ${run.day} 天 · 进行中` : `Day ${run.day} · In progress`
            }
          >
            <span className="v2-day-current-num">{run.day}</span>
          </li>
        )}
      </ol>
    </section>
  );
}
