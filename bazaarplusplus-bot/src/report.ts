import tokens from '../../design/tokens.json';
import domain from '../../governance/domain/heroes.json';
import { DAY, beijingDate, type Names } from './commands';
import { CARD_ART, type CardArt } from './data';
import type { BuildSnapshot, Card, HeroSnapshot, Run } from './model';
import {
  finalCards,
  heroBaseline,
  heroStandings,
  perfectWin,
  scored,
  summarize
} from './stats';

export const escape = (v: string | number | null | undefined): string =>
  String(v ?? '').replace(
    /[&<>"']/g,
    (c) =>
      ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[
        c
      ]!
  );
const n = (v: number | null) =>
  v === null ? '—' : v.toFixed(1).replace(/\.0$/, '');
const signed = (v: number) => `${v > 0 ? '+' : ''}${n(v)}`;
const pct = (a: number, b: number) =>
  b ? `${Math.round((a / b) * 100)}%` : '—';
const label = (hero: string, names: Names) =>
  names.heroes[hero] ?? domain.heroes.find((h) => h.id === hero)?.zh ?? hero;
const nameOf = (name: string, names: Names) => {
  const english = names.cards?.[name] ?? name;
  return (
    names.names[english] ??
    (/^[0-9a-f-]{36}$/i.test(english) ? '物品资料待更新' : english)
  );
};
const span = (from: number, before: number) => {
  const first = beijingDate(from);
  const last = beijingDate(before - 1);
  return first === last ? first : `${first} 至 ${last.slice(5)}`;
};
const RANKS: Record<string, string> = {
  Bronze: '青铜',
  Silver: '白银',
  Gold: '黄金',
  Diamond: '钻石',
  Legendary: '传奇'
};
const TIERS = ['Bronze', 'Silver', 'Gold', 'Diamond', 'Legendary'];
const colours = new Map(
  tokens.color.tokens
    .filter((t) => !t.name.startsWith('ingame-'))
    .map((t) => [t.name, t.value.dark])
);
const colour = (key: string, fallback = 'text-2') =>
  `var(--bpp-${colours.has(key) ? key : fallback})`;
const heroColour = (hero: string) =>
  colour(domain.heroes.find((h) => h.id === hero)?.tokenKey ?? 'hero-unknown');
const heroLabel = (hero: string, names: Names) =>
  `<span><i style="background:${heroColour(hero)}"></i>${escape(label(hero, names))}</span>`;
const css = `
:root{${Array.from(colours, ([key, value]) => `--bpp-${key}:${value}`).join(';')}}
*{box-sizing:border-box}
body{margin:0;background:var(--bpp-bg-canvas);color:var(--bpp-text-1);font:16px/1.4 "Noto Sans CJK SC","PingFang SC","Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums;overflow-wrap:anywhere}
main{width:720px;padding:20px}
.shell,header{display:grid;grid-template-columns:minmax(0,1fr);gap:12px}
.top,.match,.legend{display:flex;justify-content:space-between;align-items:center}
.brand,.rate{color:var(--bpp-accent);font-weight:bold}
h1,h2,p{margin:0}h1{font-size:30px}h2{font-size:18px;margin-top:6px}
.top,small,.note,.legend{color:var(--bpp-text-2);font-size:14px}
.note{color:var(--bpp-text-3)}
.stats,.row,.panel,.meta{display:grid;align-items:center;background:var(--bpp-bg-panel);border:1px solid var(--bpp-line);border-radius:12px;padding:12px}
.stats{grid-template-columns:repeat(4,1fr)}
.stat,.side{text-align:center;display:grid;gap:4px;justify-items:center}
.stat+.stat{border-left:1px solid var(--bpp-line-strong)}
.stat b,.side b{font-size:26px;line-height:1.2}
.up{color:var(--bpp-success)}.down{color:var(--bpp-danger)}
.row{grid-template-columns:112px minmax(0,1fr);gap:10px;padding:8px}
.side{font-size:15px;line-height:1.2}
.side small{font-size:13px}
i{display:inline-block;width:10px;height:10px;border-radius:50%;margin-right:6px}
.perfect,.enchant{border-radius:12px;background:var(--bpp-bg-canvas);padding:2px 5px;font-size:12px;font-weight:bold}
.perfect{color:var(--bpp-warning);background:var(--bpp-warning-subtle);margin-left:4px}
.stage{display:grid;grid-template-columns:repeat(10,minmax(0,1fr));gap:4px}
.stage p{grid-column:1/-1;text-align:center}
.card{height:102px;border:2px solid;border-radius:7px;background:var(--bpp-bg-canvas) center/100% 100% no-repeat;overflow:hidden;display:flex;flex-direction:column;justify-content:flex-end;align-items:center;font-size:12px;text-align:center}
.enchant{margin-bottom:3px;max-width:100%}
.panel{gap:10px}
.bar{display:flex;height:10px;overflow:hidden;border-radius:6px;background:var(--bpp-line-strong)}
.columns{display:grid;grid-template-columns:1fr 1fr;gap:12px}
.match{gap:8px}.match b{margin-left:auto}
.meta{grid-template-columns:2fr repeat(4,1fr);gap:12px;text-align:right;padding:16px}
.meta>span{text-align:left}.meta .bar{margin-top:6px;height:6px}
`;
function page(title: string, top: string, head: string, body: string): string {
  return `<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=720"><title>${escape(title)}</title><style>${css}</style><main><section class="shell"><header><div class="top"><div class="brand">BazaarPlusPlus</div><span>${escape(top)}</span></div><h1>${escape(title)}</h1>${head}</header>${body}</section></main></html>`;
}
const stat = (title: string, value: string, tone = '') =>
  `<div class="stat"><b${tone ? ` class="${tone}"` : ''}>${value}</b><small>${title}</small></div>`;
function cardHtml(c: Card, names: Names, art: CardArt): string {
  const name = art[c.id] ? '' : escape(nameOf(c.name || c.id, names));
  const enchant = c.enchant
    ? `<span class="enchant" style="color:${colour('enchant-' + c.enchant.toLowerCase(), 'warning')}">${escape(nameOf(c.enchant, names))}</span>`
    : '';
  const background = art[c.id]
    ? `background-image:url('${CARD_ART}/${escape(art[c.id])}')`
    : '';
  return `<div class="card" style="grid-column:span ${Math.min(Math.max(c.size, 1), 3)};border-color:${colour('tier-' + c.tier?.toLowerCase(), 'line-strong')};${background}">${name}${enchant}</div>`;
}
const row = (head: string, cards: Card[] | null, names: Names, art: CardArt) =>
  `<div class="row">${head}<div class="stage">${cards?.length ? cards.map((c) => cardHtml(c, names, art)).join('') : '<p>这局未保留最终阵容</p>'}</div></div>`;
function layoutCards(snapshot: BuildSnapshot, layout: number[][]): Card[] {
  return layout
    .map(([card, slot, tier, enchant, size]) => ({
      id: snapshot.cards[card],
      name: '',
      enchant: snapshot.enchantments[enchant] ?? null,
      size,
      slot,
      tier: TIERS[tier - 1] ?? null
    }))
    .sort((a, b) => a.slot - b.slot);
}
export interface ReportInput {
  name: string;
  runs: Run[];
  from: number;
  before: number;
  names: Names;
  art: CardArt;
  skipped: number;
  limit?: number;
}
const windowLabel = (input: ReportInput) => {
  const days = Math.ceil((input.before - input.from) / DAY);
  return days === 1 ? '今日' : `近${days}天`;
};
const time = (run: Run) =>
  run.ended === null
    ? '—'
    : new Date(run.ended + DAY / 3)
        .toISOString()
        .slice(5, 16)
        .replace('T', ' ');
const delta = (r: Run) => (r.rank === 'Legendary' ? r.delta : null);
const day = (r: Run) => (r.day === null ? '' : `D${r.day}`);
const result = (r: Run) => (scored(r) ? `${r.wins}胜` : '—');
const notes = (input: ReportInput) =>
  [
    input.limit ? `仅统计最近 ${input.limit} 份上传` : '',
    input.skipped
      ? `有 ${input.skipped} 份 Bundle 无法读取，以上是不完整统计`
      : ''
  ].filter(Boolean);
export function statsText(
  input: ReportInput,
  s = summarize(input.runs)
): string {
  const recent = input.runs
    .slice(-3)
    .toReversed()
    .map((r) =>
      [
        time(r),
        label(r.hero, input.names),
        day(r),
        perfectWin(r) ? '完美十胜' : result(r),
        delta(r) === null ? '' : signed(delta(r)!)
      ]
        .filter(Boolean)
        .join(' ')
    );
  return [
    `${input.name} · ${windowLabel(input)}（北京时间）`,
    `完成 ${s.runs} 局，十胜 ${s.tenWins}，完美 ${s.perfect}，平均 ${n(s.meanWins)} 胜`,
    `PvP ${s.wins}胜 ${s.losses}负（${pct(s.wins, s.wins + s.losses)}）`,
    s.rating
      ? `传奇 ${s.rating.start} → ${s.rating.end}（${signed(s.rating.delta)}）`
      : '',
    s.runs > 3 ? '最近 3 局' : '',
    ...recent,
    ...notes(input)
  ]
    .filter(Boolean)
    .join('\n');
}
export const ROWS = 10;
export function statsHtml(input: ReportInput): string {
  const s = summarize(input.runs);
  const rank = s.rating
    ? stat(
        '传奇分数',
        signed(s.rating.delta),
        s.rating.delta >= 0 ? 'up' : 'down'
      )
    : stat('段位', RANKS[input.runs.at(-1)?.rank ?? ''] ?? '—');
  const head = `<div class="stats">${stat('对局', String(s.runs))}${stat('十胜', String(s.tenWins))}${stat('PvP 胜率', pct(s.wins, s.wins + s.losses))}${rank}</div>`;
  const rows = input.runs
    .slice(-ROWS)
    .toReversed()
    .map((r) => {
      const change = delta(r);
      const side = `<div class="side">${heroLabel(r.hero, input.names)}<div><b>${result(r)}</b>${perfectWin(r) ? '<span class="perfect">完美</span>' : ''}</div><div>${day(r)} ${change === null ? '' : `<strong class="${change >= 0 ? 'up' : 'down'}">${signed(change)}</strong>`}</div><small>${time(r)}</small></div>`;
      return row(side, finalCards(r), input.names, input.art);
    })
    .join('');
  const foot = notes(input);
  if (s.runs > ROWS) foot.push(`显示最近 ${ROWS} 局`);
  return page(
    input.name,
    `${windowLabel(input)} · ${span(input.from, input.before)} · 北京时间`,
    head,
    rows + (foot.length ? `<p class="note">${foot.join(' · ')}</p>` : '')
  );
}
const period = (s: HeroSnapshot) =>
  `${s.window.start} 至 ${s.window.end.slice(5)} · UTC`;
const percent = (rate: number | null) => (rate === null ? '—' : pct(rate, 1));
export function heroesOverviewText(snapshot: HeroSnapshot, names: Names) {
  return [
    `英雄十胜率 · ${period(snapshot)}`,
    ...heroStandings(snapshot).map(
      (r) => `${label(r.hero, names)} ${percent(r.rate)}（${r.completed}局）`
    )
  ].join('\n');
}
export function heroesOverviewHtml(snapshot: HeroSnapshot, names: Names) {
  const rows = heroStandings(snapshot)
    .map(
      (r, i) =>
        `<span>${i + 1}　${heroLabel(r.hero, names)}<div class="bar"><div style="width:${(r.rate ?? 0) * 100}%;background:${heroColour(r.hero)}"></div></div></span><div>${r.completed}</div><b class="rate">${percent(r.rate)}</b><div>${percent(r.legend)}</div><div>${percent(r.perfect)}</div>`
    )
    .join('');
  return page(
    '英雄十胜率',
    period(snapshot),
    '',
    `<div class="meta"><span>英雄</span><small>完成局</small><small>十胜率</small><small>传奇十胜率</small><small>完美率</small>${rows}</div>`
  );
}
export function heroHtml(
  hero: string,
  snapshot: HeroSnapshot,
  builds: BuildSnapshot | null,
  names: Names,
  art: CardArt
): string {
  const all = heroBaseline(snapshot, hero);
  const rate = (segment?: string) => {
    const { runs } = segment ? heroBaseline(snapshot, hero, segment) : all;
    return pct(runs.ten_win, runs.completed);
  };
  const head = `<div class="stats" style="border-top:3px solid ${heroColour(hero)}">${stat('对局', String(all.runs.completed))}${stat('十胜率', rate())}${stat('传奇十胜率', rate('legend'))}${stat('非传奇十胜率', rate('non_legend'))}</div>`;
  const { perfect, gold, silver, bronze } = all.outcomes;
  const total = all.runs.scored;
  const parts: [string, number, string][] = [
    ['完美', perfect, 'enchant-mystical'],
    ['金 · 十胜', gold, 'tier-gold'],
    ['银', silver, 'tier-silver'],
    ['铜', bronze, 'tier-bronze'],
    ['厄运', total - perfect - gold - silver - bronze, 'text-3']
  ];
  const { known_count, sum_days } = all.ten_win_days;
  const meanDay = known_count
    ? `<small>十胜平均结束日 · D${n(sum_days / known_count)}</small>`
    : '';
  const distribution = `<div class="panel">${meanDay}<div class="bar">${parts.map(([, count, key]) => `<div style="flex:${count};background:${colour(key)}"></div>`).join('')}</div><div class="legend">${parts.map(([title, count, key]) => `<span><i style="background:${colour(key)}"></i>${title} ${pct(count, total)}</span>`).join('')}</div></div>`;
  const matchups = all.matchups
    .filter((m) => m.decided >= 5)
    .sort((a, b) => b.wins / b.decided - a.wins / a.decided);
  const group = (title: string, list: typeof matchups) =>
    `<div><b>${title}</b>${
      list
        .slice(0, 3)
        .map(
          (m) =>
            `<div class="match">${heroLabel(m.opponent_hero, names)}<b>${pct(m.wins, m.decided)}</b><small>${m.decided} 场</small></div>`
        )
        .join('') || '<p class="note">暂无对局</p>'
    }</div>`;
  const opponents = `<div class="panel columns">${group(
    '优势对局',
    matchups.filter((m) => m.wins > m.losses)
  )}${group('劣势对局', matchups.filter((m) => m.wins < m.losses).toReversed())}</div>`;
  const rows = builds?.heroes[hero]?.builds
    .slice(0, 3)
    .map(([, layout, [, wins, , p75]]) =>
      row(
        `<div class="side"><b>${wins}</b>次十胜${p75 == null ? '' : `<small>P75 · D${p75}</small>`}</div>`,
        layoutCards(builds, layout),
        names,
        art
      )
    )
    .join('');
  return page(
    label(hero, names),
    period(snapshot),
    head,
    distribution +
      opponents +
      (rows
        ? `<h2>稳定十胜阵容</h2>${rows}`
        : '<p class="note">暂无稳定十胜阵容</p>')
  );
}
