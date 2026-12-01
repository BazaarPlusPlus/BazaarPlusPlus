import {
  AlertIcon,
  CloseIcon,
  CompassIcon,
  ErrorIcon,
  InboxIcon,
  InfoIcon,
  SpinnerIcon,
  StatusBanner,
  SuccessIcon,
  WarningIcon
} from '@bazaarplusplus/ui';
import { useCardCatalog } from '@bazaarplusplus/ui/game';
import pinned from '../demo-data/card-art.json';
import { translate, type DemoProps } from '../copy';

const nativeIconGroups = [
  [
    'combat-effects',
    '战斗效果',
    'Combat effects',
    [
      'damage',
      'crit',
      'burn',
      'poison',
      'freeze',
      'slow',
      'destroy',
      'heal',
      'regen',
      'shield',
      'lifesteal'
    ]
  ],
  [
    'item-mechanics',
    '装备机制',
    'Item mechanics',
    [
      'cooldown',
      'charge',
      'haste',
      'ammo',
      'reload',
      'multicast',
      'repeatable',
      'flying',
      'fusion',
      'transform',
      'upgrade'
    ]
  ],
  [
    'resources-and-stats',
    '资源与属性',
    'Resources and stats',
    [
      'coins',
      'stat-coins',
      'income',
      'reroll',
      'gem',
      'health',
      'stat-health',
      'xp',
      'strength',
      'toughness',
      'joy',
      'tempo'
    ]
  ],
  [
    'rank-and-trophies',
    '段位与奖杯',
    'Ranks and trophies',
    [
      'rank-bronze',
      'rank-silver',
      'rank-gold',
      'rank-diamond',
      'rank-legendary',
      'trophy-bronze',
      'trophy-silver',
      'trophy-gold',
      'trophy-diamond',
      'prestige',
      'prestige-broken'
    ]
  ],
  ['game-alerts', '提示与警告', 'Prompts and warnings', ['caution', 'warning']]
] as const;

const catalogIconKeys = new Set(pinned.icons);
const groupedKeys = new Set<string>(
  nativeIconGroups.flatMap((group) => group[3])
);
const visibleNativeIconGroups = [
  ...nativeIconGroups,
  [
    'other-game-icons',
    '其他游戏图标',
    'Other game icons',
    [...catalogIconKeys].filter((key) => !groupedKeys.has(key))
  ]
] as const;

const statusIcons = [
  [InfoIcon, '信息', 'Information', '提供补充信息', 'Adds context'],
  [
    WarningIcon,
    '警告',
    'Warning',
    '提示继续前需要留意的情况',
    'Flags a condition to review before continuing'
  ],
  [
    ErrorIcon,
    '错误',
    'Error',
    '操作失败，需要处理或重试',
    'Marks a failure that needs attention or a retry'
  ],
  [
    SuccessIcon,
    '成功',
    'Success',
    '确认操作完成',
    'Confirms a completed action'
  ],
  [
    AlertIcon,
    '注意',
    'Alert',
    '目前同时用于错误面板和下载警告',
    'Currently used in both error panels and download warnings'
  ]
] as const;

const otherIcons = [
  [CloseIcon, '关闭', 'Close', '关闭对话框', 'Dismisses a dialog'],
  [
    CompassIcon,
    '入口',
    'Entry point',
    '引导进入下一步',
    'Points to a next step'
  ],
  [InboxIcon, '空状态', 'Empty state', '当前没有记录', 'Indicates no records'],
  [
    SpinnerIcon,
    '加载中',
    'Loading',
    '等待结果返回',
    'Indicates work in progress'
  ]
] as const;

export default function Demo({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const { icon, heroIcon } = useCardCatalog();
  return (
    <div className="grid gap-8">
      <section className="grid gap-6" aria-labelledby="game-asset-icons">
        <h2 id="game-asset-icons" className="text-bpp-title">
          {t('游戏原生图标', 'Game asset icons')}
        </h2>
        {visibleNativeIconGroups.map(([id, zh, en, keys]) => {
          const visible = keys.filter((key) => catalogIconKeys.has(key));
          if (!visible.length) return null;
          return (
            <section key={id} className="grid gap-2" aria-labelledby={id}>
              <h3 id={id} className="font-semibold">
                {t(zh, en)}
              </h3>
              <ul className="grid grid-cols-[repeat(auto-fill,minmax(min(100%,9rem),1fr))] gap-x-4 gap-y-1">
                {visible.map((name) => {
                  const src = icon(name);
                  return (
                    <li
                      key={name}
                      className="flex min-w-0 items-center gap-2 border-b border-bpp-line py-2"
                    >
                      <span className="grid size-6 shrink-0 place-items-center">
                        {src && (
                          <img
                            src={src}
                            alt=""
                            width={24}
                            height={24}
                            className="size-6 object-contain"
                          />
                        )}
                      </span>
                      <code className="wrap-anywhere text-bpp-small text-bpp-text-2">
                        {name}
                      </code>
                    </li>
                  );
                })}
              </ul>
            </section>
          );
        })}
      </section>
      <section className="grid gap-4" aria-labelledby="hero-icons">
        <h2 id="hero-icons" className="text-bpp-title">
          {t('英雄图标', 'Hero icons')}
        </h2>
        <ul className="grid grid-cols-2 gap-x-4 gap-y-2 sm:grid-cols-4 xl:grid-cols-8">
          {Object.entries(pinned.heroes).map(([hero, variants]) => (
            <li key={hero} className="grid gap-2 border-b border-bpp-line py-2">
              <span className="flex h-10 items-center gap-2">
                {(['portrait', 'emblem'] as const).map((variant) => {
                  const src = variants.includes(variant)
                    ? heroIcon(hero, variant)
                    : null;
                  return (
                    src && (
                      <img
                        key={variant}
                        src={src}
                        alt={
                          variant === 'portrait'
                            ? t('头像', 'Portrait')
                            : t('徽章', 'Emblem')
                        }
                        width={40}
                        height={40}
                        className="size-10 object-contain"
                      />
                    )
                  );
                })}
              </span>
              <code className="wrap-anywhere text-bpp-small text-bpp-text-2">
                {hero}
              </code>
            </li>
          ))}
        </ul>
      </section>
      <div className="grid gap-6 lg:grid-cols-2">
        {(
          [
            [t('状态', 'Status'), statusIcons],
            [t('操作与反馈', 'Actions and feedback'), otherIcons]
          ] as const
        ).map(([heading, icons]) => (
          <section key={heading} className="min-w-0" aria-label={heading}>
            <div className="flex items-baseline justify-between gap-3 border-b border-bpp-line pb-2">
              <h2 className="text-bpp-title">{heading}</h2>
              <span className="shrink-0 text-bpp-small text-bpp-text-2">
                16 / 24 px
              </span>
            </div>
            <ul className="divide-y divide-bpp-line">
              {icons.map(([Icon, zh, en, useZh, useEn]) => (
                <li key={en} className="flex items-center gap-3 py-3">
                  <span className="flex min-w-0 flex-1 flex-col">
                    <span className="font-semibold">{t(zh, en)}</span>
                    <span className="text-bpp-small text-bpp-text-2">
                      {t(useZh, useEn)}
                    </span>
                  </span>
                  <Icon size={16} className="shrink-0" />
                  <Icon size={24} className="shrink-0" />
                </li>
              ))}
            </ul>
          </section>
        ))}
      </div>
      <section className="grid gap-3">
        <h2 className="text-bpp-title">
          {t('警告与错误的用法提案', 'Proposed warning and error usage')}
        </h2>
        <StatusBanner
          tone="warning"
          message={t(
            '当前游戏版本尚未适配。',
            'The current game version is not yet supported.'
          )}
        />
        <StatusBanner
          tone="error"
          message={t('下载失败，请重试。', 'Download failed. Try again.')}
        />
      </section>
    </div>
  );
}
