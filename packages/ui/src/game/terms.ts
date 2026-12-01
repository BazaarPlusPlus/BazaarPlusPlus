import type { CardDetailLabels } from './CardDetail';
import type { EncounterCatalogKind } from './encounter-types';
import type { CardGemKind, CardTier, Enchantment } from './types';

export type GameLocale = 'en' | 'zh';

const chineseRanks = new Map([
  ['bronze', '青铜'],
  ['silver', '白银'],
  ['gold', '黄金'],
  ['diamond', '钻石'],
  ['master', '大师'],
  ['masters', '大师'],
  ['legend', '传说'],
  ['legendary', '传说']
]);

export function rankLabel(
  rank: string | null | undefined,
  label: string | null | undefined,
  locale: GameLocale | undefined
): string | undefined {
  const explicit = label?.trim();
  const raw = rank?.trim();
  if (explicit || !raw || locale !== 'zh') return explicit || raw;
  const prefix = /^[a-z]+/i.exec(raw)?.[0];
  const localized = prefix && chineseRanks.get(prefix.toLowerCase());
  return prefix && localized ? localized + raw.slice(prefix.length) : raw;
}

/** The game's words both products show: card terms and the Run replay's labels. */
export type GameTerms = {
  tiers: Record<CardTier, string>;
  enchantments: Record<Enchantment, string>;
  stats: Record<CardGemKind, string> & { multicast: string; ammo: string };
  card: CardDetailLabels & { close: string };
  day: string;
  pvp: string;
  win: string;
  loss: string;
  skills: string;
  missingBoard: string;
  emptyBoard: string;
  missingSkills: string;
  emptySkills: string;
  moreSkills: string;
  fewerSkills: string;
  loading: string;
  encounter: {
    kinds: Record<EncounterCatalogKind, string>;
    level: string;
    health: string;
    goldReward: string;
    xpReward: string;
    board: string;
    skills: string;
    drops: string;
    options: string;
    spawns: string;
    offerPool: string;
    offerPoolCount: string;
    offerPoolEmpty: string;
    showAllPool: string;
    slots: string;
    reroll: string;
    free: string;
    multiBuy: string;
    forcedTiers: string;
    allHeroes: string;
    heroFilter: string;
    enchantBehavior: string;
    enchantRandomBehavior: string;
    upgradeBehavior: string;
    cost: string;
    back: string;
    unavailable: string;
    dayMin: string;
    dayRange: string;
    itemsCount: string;
    skillsCount: string;
    commonHero: string;
  };
  replay: {
    decisions: string;
    board: string;
    stash: string;
    unknown: string;
    empty: string;
    pickedFrom: string;
    alternatives: string;
    alternativesCaption: string;
    chosen: string;
    goldTotal: string;
    healthTotal: string;
    level: string;
    resultOffer: string;
    rerollResults: string;
    rerollCaption: string;
    previous: string;
    next: string;
    previousDay: string;
    nextDay: string;
    dayNav: string;
    passedOver: string;
    skipped: string;
    soldImmediately: string;
    opponent: string;
    player: string;
    opponentBoard: string;
    opponentSkills: string;
    playerBoard: string;
    playerSkills: string;
    added: string;
    upgraded: string;
    removed: string;
    changesEmpty: string;
    record: string;
    maxHealth: string;
    combat: string;
    unknownDay: string;
    hour: string;
    visited: string;
    fought: string;
    noVisits: string;
    moves: string;
    gold: string;
    goldCost: string;
    net: string;
    health: string;
    attempted: string;
    noResponse: string;
    undecoded: string;
    error: string;
    frame: string;
    rawFrames: string;
    downloadBytes: string;
    downloadAll: string;
    kinds: Record<
      | 'shop'
      | 'event'
      | 'monster'
      | 'pvp'
      | 'pedestal'
      | 'encounter'
      | 'activity'
      | 'levelUp'
      | 'loot',
      string
    >;
    verbs: Record<
      | 'start'
      | 'reconnect'
      | 'chose'
      | 'bought'
      | 'picked'
      | 'sold'
      | 'rerolled'
      | 'moved'
      | 'skill'
      | 'upgraded'
      | 'enchanted'
      | 'committed'
      | 'left'
      | 'other',
      string
    >;
  };
};

export const gameTerms: Record<GameLocale, GameTerms> = {
  en: {
    tiers: {
      Bronze: 'Bronze',
      Silver: 'Silver',
      Gold: 'Gold',
      Diamond: 'Diamond',
      Legendary: 'Legendary'
    },
    enchantments: {
      Deadly: 'Deadly',
      Ethereal: 'Ethereal',
      Fiery: 'Fiery',
      Golden: 'Golden',
      Heavy: 'Heavy',
      Icy: 'Icy',
      Mystical: 'Mystical',
      Obsidian: 'Obsidian',
      Radiant: 'Radiant',
      Restorative: 'Restorative',
      Shielded: 'Shielded',
      Shiny: 'Shiny',
      Tiny: 'Tiny',
      Toxic: 'Toxic',
      Turbo: 'Turbo',
      Mossy: 'Mossy'
    },
    stats: {
      damage: 'Damage',
      burn: 'Burn',
      heal: 'Heal',
      shield: 'Shield',
      poison: 'Poison',
      regen: 'Regeneration',
      lifesteal: 'Lifesteal',
      multicast: 'Multicast',
      ammo: 'Ammo'
    },
    card: {
      close: 'Close',
      enchantments: 'Enchantments',
      allEnchantments: 'Show all enchantments',
      sizes: { Small: 'Small', Medium: 'Medium', Large: 'Large' },
      ammo: 'Ammo',
      cooldown: 'Cooldown',
      seconds: 's',
      unavailable: 'Unavailable'
    },
    day: 'Day {n}',
    pvp: 'PvP',
    win: 'Win',
    loss: 'Loss',
    skills: 'Skills',
    missingBoard: 'Board not recorded',
    emptyBoard: 'Empty board',
    missingSkills: 'Skills not recorded',
    emptySkills: 'No skills',
    moreSkills: 'Show {n} more',
    fewerSkills: 'Show fewer skills',
    loading: 'Loading…',
    replay: {
      decisions: 'Run replay',
      board: 'Board',
      stash: 'Stash',
      unknown: 'State unavailable',
      empty: 'Empty',
      pickedFrom: 'Picked from',
      alternatives: 'Alternatives ({n})',
      alternativesCaption: 'Options',
      chosen: 'Chosen',
      goldTotal: 'Gold',
      healthTotal: 'Health',
      level: 'Level',
      resultOffer: 'Offered',
      rerollResults: 'Reroll results',
      rerollCaption: 'Reroll',
      previous: 'Previous',
      next: 'Next',
      previousDay: 'Previous day',
      nextDay: 'Next day',
      dayNav: 'Day navigation',
      passedOver: 'Passed over {n}',
      skipped: 'Skipped {n}',
      soldImmediately: 'sold immediately',
      opponent: 'Opponent',
      player: 'Player',
      opponentBoard: 'Opponent board',
      opponentSkills: 'Opponent skills',
      playerBoard: 'Your board',
      playerSkills: 'Your skills',
      added: 'New',
      upgraded: 'Upgraded',
      removed: 'Sold',
      changesEmpty: 'No changes recorded',
      record: 'Record',
      maxHealth: '{n} HP',
      combat: 'Combat',
      unknownDay: 'Unknown day',
      hour: 'Hour {n}',
      visited: 'Visited {name}',
      fought: 'Fought {name}',
      noVisits: 'No decisions recorded for this run.',
      moves: 'Moved ×{n}',
      gold: '{n} gold',
      goldCost: 'Cost {n} gold',
      net: 'net {n} gold',
      health: '{n} health',
      attempted: 'Not applied',
      noResponse: 'No response',
      undecoded: 'Unreadable message',
      error: 'Couldn’t read this run’s message stream.',
      frame: 'Frame sequence',
      rawFrames: 'Raw frames',
      downloadBytes: 'Download bytes',
      downloadAll: 'Download all frames',
      kinds: {
        shop: 'Shop',
        event: 'Event',
        monster: 'Monster',
        pvp: 'PvP',
        pedestal: 'Pedestal',
        encounter: 'Encounter',
        activity: 'Between encounters',
        levelUp: 'Level up',
        loot: 'Loot'
      },
      verbs: {
        start: 'Started',
        reconnect: 'Reconnected',
        chose: 'Chose',
        bought: 'Bought',
        picked: 'Took',
        sold: 'Sold',
        rerolled: 'Rerolled',
        moved: 'Moved',
        skill: 'Learned',
        upgraded: 'Upgraded',
        enchanted: 'Enchanted',
        committed: 'Committed',
        left: 'Left',
        other: 'Command'
      }
    },
    encounter: {
      kinds: {
        monster: 'Monster',
        trainer: 'Trainer',
        merchant: 'Merchant',
        event: 'Event',
        pedestal: 'Pedestal'
      },
      level: 'Lv. {n}',
      health: '{n} HP',
      goldReward: '{n} Gold',
      xpReward: '{n} XP',
      board: 'Board',
      skills: 'Skills',
      drops: 'Possible drops',
      options: 'Choices',
      spawns: 'Leads to',
      offerPool: 'Offer pool',
      offerPoolCount: '{n} possible offers',
      offerPoolEmpty: 'No matching cards in this hero pool.',
      showAllPool: 'Show all {n}',
      slots: '{n} slots',
      reroll: 'Reroll {cost}g ({max}×)',
      free: 'Free pick',
      multiBuy: 'Buy multiple',
      forcedTiers: 'Forced tier',
      allHeroes: 'All heroes',
      heroFilter: 'Filter pool by hero',
      enchantBehavior: 'Enchants an item with {enchant}',
      enchantRandomBehavior: 'Applies a random enchantment',
      upgradeBehavior: 'Upgrades an eligible card',
      cost: '{n}g',
      back: 'Back',
      unavailable: 'Encounter details are unavailable in this catalog.',
      dayMin: 'Day {min}+',
      dayRange: 'Day {min}–{max}',
      itemsCount: '{n} items',
      skillsCount: '{n} skills',
      commonHero: 'Neutral'
    }
  },
  zh: {
    tiers: {
      Bronze: '青铜',
      Silver: '白银',
      Gold: '黄金',
      Diamond: '钻石',
      Legendary: '传奇'
    },
    enchantments: {
      Deadly: '致命',
      Ethereal: '空灵',
      Fiery: '炽焰',
      Golden: '黄金',
      Heavy: '沉重',
      Icy: '寒冰',
      Mystical: '神秘',
      Obsidian: '黑曜石',
      Radiant: '辉耀',
      Restorative: '回复',
      Shielded: '护盾',
      Shiny: '闪亮',
      Tiny: '迷你',
      Toxic: '毒素',
      Turbo: '疾速',
      Mossy: '长青'
    },
    stats: {
      damage: '伤害',
      burn: '灼烧',
      heal: '治疗',
      shield: '护盾',
      poison: '中毒',
      regen: '再生',
      lifesteal: '吸血',
      multicast: '多重施放',
      ammo: '弹药'
    },
    card: {
      close: '关闭',
      enchantments: '附魔',
      allEnchantments: '显示全部附魔',
      sizes: { Small: '小型', Medium: '中型', Large: '大型' },
      ammo: '弹药',
      cooldown: '冷却',
      seconds: '秒',
      unavailable: '不可用'
    },
    day: '第 {n} 天',
    pvp: 'PvP',
    win: '胜',
    loss: '负',
    skills: '技能',
    missingBoard: '未记录阵容',
    emptyBoard: '空阵容',
    missingSkills: '未记录技能',
    emptySkills: '无技能',
    moreSkills: '再显示 {n} 个技能',
    fewerSkills: '收起技能',
    loading: '正在读取…',
    replay: {
      decisions: '整局回放',
      board: '阵容',
      stash: '储物箱',
      unknown: '状态未知',
      empty: '空',
      pickedFrom: '选择范围',
      alternatives: '备选 {n} 项',
      alternativesCaption: '备选',
      chosen: '已选',
      goldTotal: '金币',
      healthTotal: '生命',
      level: '等级',
      resultOffer: '备选',
      rerollResults: '刷新结果',
      rerollCaption: '刷新',
      previous: '上一步',
      next: '下一步',
      previousDay: '上一天',
      nextDay: '下一天',
      dayNav: '按天切换',
      passedOver: '未购买 {n} 件',
      skipped: '未选择 {n} 项',
      soldImmediately: '同次出售',
      opponent: '对手',
      player: '我方',
      opponentBoard: '对手阵容',
      opponentSkills: '对手技能',
      playerBoard: '我方阵容',
      playerSkills: '我方技能',
      added: '新增',
      upgraded: '升级',
      removed: '出售',
      changesEmpty: '暂无变更记录',
      record: '战绩',
      maxHealth: '{n} 生命',
      combat: '战斗',
      unknownDay: '日期未知',
      hour: '第 {n} 小时',
      visited: '拜访 {name}',
      fought: '迎战 {name}',
      noVisits: '没有记录这一局的决策。',
      moves: '移动 {n} 次',
      gold: '{n} 金币',
      goldCost: '花费 {n} 金币',
      net: '净 {n} 金币',
      health: '{n} 生命',
      attempted: '未生效',
      noResponse: '无响应',
      undecoded: '无法读取的消息',
      error: '未能读取这局的消息流。',
      frame: '消息序号',
      rawFrames: '原始消息',
      downloadBytes: '下载字节',
      downloadAll: '下载全部消息',
      kinds: {
        shop: '商店',
        event: '事件',
        monster: '怪物',
        pvp: 'PvP',
        pedestal: '祭坛',
        encounter: '遭遇',
        activity: '遭遇之间',
        levelUp: '升级',
        loot: '战利品'
      },
      verbs: {
        start: '开局',
        reconnect: '重新连接',
        chose: '选择',
        bought: '购买',
        picked: '获得',
        sold: '出售',
        rerolled: '刷新',
        moved: '移动',
        skill: '学会',
        upgraded: '升级',
        enchanted: '附魔',
        committed: '提交',
        left: '离开',
        other: '指令'
      }
    },
    encounter: {
      kinds: {
        monster: '野怪',
        trainer: '训练师',
        merchant: '商人',
        event: '事件',
        pedestal: '祭坛'
      },
      level: '{n} 级',
      health: '{n} 生命',
      goldReward: '{n} 金币',
      xpReward: '{n} 经验',
      board: '野怪阵容',
      skills: '野怪技能',
      drops: '可能掉落',
      options: '事件选项',
      spawns: '可能触发',
      offerPool: '可刷出卡池',
      offerPoolCount: '共 {n} 张可刷出',
      offerPoolEmpty: '当前英雄池内暂无匹配卡牌。',
      showAllPool: '展开全部 {n} 张',
      slots: '{n} 个栏位',
      reroll: '刷新 {cost} 金（{max} 次）',
      free: '免费选取',
      multiBuy: '可多次购买',
      forcedTiers: '固定品质',
      allHeroes: '全部英雄',
      heroFilter: '按英雄筛选卡池',
      enchantBehavior: '为一件物品赋予{enchant}附魔',
      enchantRandomBehavior: '为一件物品赋予随机附魔',
      upgradeBehavior: '升级一件符合条件的卡牌',
      cost: '{n} 金',
      back: '返回',
      unavailable: '当前目录暂未包含遭遇详情。',
      dayMin: '第 {min} 天起',
      dayRange: '第 {min}–{max} 天',
      itemsCount: '{n} 件物品',
      skillsCount: '{n} 个技能',
      commonHero: '中立'
    }
  }
};

/** Localized fallback labels for GameData hiddenTags not present in Card Text `tagLabels`. */
export const hiddenTagLabels: Readonly<
  Record<GameLocale, Readonly<Record<string, string>>>
> = {
  en: {
    Burn: 'Burn',
    Poison: 'Poison',
    Shield: 'Shield',
    Heal: 'Heal',
    Regen: 'Regeneration',
    Damage: 'Damage',
    Freeze: 'Freeze',
    Slow: 'Slow',
    Haste: 'Haste',
    Crit: 'Crit',
    Ammo: 'Ammo',
    Economy: 'Economy',
    Gold: 'Gold',
    Health: 'Health',
    HealthMax: 'Max Health',
    Lifesteal: 'Lifesteal',
    Cooldown: 'Cooldown',
    Charge: 'Charge',
    Multicast: 'Multicast',
    Value: 'Value',
    Income: 'Income',
    ShieldReference: 'Shield',
    DamageReference: 'Damage',
    BurnReference: 'Burn',
    PoisonReference: 'Poison',
    HealReference: 'Heal',
    RegenReference: 'Regeneration',
    FreezeReference: 'Freeze',
    SlowReference: 'Slow',
    HasteReference: 'Haste',
    AmmoReference: 'Ammo',
    PotionReference: 'Potion',
    CritReference: 'Crit',
    HealthReference: 'Health',
    ValueReference: 'Value'
  },
  zh: {
    Burn: '灼烧',
    Poison: '中毒',
    Shield: '护盾',
    Heal: '治疗',
    Regen: '再生',
    Damage: '伤害',
    Freeze: '冻结',
    Slow: '减速',
    Haste: '加速',
    Crit: '暴击',
    Ammo: '弹药',
    Economy: '经济',
    Gold: '金币',
    Health: '生命',
    HealthMax: '最大生命',
    Lifesteal: '吸血',
    Cooldown: '冷却',
    Charge: '充能',
    Multicast: '多重施放',
    Value: '价值',
    Income: '收入',
    ShieldReference: '护盾',
    DamageReference: '伤害',
    BurnReference: '灼烧',
    PoisonReference: '中毒',
    HealReference: '治疗',
    RegenReference: '再生',
    FreezeReference: '冻结',
    SlowReference: '减速',
    HasteReference: '加速',
    AmmoReference: '弹药',
    PotionReference: '药水',
    CritReference: '暴击',
    HealthReference: '生命',
    ValueReference: '价值'
  }
};

/** Fills `{name}` placeholders; an unknown one stays as written. */
export function fillTerm(
  template: string,
  values: Record<string, string | number>
): string {
  return template.replace(/\{(\w+)\}/g, (match, key: string) =>
    key in values ? String(values[key]) : match
  );
}
