import type { RunOutcomeTier } from '@bazaarplusplus/ui/game';
import type { CodexTab } from '../features/codex/codex-model';
import type { AndroidSource } from '../features/download/installer';
import type { HeroMetricsSegment } from '../features/heroes/hero-metrics-dataset';
import type {
  ReviewBadgeId,
  ReviewBadgeRarity,
  ReviewTagId,
  ReviewTitleId
} from '../features/runs/review-ids';
import type { ReviewFilter } from '../features/runs/run-review';
import type {
  Locale,
  PrimaryNavigationPage,
  SecondaryNavigationPage,
  SpaPage
} from '../app/router';

export type AccountErrorKey =
  | 'invalid_credentials'
  | 'invalid_verification_code'
  | 'invalid_password'
  | 'password_mismatch'
  | 'email_already_registered'
  | 'game_account_already_bound'
  | 'rate_limited'
  | 'captcha_failed'
  | 'captcha_unavailable'
  | 'request_failed';

/** A name with the one line that says what it means or how it is earned. */
type NamedCopy = { name: string; description: string };

export type ReviewShareCopy = {
  open: string;
  title: string;
  close: string;
  preview: string;
  rendering: string;
  renderError: string;
  minting: string;
  linkError: string;
  copyImage: string;
  savePng: string;
  copyLink: string;
  copyId: string;
  copied: string;
  copyFailed: string;
  imageUnsupported: string;
  shareId: string;
};

export type ReviewCatalogCopy = {
  open: string;
  title: string;
  close: string;
  titles: string;
  badges: string;
  rarity: Record<ReviewBadgeRarity, string>;
  tags: string;
  earned: string;
  locked: string;
  progress: string;
  count: string;
  panel: string;
  viewAll: string;
  reviewed: string;
  /** The History page's tabs. */
  tabs: { label: string; runs: string; achievements: string };
  /** The History page's intro on the achievements tab. */
  kept: string;
};

export type RunReviewCopy = {
  heading: string;
  tooFew: string;
  matchLabel: string;
  /** Under the matched count: the 1st- and top-2 match rates. */
  matchRates: string;
  /** Under the too-few label: the scored choice count. */
  choices: string;
  keyMoments: string;
  filterLabel: string;
  filters: Record<ReviewFilter, string>;
  noMatches: string;
  yourPick: string;
  recommended: string;
  second: string;
  matched: string;
  matchedSecond: string;
  /** Shown on a 2nd pick that is on the same top line as the 1st. */
  tie: string;
  risky: string;
  winRate: string;
  winRateChart: string;
  winRateSummary: string;
  /** The prefix that tells a ten-win chance change from a match rate. */
  winRateDelta: string;
  winRateShiftDelta: string;
  winRateHold: string;
  winRateTitle: string;
  share: ReviewShareCopy;
  catalog: ReviewCatalogCopy;
  shared: {
    notFound: string;
    loadError: string;
  };
  titles: Record<ReviewTitleId, NamedCopy>;
  badges: Record<ReviewBadgeId, NamedCopy>;
  tags: Record<ReviewTagId, string>;
  /** How a moment earns its tag. */
  tagDescriptions: Record<ReviewTagId, string>;
};

type PrimaryNavCopy = Record<PrimaryNavigationPage, string>;

type SecondaryNavCopy = Record<SecondaryNavigationPage, string>;

type PageTitleKey = SpaPage;

type PageTitleCopy = Record<PageTitleKey, string>;

type ScopeCopy = {
  window: string;
  segment: string;
  segmentLabels: Record<HeroMetricsSegment, string>;
};

type CommonCopy = {
  brand: {
    name: string;
  };
  filters: string;
  primaryNavAriaLabel: string;
  languageLabel: string;
  homeAriaLabel: string;
  lastSync: string;
  footer: {
    madeWith: string;
    love: string;
    by: string;
  };
  loading: {
    title: string;
    body: string;
    progressAriaLabel: string;
  };
  error: {
    title: string;
    body: string;
    retry: string;
  };
  notFound: {
    title: string;
    backToHeroes: string;
  };
  scope: ScopeCopy;
  noValueLabel: string;
};

type HeroStatsCopy = {
  title: string;
  trend: {
    winrateTrend: string;
    title: string;
    chartAriaLabel: string;
    singleDay: string;
  };
  snapshot: {
    label: string;
    noData: string;
    title: string;
  };
  tableHeaders: {
    hero: string;
    winRate: string;
    runs: string;
    wins10w: string;
    perfect: string;
    gold: string;
    silver: string;
    bronze: string;
    misfortune: string;
    runShare: string;
    avgDays: string;
  };
  matchups: {
    title: string;
    selectedHeroLabel: string;
    lowSampleTag: string;
    sample: string;
    empty: string;
  };
  coverage: {
    someDaysUnavailable: string;
    noTrendValue: string;
  };
  unavailable: {
    title: string;
    body: string;
  };
  segmentEmpty: {
    title: string;
    body: string;
  };
};

type StatsCopy = {
  heroes: HeroStatsCopy;
};

export type DownloadPageCopy = {
  title: string;
  intro: string;
  versionLabel: string;
  versionUnavailable: string;
  adaptedGameLabel: string;
  onlineGameLabel: string;
  adapted: string;
  notAdapted: string;
  versionFailed: string;
  releaseFallbackPrefix: string;
  releaseFallbackLink: string;
  mainlandButtonLabel: string;
  windows: {
    title: string;
    arch: string;
    actionLabel: string;
    mainlandActionLabel: string;
  };
  mac: {
    title: string;
    arch: string;
    actionLabel: string;
    mainlandActionLabel: string;
  };
  android: {
    title: string;
    arch: string;
    badge: string;
    notice: string;
    sources: Record<AndroidSource, string>;
    sizeLabel: string;
    sha256Label: string;
    checksumCopy: string;
    checksumCopied: string;
    checksumFailed: string;
    actionLabel: string;
    mainlandActionLabel: string;
    feedbackGroup: string;
    feedbackCopy: string;
    feedbackCopied: string;
    stepsTitle: string;
    steps: { title: string; body: string }[];
    limitsTitle: string;
    limits: string[];
  };
  community: {
    title: string;
    linux: string;
    linkLabel: string;
  };
  releaseNotes: string;
  added: string;
  fixed: string;
  improved: string;
  dismissNotice: string;
  desktopNoteTitle: string;
  noteParagraphs: string[];
};

export type SupportPageCopy = {
  title: string;
  intro: string;
  closeLabel: string;
  wechat: {
    title: string;
    description: string;
    actionLabel: string;
    regionLabel: string;
    modalTitle: string;
    modalSubtitle: string;
    modalHint: string;
    qrAriaLabel: string;
  };
  kofi: {
    title: string;
    description: string;
    actionLabel: string;
    regionLabel: string;
  };
  supporters: {
    heading: string;
    intro: string;
    unnamedNote: string;
    emptyNote: string;
    errorNote: string;
  };
};

export type TutorialPageCopy = {
  title: string;
  intro: string;
  primaryActionLabel: string;
  secondaryActionLabel: string;
  featureHeading: string;
  features: Array<{
    title: string;
    description: string;
    details: string[];
  }>;
  installation: {
    heading: string;
    steps: Array<{
      title: string;
      description: string;
    }>;
  };
  quickStart: {
    heading: string;
    groups: Array<{
      title: string;
      description: string;
      note?: string;
      items: Array<{
        bindings: Array<{
          key: string;
          action?: string;
        }>;
        title: string;
        description: string;
      }>;
    }>;
  };
};

type CodexCopy = {
  title: string;
  subtitle: string;
  filtersLabel: string;
  tabLabel: string;
  tabs: Record<CodexTab, string>;
  searchLabel: string;
  searchPlaceholder: string;
  monsterSearchPlaceholder: string;
  resetFilters: string;
  allOption: string;
  heroFilter: string;
  tierFilter: string;
  sizeFilter: string;
  levelFilter: string;
  subKindFilter: string;
  showAllVariants: string;
  resultCount: string;
  showMore: string;
  inspect: string;
  loadingTitle: string;
  loadingBody: string;
  errorTitle: string;
  errorBody: string;
  emptyTitle: string;
  emptyBody: string;
  encountersPendingTitle: string;
  encountersPendingBody: string;
};

type LocalizedSiteCopy = {
  common: CommonCopy;
  account: {
    email: string;
    password: string;
    newPassword: string;
    confirmPassword: string;
    code: string;
    login: string;
    register: string;
    forgot: string;
    sendCode: string;
    changeEmail: string;
    registerSent: string;
    resetSent: string;
    savePassword: string;
    captchaChecking: string;
    captchaLoadFailed: string;
    verifying: string;
    errors: Record<AccountErrorKey, string>;
    game: string;
    websiteAccount: string;
    linked: string;
    unlinked: string;
    bindIntro: string;
    bindCode: string;
    generateCode: string;
    regenerateCode: string;
    copy: string;
    copied: string;
    copyFailed: string;
    expiresIn: string;
    expired: string;
    bindSteps: string;
    checkBinding: string;
    bindingPending: string;
    upgradeTitle: string;
    upgradeIntro: string;
    upgradeSteps: string;
    generateUpgradeCode: string;
    checkUpgrade: string;
    upgradePending: string;
    linkedAt: string;
    unlink: string;
    unlinkWarning: string;
    logout: string;
    logoutWarning: string;
    deleteAccount: string;
    deleteWarning: string;
    cancel: string;
    loading: string;
    loadError: string;
    retry: string;
    recordsWindow: string;
    statRuns: string;
    statTenWins: string;
    ratingChange: string;
    hero: string;
    heroRuns: string;
    avgVictories: string;
    rating: string;
    allHeroes: string;
    seasonPeak: string;
    peakMeta: string;
    ratingChart: string;
    heroBreakdown: string;
    recordsOverview: string;
    runHistory: string;
    recordDayCount: string;
    recordsUnlinked: string;
    goBind: string;
    noRuns: string;
    allRecords: string;
    backToRecords: string;
    today: string;
    yesterday: string;
    outcomes: Record<RunOutcomeTier, string>;
    winLoss: string;
    winCountLabel: string;
    lossCountLabel: string;
    pve: string;
    added: string;
    left: string;
    tierUp: string;
    detailError: string;
    notFound: string;
    streamOmitted: string;
    review: RunReviewCopy;
  };
  primaryNav: PrimaryNavCopy;
  secondaryNav: SecondaryNavCopy;
  pageTitles: PageTitleCopy;
  stats: StatsCopy;
  codex: CodexCopy;
  tutorial: TutorialPageCopy;
  download: DownloadPageCopy;
  support: SupportPageCopy;
};

const zh: LocalizedSiteCopy = {
  common: {
    brand: {
      name: 'BazaarPlusPlus'
    },
    filters: '筛选',
    primaryNavAriaLabel: '主导航',
    languageLabel: '语言',
    homeAriaLabel: 'BazaarPlusPlus 首页',
    lastSync: '最近同步',
    footer: {
      madeWith: 'Made with',
      love: 'love',
      by: 'by'
    },
    loading: {
      title: '正在准备英雄统计',
      body: '正在读取最新数据快照，请稍候。',
      progressAriaLabel: '正在加载英雄统计'
    },
    error: {
      title: '数据暂时不可用',
      body: '暂时无法读取英雄统计数据。',
      retry: '重试'
    },
    notFound: {
      title: '页面不存在',
      backToHeroes: '← 返回英雄概览'
    },
    scope: {
      window: '时间窗口',
      segment: '分段',
      segmentLabels: {
        all: '全部',
        legend: '传奇',
        non_legend: '非传奇'
      }
    },
    noValueLabel: '暂无数值'
  },
  account: {
    email: '邮箱',
    password: '密码',
    newPassword: '新密码',
    confirmPassword: '确认密码',
    code: '验证码',
    login: '登录',
    register: '注册',
    forgot: '忘记密码',
    sendCode: '发送验证码',
    changeEmail: '更换邮箱',
    registerSent:
      '如果 {email} 还没有注册，验证码已发到这个邮箱，10 分钟内有效。',
    resetSent: '如果 {email} 已经注册，验证码已发到这个邮箱，10 分钟内有效。',
    savePassword: '保存新密码',
    captchaChecking: '正在进行人机验证…',
    captchaLoadFailed: '人机验证加载失败，请检查网络后重试。',
    verifying: '验证中…',
    errors: {
      invalid_credentials: '邮箱或密码不正确。',
      invalid_verification_code: '验证码不正确或已过期。',
      invalid_password: '密码需要 8 到 128 个字符。',
      password_mismatch: '两次输入的密码不一致。',
      email_already_registered: '这个邮箱已经注册。',
      game_account_already_bound: '已经绑定了游戏账号。',
      rate_limited: '尝试次数过多。请稍后再试。',
      captcha_failed: '未能完成人机验证。请重试。',
      captcha_unavailable: '未能加载人机验证。请稍后再试。',
      request_failed: '请求失败。请重试。'
    },
    game: '游戏账号',
    websiteAccount: '网站账号',
    linked: '已绑定',
    unlinked: '未绑定',
    bindIntro:
      '绑定后可在网站查看最近 8 天的排位战绩、回放与遭遇选择复盘，并累计永久保留的称号与成就。',
    bindCode: '绑定码',
    generateCode: '生成绑定码',
    regenerateCode: '重新生成',
    copy: '复制',
    copied: '已复制',
    copyFailed: '无法自动复制，请选中绑定码后手动复制。',
    expiresIn: '{time} 后过期',
    expired: '绑定码已过期',
    bindSteps: '在游戏中打开「对局历史」，进入「BPP 账号」并输入绑定码。',
    checkBinding: '检查绑定状态',
    bindingPending: '暂未检测到绑定。请在游戏里提交绑定码后再检查。',
    upgradeTitle: '升级到新游戏账号',
    upgradeIntro:
      '游戏已切换至新账号体系。无需解绑，请用新版客户端输入升级绑定码以关联新游戏账号，原有历史战绩与复盘会自动保留。',
    upgradeSteps:
      '在新版游戏中打开「对局历史」，进入「BPP 账号」并输入绑定码完成升级。',
    generateUpgradeCode: '生成升级绑定码',
    checkUpgrade: '检查升级状态',
    upgradePending: '暂未检测到升级完成。请在新版游戏里提交绑定码后再检查。',
    linkedAt: '绑定于 {date}',
    unlink: '解绑',
    unlinkWarning:
      '解绑后，网站不再显示这个游戏账号的战绩。游戏的本地数据保留。',
    logout: '退出登录',
    logoutWarning: '退出后，需要重新登录才能查看账号和战绩。',
    deleteAccount: '删除账号',
    deleteWarning:
      '删除账号会永久删除邮箱、密码和绑定关系。已生成的复盘分享链接会按 30 天有效期自动过期，游戏的本地数据保留。',
    cancel: '取消',
    loading: '正在读取…',
    loadError: '未能读取。',
    retry: '重试',
    recordsWindow: '最近 8 天的排位局',
    statRuns: '对局',
    statTenWins: '十胜',
    ratingChange: '分数变化',
    hero: '英雄',
    heroRuns: '对局',
    avgVictories: '平均胜场',
    rating: '当前分',
    allHeroes: '全部英雄',
    seasonPeak: '赛季最高',
    peakMeta: '赛季最高 {rating}',
    ratingChart: '最近 8 天 {count} 局的{label}',
    heroBreakdown: '英雄表现',
    recordsOverview: '战绩总览',
    runHistory: '对局记录',
    recordDayCount: '{count} 局',
    recordsUnlinked:
      '绑定游戏账号后，这里显示最近 8 天的排位战绩、复盘与永久称号成就。',
    goBind: '去绑定',
    noRuns: '最近 8 天没有排位对局。',
    allRecords: '全部战绩',
    backToRecords: '返回我的战绩',
    today: '今天',
    yesterday: '昨天',
    outcomes: {
      misfortune: '惨淡旅程',
      bronze: '青铜胜利',
      silver: '白银胜利',
      gold: '黄金胜利',
      diamond: '钻石胜利'
    },
    winLoss: '{wins} 胜 {losses} 负',
    winCountLabel: '胜',
    lossCountLabel: '负',
    pve: 'PvE',
    added: '新增',
    left: '离场',
    tierUp: '升级',
    detailError: '未能读取这局的战斗详情。',
    notFound: '找不到这局。超过 8 天的对局会被删除。',
    streamOmitted: '这局的消息流过大，没有上传。',
    review: {
      heading: '遭遇选择复盘',
      tooFew: '样本不足',
      matchLabel: 'AI 一选吻合',
      matchRates: '{top1}% · 前二 {top2}%',
      choices: '共 {count} 次选择',
      keyMoments: '关键时刻',
      filterLabel: '筛选选择',
      filters: { all: '全部', highlights: '高光', pve: '野怪' },
      noMatches: '没有符合筛选的选择',
      yourPick: '你的选择',
      recommended: 'AI 一选',
      second: 'AI 二选',
      matched: '选中 AI 一选',
      matchedSecond: '选中 AI 二选',
      tie: '与 AI 一选相近',
      risky: '冒险',
      winRate: '胜率约 {percent}%',
      winRateChart: '十胜概率走势',
      winRateSummary: '最高 {peak}% · 最终 {final}%',
      winRateDelta: '十胜 {delta}',
      winRateShiftDelta: '十胜概率 {from}% → {to}%（{delta}）',
      winRateHold: '十胜概率 {value}%',
      winRateTitle: '十胜概率 {from}% → {to}%',
      share: {
        open: '分享战报',
        title: '分享战报',
        close: '关闭',
        preview: '分享图预览',
        rendering: '正在生成分享图…',
        renderError: '未能生成分享图。',
        minting: '正在创建分享链接…',
        linkError: '未能创建分享链接，仍可保存图片。',
        copyImage: '复制图片',
        savePng: '保存 PNG',
        copyLink: '复制分享链接',
        copyId: '复制分享码',
        copied: '已复制',
        copyFailed: '未能复制。',
        imageUnsupported: '这个浏览器不能复制图片，请保存 PNG。',
        shareId: 'ID: {id}'
      },
      catalog: {
        open: '称号图鉴',
        title: '称号与徽章图鉴',
        close: '关闭',
        titles: '主称号',
        badges: '徽章',
        rarity: {
          legendary: '传说',
          epic: '史诗',
          rare: '稀有',
          style: '风格'
        },
        tags: '关键时刻标签',
        earned: '本局获得',
        locked: '未点亮',
        progress: '已点亮 {count} / {total}',
        count: '×{count}',
        panel: '称号与徽章',
        viewAll: '查看全部',
        reviewed: '累计复盘 {count} 局',
        tabs: {
          label: '战绩视图',
          runs: '对局记录',
          achievements: '称号与成就'
        },
        kept: '称号与徽章永久保留，不随对局记录过期'
      },
      shared: {
        notFound: '该分享链接不存在或已过期。',
        loadError: '未能读取这份复盘。'
      },
      titles: {
        grand_calculator: {
          name: '大巴扎神算子',
          description: 'AI 一选吻合达到 75%'
        },
        god_hand_master: {
          name: '鬼才谋士',
          description: '打出至少两次神之一手，并拿下 10 胜'
        },
        maverick_master: {
          name: '野路子宗师',
          description: '选中 AI 一选不到一半，照样拿下 10 胜'
        },
        iron_merchant: {
          name: '铁算盘掌柜',
          description: 'AI 一选吻合达到 68%'
        },
        bold_merchant: {
          name: '奇谋商客',
          description: '至少五分之一的选择走了冷门路线'
        },
        bazaar_traveler: {
          name: '大巴扎行商',
          description: '走完一局，其他称号都未达成'
        }
      },
      badges: {
        buzzer_beater: {
          name: '压哨绝杀',
          description: '打到第 16 天拿下 10 胜'
        },
        flawless_sovereign: {
          name: '无瑕战神',
          description: '全程 0 负拿下 10 胜'
        },
        comeback_king: {
          name: '绝境翻盘王',
          description: '前四天至少三负，仍拿下 10 胜'
        },
        contrarian_ace: {
          name: '逆向操盘手',
          description: '单局打出至少 3 次神之一手'
        },
        hp_magician: {
          name: '锁血魔术师',
          description: '触发命运遭遇后连赢至少 4 场，并拿下 10 胜'
        },
        marathon_veteran: {
          name: '加时老兵',
          description: '打到了第 15 天'
        },
        giant_slayer: {
          name: '屠龙勇士',
          description: '挑战胜率不超过 20% 的野怪并获胜'
        },
        lucky_emperor: {
          name: '天选欧皇',
          description: '一次天选一手让十胜概率上升至少 20%'
        },
        iron_head: {
          name: '铁头勇士',
          description: '两次挑战冒险的野怪失利'
        },
        expeditioner: {
          name: '秘境探险家',
          description: '至少两次踏入秘境'
        },
        big_spender_patron: {
          name: '扫货大王',
          description: '至少 12 次遭遇，至少 65% 选了商人'
        },
        curio_hunter: {
          name: '奇遇猎人',
          description: '至少 12 次遭遇，至少 55% 选了事件'
        },
        xp_maniac: {
          name: '等级狂魔',
          description: '至少打到第 6 天，最高等级比天数高出至少 3 级'
        },
        gold_hoarder: {
          name: '囤金大户',
          description: '第 2 天起，做选择时金币中位数达到 35 以上'
        },
        daylight_spender: {
          name: '日光族',
          description: '一整局每天进入 PvP 时，金币都不超过 2'
        }
      },
      tags: {
        brilliant: '神之一手',
        lucky_hit: '天选一手',
        giant_slay: '屠龙一手',
        masterstroke: '妙手',
        bold_bet: '险招',
        missed_chance: '漏算一手'
      },
      tagDescriptions: {
        brilliant: '没选 AI 一选，十胜概率大涨，当天 PvP 获胜',
        lucky_hit: '选了 AI 极少看好的一项，十胜概率大涨',
        giant_slay: '挑战胜率不超过 20% 的野怪并获胜',
        masterstroke: '选中高把握 AI 一选，十胜概率明显上升',
        bold_bet: '走冷门路线，十胜概率上升且当天 PvP 获胜',
        missed_chance: '没选 AI 一选，十胜概率下滑'
      }
    }
  },
  primaryNav: {
    heroes: '统计',
    codex: '图鉴'
  },
  secondaryNav: {
    records: '我的战绩',
    tutorial: '教程',
    download: '下载',
    support: '支持'
  },
  pageTitles: {
    records: '我的战绩',
    run: '对局详情',
    'shared-review': '遭遇选择复盘',
    login: '登录',
    register: '注册',
    reset: '重置密码',
    account: '我的账号',
    heroes: '统计',
    codex: '游戏图鉴',
    tutorial: '教程',
    download: '下载',
    support: '支持',
    'not-found': '页面不存在'
  },
  codex: {
    title: '游戏图鉴',
    subtitle: '检索物品、技能、野怪阵容、技能训练师、商人卡池以及事件与祭坛。',
    filtersLabel: '图鉴筛选',
    tabLabel: '图鉴分类',
    tabs: {
      items: '物品',
      skills: '技能',
      monsters: '野怪',
      trainers: '训练师',
      merchants: '商人',
      events: '事件与祭坛'
    },
    searchLabel: '搜索图鉴',
    searchPlaceholder: '搜索中英文名称、标签或描述…',
    monsterSearchPlaceholder: '搜索野怪名称或其掉落的物品与技能…',
    resetFilters: '重置筛选',
    allOption: '全部',
    heroFilter: '英雄',
    tierFilter: '品质',
    sizeFilter: '尺寸',
    levelFilter: '等级',
    subKindFilter: '类型',
    showAllVariants: '包含隐藏与测试条目',
    resultCount: '共 {n} 条结果',
    showMore: '展开更多（剩余 {remaining} 条）',
    inspect: '详情',
    loadingTitle: '正在加载图鉴数据',
    loadingBody: '正在读取最新的游戏图鉴，请稍候。',
    errorTitle: '图鉴数据暂时无法加载',
    errorBody: '未能读取游戏图鉴，请刷新页面重试。',
    emptyTitle: '没有匹配的条目',
    emptyBody: '试试调整搜索词或放宽筛选条件。',
    encountersPendingTitle: '遭遇与野怪数据尚未同步',
    encountersPendingBody: '图鉴正在同步遭遇与野怪数据，请稍后再试。'
  },
  stats: {
    heroes: {
      title: '英雄统计',
      trend: {
        winrateTrend: '胜率走势与对位',
        title: '近期表现',
        chartAriaLabel: '英雄 10 胜率趋势图',
        singleDay: '目前仅有一天数据'
      },
      snapshot: {
        label: '当前快照',
        noData: '暂无数据',
        title: '胜率榜单'
      },
      tableHeaders: {
        hero: '英雄',
        winRate: '10 胜率',
        runs: '完成局数',
        wins10w: '10 胜',
        perfect: '完美',
        gold: '黄金',
        silver: '白银',
        bronze: '青铜',
        misfortune: '惨淡',
        runShare: '局数占比',
        avgDays: '平均天数'
      },
      matchups: {
        title: '对位胜率',
        selectedHeroLabel: '当前英雄 · {hero}',
        lowSampleTag: '样本不足',
        sample: '场',
        empty: '暂无对位数据'
      },
      coverage: {
        someDaysUnavailable: '部分日期暂不可用，当前结果只包含已加载日期。',
        noTrendValue: '部分日期没有可计算的趋势点。'
      },
      unavailable: {
        title: '快照暂不可用',
        body: '英雄指标快照暂不可用，请稍后刷新重试。'
      },
      segmentEmpty: {
        title: '该分段暂无数据',
        body: '当前窗口内此分段没有记录，试试其他分段。'
      }
    }
  },
  tutorial: {
    title: '使用 BazaarPlusPlus',
    intro: '了解插件功能、快捷键与安装方法。',
    primaryActionLabel: '立即下载',
    secondaryActionLabel: '赞助项目',
    featureHeading: '插件主要功能',
    features: [
      {
        title: '图鉴',
        description: '在游戏中随时查阅所有物品与技能，支持多维度的深度检索。',
        details: [
          '按英雄、品质、体型，甚至售卖商人进行精细筛选。',
          '支持跟随当前游戏天数，显示当前阶段可获取的物品。'
        ]
      },
      {
        title: '十胜阵容推荐',
        description: '在局内按当前阵容、背包与商店候选匹配十胜构筑参考。',
        details: [
          '桌面版按 Caps Lock 开关面板，Android 版通过触控入口打开。',
          '阵容种子由统计快照定期更新，本地缓存过期后在后台刷新。'
        ]
      },
      {
        title: '对局历史',
        description: '打开对局历史，回看对局记录、战斗回放和幽灵对战。',
        details: [
          '快速找回刚结束的对局和关键战斗。',
          '可查看本地保存的战斗，也能继续打开已下载的回放。'
        ]
      },
      {
        title: '云端战绩与复盘',
        description:
          '绑定 BPP 账号后，在网站查看排位战绩、遭遇选择复盘与成就。',
        details: [
          '查看最近 8 天上传的排位局、完整决策回放与十胜概率走势，并可生成 30 天分享战报。',
          '复盘获得的称号与徽章永久保留；网站还提供无需登录的游戏图鉴。'
        ]
      },
      {
        title: 'BazaarDB 自动上传',
        description: '参与社区数据共建，在结算时自动上传通关截图与阵容数据。',
        details: [
          '上传完全在后台进行，且仅在非战斗状态执行，确保游戏流畅。',
          '此功能默认关闭，可在设置中手动开启，贡献你的构筑数据。'
        ]
      },
      {
        title: '战斗状态栏',
        description: '在战斗中查看时间、暂停状态和速度控制。',
        details: [
          '适合复盘战斗节奏，或在录制时控制播放。',
          '速度按钮会在 0.50、0.67 和 1.00 倍之间切换。'
        ]
      },
      {
        title: '匿名模式',
        description: '在本地隐藏真实玩家昵称，保护隐私。',
        details: [
          '截图和录制时隐藏本地名称。',
          '直播或分享画面时保持匿名展示。'
        ]
      },
      {
        title: '排位与英雄分显示',
        description:
          '支持双徽章条、当前英雄分、名次加分数及隐私隐藏等多种展示模式。',
        details: [
          '主菜单可同时展示总榜与当前英雄的实时名次与分数，桌面版悬停可查看全部已打排位英雄的明细。',
          '对局历史同步展示青铜至传奇各段位的实时分数与分差，桌面版与 Android 版均支持。'
        ]
      },
      {
        title: '附魔与升级预览',
        description: '查看物品时提前看见附魔或升级后的变化，减少临场判断成本。',
        details: [
          '将附魔后的效果直接整合进物品提示，方便横向对比不同选择。',
          '升级预览适合在选择遭遇、调整构筑时，确认升级后的收益。'
        ]
      },
      {
        title: '中文模式与语音字幕',
        description: '按你的地区术语显示中文界面，并在局内提供角色语音字幕。',
        details: [
          '支持简体中文和台湾繁体的术语习惯，对局历史、设置与提示文案同步生效。',
          '桌面版与 Android 版均支持局内语音字幕。'
        ]
      },
      {
        title: '藏品拥有筛选',
        description:
          '在游戏藏品界面按拥有状态筛选外观，快速找出尚未入手的藏品。',
        details: [
          '在全部、未拥有与已拥有之间一键切换，覆盖英雄皮肤、棋盘、卡背与图鉴等全部藏品分类。',
          '支持与原生英雄筛选联动，桌面版与 Android 版均可用。'
        ]
      },
      {
        title: '回放录像与 OBS 直播叠层',
        description:
          '桌面版支持自动录制战斗回放，并提供开箱即用的 OBS 直播叠层。',
        details: [
          '自动将关键战斗保存为本地视频，在对局历史中一键回看或清理占用空间。',
          '支持在桌面端安装器中配置 OBS 浏览器叠层，实时展示当前对局与战绩信息。'
        ]
      }
    ],
    installation: {
      heading: '下载与安装指南',
      steps: [
        {
          title: '下载最新安装器',
          description:
            '进入下载页，桌面端选择 Windows .exe 或 macOS .dmg；Android 请按下载页的 APK 步骤安装。'
        },
        {
          title: '运行安装器',
          description:
            '请在关闭游戏后运行安装程序。已安装过的版本可直接通过安装器更新或修复，无需先卸载，也不会删除本地数据。'
        },
        {
          title: '启动游戏完成初始化',
          description: '安装完成后启动游戏一次，让 BazaarPlusPlus 完成初始化。'
        },
        {
          title: '确认插件生效',
          description:
            '主菜单设置按钮上方会出现图鉴按钮；下方游戏版本信息会显示 BPP 版本号。'
        }
      ]
    },
    quickStart: {
      heading: '实战快捷键',
      groups: [
        {
          title: '快捷入口',
          description: '打开面板或进入阵容视图。',
          items: [
            {
              bindings: [{ key: 'F8' }],
              title: '对局历史',
              description: '打开对局历史，回看对局记录、战斗回放和幽灵对战。'
            },
            {
              bindings: [{ key: 'Tab', action: '打开' }],
              title: '图鉴',
              description: '打开游戏内卡牌图鉴。'
            },
            {
              bindings: [{ key: 'Caps Lock', action: '打开' }],
              title: '十胜阵容',
              description: '对比当前卡组与十胜阵容。'
            }
          ]
        },
        {
          title: '按住预览',
          description: '查看物品提示时临时展开额外信息。',
          note: '可在游戏「设置」→「游玩设置」中重绑 Ctrl / Shift 预览键位。',
          items: [
            {
              bindings: [{ key: 'Ctrl' }],
              title: '附魔预览',
              description: '查看物品附魔后的效果。\n未始终显示时按住。'
            },
            {
              bindings: [{ key: 'Shift' }],
              title: '升级预览',
              description: '查看升级后的数值变化。\n悬停物品时按住。'
            }
          ]
        }
      ]
    }
  },
  download: {
    title: '下载 BazaarPlusPlus',
    intro: '获取 BazaarPlusPlus 最新版本。',
    versionLabel: '最新版本',
    versionUnavailable: '获取失败',
    adaptedGameLabel: '适配游戏',
    onlineGameLabel: '在线游戏',
    adapted: '已适配',
    notAdapted: '等待适配',
    versionFailed: '暂时无法获取最新版本',
    releaseFallbackPrefix: '可以前往 ',
    releaseFallbackLink: 'GitHub 发布页',
    mainlandButtonLabel: '大陆渠道',
    windows: {
      title: 'Windows',
      arch: 'x64 · Intel / AMD',
      actionLabel: '下载 .exe',
      mainlandActionLabel: 'Windows 大陆渠道'
    },
    mac: {
      title: 'macOS',
      arch: 'Apple Silicon · arm64',
      actionLabel: '下载 .dmg',
      mainlandActionLabel: 'macOS 大陆渠道'
    },
    android: {
      title: 'Android',
      arch: 'Android 10+ · arm64',
      badge: '实验版',
      notice: '功能与桌面版有差异，可能存在尚未发现的问题。',
      sources: { publisher: '发行商官网', play: 'Google Play' },
      sizeLabel: '文件大小',
      sha256Label: 'SHA-256',
      checksumCopy: '复制完整 SHA-256',
      checksumCopied: '已复制 SHA-256',
      checksumFailed: '未能复制，请手动选中校验码复制。',
      actionLabel: '下载 .apk',
      mainlandActionLabel: 'Android 大陆渠道',
      feedbackGroup: 'QQ 反馈群',
      feedbackCopy: '复制群号',
      feedbackCopied: '已复制群号',
      stepsTitle: '安装步骤',
      steps: [
        {
          title: '安装官方游戏',
          body: '从 Google Play 或发行商官网安装，保留原 App。'
        },
        {
          title: '安装 BazaarPlusPlus',
          body: '打开 APK，按提示允许安装应用。'
        },
        {
          title: '启动并登录游戏',
          body: '从 BazaarPlusPlus 启动，首次登录游戏账号。'
        }
      ],
      limitsTitle: '使用须知',
      limits: [
        '官方 App 不会被修改，购买仍在官方 App 内完成。',
        '登录状态独立保存，BazaarPlusPlus 无需单独账号。',
        '游戏更新后需等待适配。'
      ]
    },
    community: {
      title: '社区版（非官方）',
      linux:
        'Linux / Steam Proton：社区维护，BPP 团队不提供支持，问题请到该 fork 的 Issues 反馈。',
      linkLabel: 'yceachan/BazaarPlusPlus'
    },
    releaseNotes: '更新公告',
    added: '新增',
    fixed: '修复',
    improved: '改进',
    dismissNotice: '关闭公告',
    desktopNoteTitle: 'Windows 与 macOS 安装提示',
    noteParagraphs: [
      '安装或更新前请先退出游戏。已有版本可直接通过安装器更新或修复，无需先卸载，也不会删除本地数据。',
      '如果安装后未生效或被安全软件拦截，请在安装器内核对游戏目录并执行修复，或在安全软件中放行插件文件。'
    ]
  },
  support: {
    title: '支持 BazaarPlusPlus',
    intro: '你的支持会成为 BazaarPlusPlus 持续更新的动力。',
    closeLabel: '关闭',
    wechat: {
      title: '微信赞赏',
      description: '微信扫码，请 BazaarPlusPlus 喝一杯。',
      actionLabel: '查看赞赏码',
      regionLabel: '中国大陆',
      modalTitle: '请喝一杯',
      modalSubtitle: '微信赞赏',
      modalHint: '如果希望出现在支持者名单中，可以在备注里留下你的 ID。',
      qrAriaLabel: '微信赞赏二维码'
    },
    kofi: {
      title: 'Ko-fi',
      description: 'Buy BazaarPlusPlus a drink on Ko-fi.',
      actionLabel: 'Open Ko-fi',
      regionLabel: 'Global'
    },
    supporters: {
      heading: '支持者名单',
      intro: '感谢每一位支持 BazaarPlusPlus 的朋友。',
      unnamedNote: '也感谢所有未署名的支持者。',
      emptyNote: '支持者名单还在整理中，请稍后再来看看。',
      errorNote: '暂时无法加载支持者名单，请稍后再试。'
    }
  }
};

const en: LocalizedSiteCopy = {
  common: {
    brand: {
      name: 'BazaarPlusPlus'
    },
    filters: 'Filters',
    primaryNavAriaLabel: 'Primary',
    languageLabel: 'Language',
    homeAriaLabel: 'BazaarPlusPlus home',
    lastSync: 'last sync',
    footer: {
      madeWith: 'Made with',
      love: 'love',
      by: 'by'
    },
    loading: {
      title: 'Preparing hero stats',
      body: 'Reading the latest data snapshot. This should only take a moment.',
      progressAriaLabel: 'Loading hero stats'
    },
    error: {
      title: 'Stats are temporarily unavailable',
      body: "The hero stats couldn't be loaded.",
      retry: 'Try again'
    },
    notFound: {
      title: 'Page not found',
      backToHeroes: '← Back to hero overview'
    },
    scope: {
      window: 'Window',
      segment: 'Segment',
      segmentLabels: {
        all: 'All',
        legend: 'Legend',
        non_legend: 'Non-Legend'
      }
    },
    noValueLabel: 'No value'
  },
  account: {
    email: 'Email',
    password: 'Password',
    newPassword: 'New password',
    confirmPassword: 'Confirm password',
    code: 'Verification code',
    login: 'Sign in',
    register: 'Create account',
    forgot: 'Forgot password',
    sendCode: 'Send code',
    changeEmail: 'Use another email',
    registerSent:
      'If {email} is not registered yet, a code is on its way. It expires in 10 minutes.',
    resetSent:
      'If {email} is registered, a code is on its way. It expires in 10 minutes.',
    savePassword: 'Save new password',
    captchaChecking: 'Running the human check…',
    captchaLoadFailed:
      'Couldn’t load the human check. Check your connection and retry.',
    verifying: 'Checking…',
    errors: {
      invalid_credentials: 'The email or password is incorrect.',
      invalid_verification_code: 'The code is incorrect or expired.',
      invalid_password: 'Use 8 to 128 characters.',
      password_mismatch: 'The passwords don’t match.',
      email_already_registered: 'This email is already registered.',
      game_account_already_bound: 'A game account is already linked.',
      rate_limited: 'Too many attempts. Try again later.',
      captcha_failed: 'Couldn’t complete the human check. Try again.',
      captcha_unavailable: 'Couldn’t load the human check. Try again later.',
      request_failed: 'The request failed. Try again.'
    },
    game: 'Game account',
    websiteAccount: 'Website account',
    linked: 'Linked',
    unlinked: 'Not linked',
    bindIntro:
      'Link your game account to view ranked runs, replays, and encounter reviews from the last 8 days, plus permanent titles and achievements.',
    bindCode: 'Bind code',
    generateCode: 'Generate bind code',
    regenerateCode: 'Generate again',
    copy: 'Copy',
    copied: 'Copied',
    copyFailed:
      'Couldn’t copy automatically. Select the code and copy it manually.',
    expiresIn: 'Expires in {time}',
    expired: 'The bind code expired',
    bindSteps:
      'Open Game History in the game, go to BPP Account, and enter the bind code.',
    checkBinding: 'Check link status',
    bindingPending:
      'The account is still unlinked. Submit the code in the game, then check again.',
    upgradeTitle: 'Upgrade game account link',
    upgradeIntro:
      'The game has migrated to a new account ID system. Generate an upgrade bind code and submit it in the updated game client without unlinking; your historical runs and reviews stay preserved.',
    upgradeSteps:
      'Open Game History in the updated game client, go to BPP Account, and enter the bind code to upgrade.',
    generateUpgradeCode: 'Generate upgrade code',
    checkUpgrade: 'Check upgrade status',
    upgradePending:
      'The upgrade hasn’t finished yet. Submit the code in the updated game client, then check again.',
    linkedAt: 'Linked {date}',
    unlink: 'Unlink',
    unlinkWarning:
      'After unlinking, the website no longer shows this game account’s runs. Local data in the game is kept.',
    logout: 'Sign out',
    logoutWarning:
      'You’ll need to sign in again to view your account and records.',
    deleteAccount: 'Delete account',
    deleteWarning:
      'Deleting your account permanently deletes your email, password, and game link. Existing review share links expire on their 30-day schedule. Local data in the game is kept.',
    cancel: 'Cancel',
    loading: 'Loading…',
    loadError: 'Couldn’t load this page.',
    retry: 'Retry',
    recordsWindow: 'Ranked runs of the last 8 days',
    statRuns: 'Runs',
    statTenWins: '10 wins',
    ratingChange: 'Rating change',
    hero: 'Hero',
    heroRuns: 'Runs',
    avgVictories: 'Avg wins',
    rating: 'Rating',
    allHeroes: 'All heroes',
    seasonPeak: 'Season peak',
    peakMeta: 'Peak {rating}',
    ratingChart: '{label} over {count} runs in the last 8 days',
    heroBreakdown: 'Hero performance',
    recordsOverview: 'Overview',
    runHistory: 'Run history',
    recordDayCount: '{count} played',
    recordsUnlinked:
      'Link a game account to view ranked runs, encounter reviews, and permanent achievements here.',
    goBind: 'Link now',
    noRuns: 'No ranked runs in the last 8 days.',
    allRecords: 'All runs',
    backToRecords: 'Back to my records',
    today: 'Today',
    yesterday: 'Yesterday',
    outcomes: {
      misfortune: 'Misfortune journey',
      bronze: 'Bronze victory',
      silver: 'Silver victory',
      gold: 'Gold victory',
      diamond: 'Diamond victory'
    },
    winLoss: '{wins}–{losses}',
    winCountLabel: 'W',
    lossCountLabel: 'L',
    pve: 'PvE',
    added: 'New',
    left: 'Left the board',
    tierUp: 'Upgraded',
    detailError: 'Couldn’t load the battle details of this run.',
    notFound: 'This run wasn’t found. Runs older than 8 days are deleted.',
    streamOmitted: 'This run’s message stream was too large to upload.',
    review: {
      heading: 'Encounter review',
      tooFew: 'Too few choices',
      matchLabel: 'AI 1st match',
      matchRates: '{top1}% · Top 2 {top2}%',
      choices: '{count} choices',
      keyMoments: 'Key moments',
      filterLabel: 'Filter choices',
      filters: { all: 'All', highlights: 'Highlights', pve: 'Monsters' },
      noMatches: 'No choices match this filter',
      yourPick: 'Your pick',
      recommended: 'AI 1st pick',
      second: 'AI 2nd pick',
      matched: 'Picked AI 1st',
      matchedSecond: 'Picked AI 2nd',
      tie: 'Close to AI 1st pick',
      risky: 'Risky',
      winRate: 'About {percent}% to win',
      winRateChart: '10-win chance curve',
      winRateSummary: 'Peak {peak}% · Final {final}%',
      winRateDelta: '10W {delta}',
      winRateShiftDelta: '10-win chance {from}% → {to}% ({delta})',
      winRateHold: '10-win chance {value}%',
      winRateTitle: '10-win chance {from}% → {to}%',
      share: {
        open: 'Share review',
        title: 'Share review',
        close: 'Close',
        preview: 'Share image preview',
        rendering: 'Creating image…',
        renderError: 'Couldn’t create the image.',
        minting: 'Creating share link…',
        linkError:
          'Couldn’t create a share link. The image can still be saved.',
        copyImage: 'Copy image',
        savePng: 'Save PNG',
        copyLink: 'Copy link',
        copyId: 'Copy ID',
        copied: 'Copied',
        copyFailed: 'Couldn’t copy.',
        imageUnsupported:
          'This browser can’t copy images. Save the PNG instead.',
        shareId: 'ID: {id}'
      },
      catalog: {
        open: 'Titles',
        title: 'Titles and badges',
        close: 'Close',
        titles: 'Main titles',
        badges: 'Badges',
        rarity: {
          legendary: 'Legendary',
          epic: 'Epic',
          rare: 'Rare',
          style: 'Style'
        },
        tags: 'Key moment tags',
        earned: 'Earned this run',
        locked: 'Not earned',
        progress: '{count} of {total} earned',
        count: '×{count}',
        panel: 'Titles and badges',
        viewAll: 'View all',
        reviewed: 'Runs reviewed: {count}',
        tabs: {
          label: 'History view',
          runs: 'Runs',
          achievements: 'Achievements'
        },
        kept: 'Titles and badges stay after their runs expire'
      },
      shared: {
        notFound: 'This shared review link was not found or has expired.',
        loadError: 'Couldn’t load this review.'
      },
      titles: {
        grand_calculator: {
          name: 'Grand calculator',
          description: 'Matched AI 1st pick on at least 75% of choices'
        },
        god_hand_master: {
          name: 'Mastermind',
          description: 'Landed at least two brilliant plays on a 10-win run'
        },
        maverick_master: {
          name: 'Wildcard master',
          description: 'Won 10 while matching AI 1st pick under half the time'
        },
        iron_merchant: {
          name: 'Iron abacus',
          description: 'Matched AI 1st pick on at least 68% of choices'
        },
        bold_merchant: {
          name: 'Bold strategist',
          description: 'Took an off-meta line on at least a fifth of choices'
        },
        bazaar_traveler: {
          name: 'Bazaar merchant',
          description: 'Completed a run without matching a specialist title'
        }
      },
      badges: {
        buzzer_beater: {
          name: 'Buzzer beater',
          description: 'Claimed 10 wins on day 16'
        },
        flawless_sovereign: {
          name: 'Flawless sovereign',
          description: 'Finished 10 wins with zero losses'
        },
        comeback_king: {
          name: 'Comeback king',
          description: 'Won 10 after losing at least 3 of the first 4 days'
        },
        contrarian_ace: {
          name: 'Contrarian ace',
          description: 'Landed at least 3 brilliant plays in one run'
        },
        hp_magician: {
          name: 'Last-stand magician',
          description:
            'Won 4+ straight after Fate’s Door to finish with 10 wins'
        },
        marathon_veteran: {
          name: 'Overtime veteran',
          description: 'Reached day 15'
        },
        giant_slayer: {
          name: 'Giant slayer',
          description: 'Defeated a monster with a 20% or lower chance to win'
        },
        lucky_emperor: {
          name: 'Fortune’s favorite',
          description:
            'A long-shot pick raised the 10-win chance by at least 20%'
        },
        iron_head: {
          name: 'Fearless challenger',
          description: 'Lost twice to risky monster fights'
        },
        expeditioner: {
          name: 'Expeditioner',
          description: 'Entered an expedition at least twice'
        },
        big_spender_patron: {
          name: 'Big spender',
          description: 'Picked merchants on at least 65% of 12+ encounters'
        },
        curio_hunter: {
          name: 'Curio hunter',
          description: 'Picked events on at least 55% of 12+ encounters'
        },
        xp_maniac: {
          name: 'XP maniac',
          description:
            'Reached day 6+ with level at least 3 above the day count'
        },
        gold_hoarder: {
          name: 'Gold hoarder',
          description: 'Held a median of 35+ gold across day 2+ choices'
        },
        daylight_spender: {
          name: 'Empty pockets',
          description: 'Entered every PvP battle with 2 gold or less'
        }
      },
      tags: {
        brilliant: 'Brilliant',
        lucky_hit: 'Lucky hit',
        giant_slay: 'Giant slay',
        masterstroke: 'Masterstroke',
        bold_bet: 'Bold bet',
        missed_chance: 'Missed chance'
      },
      tagDescriptions: {
        brilliant:
          'Passed on AI 1st pick, the 10-win chance surged, and the day’s PvP was won',
        lucky_hit: 'Took a long-shot option and the 10-win chance surged',
        giant_slay: 'Defeated a monster with a 20% or lower chance to win',
        masterstroke:
          'Followed a high-conviction AI 1st pick to a clear 10-win chance rise',
        bold_bet:
          'Took a bold line that raised the 10-win chance and won the day’s PvP',
        missed_chance: 'Passed on AI 1st pick and the 10-win chance slipped'
      }
    }
  },
  primaryNav: {
    heroes: 'Stats',
    codex: 'Codex'
  },
  secondaryNav: {
    records: 'My records',
    tutorial: 'Tutorial',
    download: 'Download',
    support: 'Support'
  },
  pageTitles: {
    records: 'My records',
    run: 'Run',
    'shared-review': 'Encounter review',
    login: 'Sign in',
    register: 'Create account',
    reset: 'Reset password',
    account: 'My account',
    heroes: 'Hero stats',
    codex: 'Game Codex',
    tutorial: 'Tutorial',
    download: 'Download',
    support: 'Support',
    'not-found': 'Page Not Found'
  },
  codex: {
    title: 'Game Codex',
    subtitle:
      'Browse items, skills, monster boards, skill trainers, merchant pools, and events.',
    filtersLabel: 'Codex filters',
    tabLabel: 'Codex category',
    tabs: {
      items: 'Items',
      skills: 'Skills',
      monsters: 'Monsters',
      trainers: 'Trainers',
      merchants: 'Merchants',
      events: 'Events'
    },
    searchLabel: 'Search codex',
    searchPlaceholder: 'Search by name, tag, or description…',
    monsterSearchPlaceholder: 'Search monster name or dropped items/skills…',
    resetFilters: 'Reset',
    allOption: 'All',
    heroFilter: 'Hero',
    tierFilter: 'Tier',
    sizeFilter: 'Size',
    levelFilter: 'Level',
    subKindFilter: 'Kind',
    showAllVariants: 'Include unspawnable & debug entries',
    resultCount: '{n} results',
    showMore: 'Show more ({remaining} remaining)',
    inspect: 'Inspect',
    loadingTitle: 'Loading codex data',
    loadingBody: 'Reading the latest game catalog. This only takes a moment.',
    errorTitle: 'Codex data is temporarily unavailable',
    errorBody: 'The game catalog could not be loaded. Refresh to try again.',
    emptyTitle: 'No matching entries',
    emptyBody: 'Try another search term or clear one of the active filters.',
    encountersPendingTitle: 'Encounter catalog not yet published',
    encountersPendingBody:
      'The published catalog does not carry encounter and monster data yet. It will appear after the next catalog sync.'
  },
  stats: {
    heroes: {
      title: 'Hero stats',
      trend: {
        winrateTrend: 'win rate and matchups',
        title: 'Recent performance',
        chartAriaLabel: 'Hero 10-win rate chart',
        singleDay: 'Only one day of data available'
      },
      snapshot: {
        label: 'Snapshot',
        noData: 'No data',
        title: 'Win-rate ledger'
      },
      tableHeaders: {
        hero: 'Hero',
        winRate: '10W rate',
        runs: 'Runs',
        wins10w: '10W wins',
        perfect: 'Perfect',
        gold: 'Gold',
        silver: 'Silver',
        bronze: 'Bronze',
        misfortune: 'Misfortune',
        runShare: 'Run share',
        avgDays: 'Avg days'
      },
      matchups: {
        title: 'Matchups',
        selectedHeroLabel: 'Selected hero: {hero}',
        lowSampleTag: 'low sample',
        sample: 'battles',
        empty: 'No matchup data yet'
      },
      coverage: {
        someDaysUnavailable:
          'Some days are unavailable; this view includes loaded days only.',
        noTrendValue: 'Some days have no calculable trend point.'
      },
      unavailable: {
        title: 'Snapshot unavailable',
        body: 'The hero metrics snapshot is unavailable. Refresh to try again.'
      },
      segmentEmpty: {
        title: 'No data in this segment',
        body: 'No runs were recorded for this segment in the window. Try another segment.'
      }
    }
  },
  tutorial: {
    title: 'Use BazaarPlusPlus',
    intro: 'Learn about features, shortcuts, and installation.',
    primaryActionLabel: 'Download now',
    secondaryActionLabel: 'Support the project',
    featureHeading: 'What the plugin adds',
    features: [
      {
        title: 'Card collection',
        description:
          'Browse all items and skills in-game with powerful, multi-dimensional filters.',
        details: [
          'Filter precisely by Hero, Tier, Size, or even the specific Merchant.',
          'Sync with your current run day to see exactly what is available to you.'
        ]
      },
      {
        title: 'Ten-win build recommendations',
        description:
          'Match your live board, stash, and shop against ten-win endgame builds.',
        details: [
          'Toggle with Caps Lock on desktop or through the touch entry on Android.',
          'Build seeds refresh in the background from periodic statistics snapshots.'
        ]
      },
      {
        title: 'Run history',
        description:
          'Open run history to review saved runs, combat replays, and ghost battles.',
        details: [
          'Return to recent runs and key fights without leaving the game flow.',
          'Saved local battles and downloaded replays can open from history.'
        ]
      },
      {
        title: 'Cloud records and encounter review',
        description:
          'Link a BPP Account to inspect ranked runs, encounter reviews, and achievements on the website.',
        details: [
          'Review ranked runs from the last 8 days, full decision replays, and 10-win chance curves, with optional 30-day share links.',
          'Titles and badges earned from reviews are kept permanently; the website codex is open without sign-in.'
        ]
      },
      {
        title: 'BazaarDB auto upload',
        description:
          'Contribute to community data by automatically uploading your end-of-run boards and stats.',
        details: [
          'Uploads run silently in the background only when out of combat to ensure zero lag.',
          'This feature is opt-in and disabled by default. Turn it on in settings to help build the database.'
        ]
      },
      {
        title: 'Combat controls',
        description:
          'Show combat time, pause state, and speed controls during fights.',
        details: [
          'Useful for reviewing combat pacing or controlling playback while recording.',
          'Speed buttons cycle between 0.50x, 0.67x, and 1.00x.'
        ]
      },
      {
        title: 'Anonymous mode',
        description: 'Show the local player name as Anonymous.',
        details: [
          'Hide your local name in screenshots and recordings.',
          'Stay anonymous while streaming or sharing footage.'
        ]
      },
      {
        title: 'Rank and hero rating display',
        description:
          'Choose from dual-emblem plaque, hero rank and rating, overall rank and rating, or privacy-friendly modes.',
        details: [
          'Show overall and selected-hero ranks side by side on the main menu, with a desktop hover card listing every played hero.',
          'Run history displays live ratings and deltas from Bronze through Legendary on both desktop and Android.'
        ]
      },
      {
        title: 'Enchant and upgrade previews',
        description:
          'Preview how an item changes after enchantment or upgrade before committing to the choice.',
        details: [
          'Enchant previews add post-enchant values and effects to item tooltips for easier comparison.',
          'Upgrade previews help evaluate shop buys, rewards, and build changes before spending resources.'
        ]
      },
      {
        title: 'Chinese terminology and voice subtitles',
        description:
          'Display BazaarPlusPlus Chinese UI with your preferred regional terms and show in-run voice subtitles.',
        details: [
          'Supports Mainland and Taiwan terminology styles across history, settings, and item tips.',
          'In-run voice subtitles are available on both desktop and Android.'
        ]
      },
      {
        title: 'Collections ownership filter',
        description:
          'Filter the in-game Collections screen by ownership to quickly spot items you do not own yet.',
        details: [
          'Switch between All, Unowned, and Owned across hero skins, boards, card backs, albums, and every other tab.',
          'Works alongside the native hero filter on both desktop and Android.'
        ]
      },
      {
        title: 'Replay recording and OBS overlay',
        description:
          'Record combat replays automatically on desktop and configure an OBS browser overlay from the desktop app.',
        details: [
          'Save key battles as local videos that you can review or clean up directly from run history.',
          'Display live run and stats progress in OBS for streaming and recording.'
        ]
      }
    ],
    installation: {
      heading: 'Installation guide',
      steps: [
        {
          title: 'Download latest installer',
          description:
            'Open the downloads page and choose the Windows .exe or macOS .dmg for desktop, or follow the Android APK steps there.'
        },
        {
          title: 'Run the installer',
          description:
            'Close the game first. Existing installs update or repair in place without uninstalling or deleting local data.'
        },
        {
          title: 'Start the game once',
          description:
            'Launch the game once so BazaarPlusPlus can finish setup.'
        },
        {
          title: 'Confirm the plugin loaded',
          description:
            'On the main menu, a Codex button appears above the Settings button, and the game version text below shows BPP version.'
        }
      ]
    },
    quickStart: {
      heading: 'Combat hotkeys',
      groups: [
        {
          title: 'Entry controls',
          description: 'Open panels or move into build preview mode.',
          items: [
            {
              bindings: [{ key: 'F8' }],
              title: 'Game History',
              description:
                'Open recent runs, battles, and board snapshots from the lobby.'
            },
            {
              bindings: [{ key: 'Tab', action: 'Open' }],
              title: 'Codex',
              description: 'Open the in-game card collection.'
            },
            {
              bindings: [{ key: 'Caps Lock', action: 'Open' }],
              title: 'Ten-win build',
              description: 'Compare current set with ten-win builds.'
            }
          ]
        },
        {
          title: 'Preview holds',
          description:
            'Temporarily expand item tooltip details while inspecting items.',
          note: 'Rebind Ctrl / Shift preview hotkeys in Settings -> Gameplay Settings.',
          items: [
            {
              bindings: [{ key: 'Ctrl' }],
              title: 'Enchant preview',
              description:
                'Hold when always-show is off to reveal enchant changes on items.'
            },
            {
              bindings: [{ key: 'Shift' }],
              title: 'Upgrade preview',
              description:
                'Hold while checking an item to preview upgraded stats and effects.'
            }
          ]
        }
      ]
    }
  },
  download: {
    title: 'Download BazaarPlusPlus',
    intro: 'Get the latest version of BazaarPlusPlus.',
    versionLabel: 'Current version',
    versionUnavailable: 'Unavailable',
    adaptedGameLabel: 'Adapted game',
    onlineGameLabel: 'Online game',
    adapted: 'Adapted',
    notAdapted: 'Not adapted yet',
    versionFailed: 'Cannot reach the latest version right now',
    releaseFallbackPrefix: 'Try ',
    releaseFallbackLink: 'GitHub Release',
    mainlandButtonLabel: 'CN mirror',
    windows: {
      title: 'Windows',
      arch: 'x64 · Intel / AMD',
      actionLabel: 'Download .exe',
      mainlandActionLabel: 'Windows mainland mirror'
    },
    mac: {
      title: 'macOS',
      arch: 'Apple Silicon · arm64',
      actionLabel: 'Download .dmg',
      mainlandActionLabel: 'macOS mainland mirror'
    },
    android: {
      title: 'Android',
      arch: 'Android 10+ · arm64',
      badge: 'Experimental',
      notice:
        'Features differ from desktop, and undiscovered issues may remain.',
      sources: { publisher: 'Publisher', play: 'Google Play' },
      sizeLabel: 'Size',
      sha256Label: 'SHA-256',
      checksumCopy: 'Copy full SHA-256',
      checksumCopied: 'SHA-256 copied',
      checksumFailed: 'Could not copy. Select and copy the checksum manually.',
      actionLabel: 'Download .apk',
      mainlandActionLabel: 'Android mainland mirror',
      feedbackGroup: 'QQ feedback group',
      feedbackCopy: 'Copy the group number',
      feedbackCopied: 'Group number copied',
      stepsTitle: 'Installation steps',
      steps: [
        {
          title: 'Install the official game',
          body: 'Get it from Google Play or the publisher’s website. Keep the official app.'
        },
        {
          title: 'Install BazaarPlusPlus',
          body: 'Open the APK and allow app installation when prompted.'
        },
        {
          title: 'Start and sign in',
          body: 'Launch from BazaarPlusPlus. Sign in to your game account the first time.'
        }
      ],
      limitsTitle: 'Good to know',
      limits: [
        'The official app stays unchanged. Make purchases there.',
        'Sign-in is stored separately. No separate BazaarPlusPlus account is needed.',
        'After game updates, wait for BazaarPlusPlus to adapt.'
      ]
    },
    community: {
      title: 'Community builds (unofficial)',
      linux:
        "Linux / Steam Proton: community-maintained. The BPP team doesn't support it; report problems on that fork's Issues.",
      linkLabel: 'yceachan/BazaarPlusPlus'
    },
    releaseNotes: 'Release Notes',
    added: 'Added',
    fixed: 'Fixed',
    improved: 'Improved',
    dismissNotice: 'Dismiss notice',
    desktopNoteTitle: 'Windows and macOS install notes',
    noteParagraphs: [
      'Quit the game before installing or updating. Existing installs update or repair in place through the installer without uninstalling or deleting local data.',
      'If the plugin does not load or is blocked by security software, verify the game directory in the installer and run Repair, or allow the plugin files in your security software.'
    ]
  },
  support: {
    title: 'Support BazaarPlusPlus',
    intro: 'Your support helps keep BazaarPlusPlus going.',
    closeLabel: 'Close',
    wechat: {
      title: 'WeChat Pay',
      description: 'Scan to buy BazaarPlusPlus a drink.',
      actionLabel: 'Show QR code',
      regionLabel: 'CN',
      modalTitle: 'Buy BazaarPlusPlus a drink',
      modalSubtitle: 'WeChat Pay',
      modalHint:
        'Leave your ID in the payment note if you want to appear in the Supporters list.',
      qrAriaLabel: 'WeChat Pay QR code'
    },
    kofi: {
      title: 'Ko-fi',
      description: 'Buy BazaarPlusPlus a drink on Ko-fi.',
      actionLabel: 'Open Ko-fi',
      regionLabel: 'Global'
    },
    supporters: {
      heading: 'Roll call',
      intro:
        'Thanks for backing BazaarPlusPlus. Your support keeps the project moving further',
      unnamedNote:
        'And thanks to everyone who supported BazaarPlusPlus without leaving a name',
      emptyNote: 'The roll call is still being gathered — check back soon',
      errorNote:
        'Could not load the roll call right now — try again in a moment'
    }
  }
};

const messages: Record<Locale, LocalizedSiteCopy> = { zh, en };

export function getSiteCopy(locale: Locale): LocalizedSiteCopy {
  return messages[locale];
}

/** Fills named `{placeholder}` values into a copy string. */
export function fillCopy(
  template: string,
  values: Record<string, string | number>
): string {
  return template.replace(/\{(\w+)\}/g, (match, key: string) =>
    key in values ? String(values[key]) : match
  );
}

export function getPageTitle(page: PageTitleKey, locale: Locale): string {
  return `${messages[locale].pageTitles[page]} | BazaarPlusPlus`;
}

export const KOFI_URL = 'https://ko-fi.com/cauyxy';
