import aliases from '../../bazaarplusplus-analyzer/contracts/v6/hero-aliases.json';
import domain from '../../governance/domain/heroes.json';

export const HEROES = domain.heroes.map(({ id }) => id) as readonly string[];
const normalizeHeroName = (value: string) => value.trim().toLocaleLowerCase();
const aliasMap = new Map<string, string>([
  ['瓦内莎', 'Vanessa'],
  ...Object.entries(aliases.aliases as Record<string, string>).map(
    ([alias, id]) => [normalizeHeroName(alias), id] as const
  ),
  ...domain.heroes.flatMap(({ id, aliases: names, en, zh }) =>
    [id, ...names, en, zh].map((name) => [normalizeHeroName(name), id] as const)
  )
]);
export const canonicalHero = (value: string): string =>
  aliasMap.get(normalizeHeroName(value)) ?? value.trim();
export interface Names {
  cards?: Record<string, string>;
  heroes: Record<string, string>;
  names: Record<string, string>;
}
export const heroName = (hero: string, names: Names) =>
  names.heroes[hero] ?? domain.heroes.find((h) => h.id === hero)?.zh ?? hero;
export class UserError extends Error {}
export type Days = 1 | 3 | 7;
export interface Command {
  days?: Days;
  kind: '帮助' | '状态' | '下载' | '英雄' | '绑定' | '解绑' | '战绩';
  name?: string;
  hero?: string;
}
export const HELP = `@我 查自己近3天战绩，首次请发「绑定 游戏名」
@我 今日 / 3天 / 7天（周报）
@我 战绩 [游戏名] [天数]
@我 英雄 看总榜，发英雄名看详情
@我 下载 / 状态 / 解绑`;
const verbs = new Map<string, Command['kind']>([
  ['帮助', '帮助'],
  ['help', '帮助'],
  ['?', '帮助'],
  ['？', '帮助'],
  ['状态', '状态'],
  ['status', '状态'],
  ['下载', '下载'],
  ['dl', '下载'],
  ['download', '下载'],
  ['英雄', '英雄'],
  ['hero', '英雄'],
  ['heroes', '英雄'],
  ['绑定', '绑定'],
  ['bind', '绑定'],
  ['解绑', '解绑'],
  ['unbind', '解绑'],
  ['战绩', '战绩'],
  ['stats', '战绩'],
  ['me', '战绩']
]);
const windows = new Map<string, Days>([
  ['今日', 1],
  ['今天', 1],
  ['1天', 1],
  ['3天', 3],
  ['7天', 7],
  ['本周', 7],
  ['周报', 7]
]);
function heroFor(value: string, names: Names): string | undefined {
  const normalized = normalizeHeroName(value);
  if (!normalized) return undefined;
  return HEROES.find(
    (hero) =>
      hero.toLowerCase() === canonicalHero(value).toLowerCase() ||
      normalizeHeroName(names.heroes[hero] ?? '') === normalized ||
      normalizeHeroName(
        domain.heroes.find(({ id }) => id === hero)?.zh ?? ''
      ) === normalized ||
      normalizeHeroName(
        domain.heroes.find(({ id }) => id === hero)?.en ?? ''
      ) === normalized
  );
}
const unquote = (value: string) => value.replace(/^["“](.*)["”]$/, '$1');
export function parseCommand(content: string, names: Names): Command {
  const text = content
    .replace(/^\s*<@!?[^>]+>\s*/, '')
    .trim()
    .replace(/^\//, '');
  if (!text) return { kind: '战绩', days: 3 };
  const days = windows.get(text);
  if (days) return { kind: '战绩', days };
  const firstSpace = text.search(/\s/);
  const verb = firstSpace < 0 ? text : text.slice(0, firstSpace);
  const rest = firstSpace < 0 ? '' : text.slice(firstSpace).trim();
  const kind = verbs.get(verb.toLowerCase());
  if (!kind) {
    const hero = heroFor(text, names);
    if (hero) return { kind: '英雄', hero };
    throw new UserError(HELP);
  }
  if (kind === '绑定') {
    if (!rest) throw new UserError('发送「绑定 游戏名」，例如：绑定 风车小镇');
    return { kind, name: unquote(rest) };
  }
  if (kind === '英雄') {
    if (!rest) return { kind };
    const hero = heroFor(rest, names);
    if (!hero)
      throw new UserError(
        `请选择英雄：${HEROES.map((h) => heroName(h, names)).join('、')}`
      );
    return { kind, hero };
  }
  if (kind === '战绩') {
    const first = rest.split(/\s/, 1)[0];
    const last = rest.slice(rest.search(/\S*$/));
    const prefix = windows.get(first);
    const suffix = windows.get(last);
    const name = unquote(
      (prefix
        ? rest.slice(first.length)
        : suffix
          ? rest.slice(0, -last.length)
          : rest
      ).trim()
    );
    return { kind, days: prefix ?? suffix ?? 3, ...(name ? { name } : {}) };
  }
  if (rest) throw new UserError(`「${kind}」不需要参数。`);
  return { kind };
}
export const DAY = 86_400_000;
export function queryWindow(now: number, days: Days = 3) {
  const today = Math.floor((now + DAY / 3) / DAY) * DAY - DAY / 3;
  return { from: today - (days - 1) * DAY, before: now };
}
export function beijingDate(value: number): string {
  return new Date(value + DAY / 3).toISOString().slice(0, 10);
}
