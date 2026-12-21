import {
  CardDetail,
  gameTerms,
  SocketEffectDetail,
  socketEffectMeta,
  type CardTextLine,
  type CardDefinition
} from '@bazaarplusplus/ui/game';
import { card, detail, pinned } from '../cards';
import { translate, type DemoProps } from '../copy';
import data from '../demo-data/definition.json';

const questLine = (...segments: CardTextLine['segments']): CardTextLine[] => [
  { id: 0, tiers: ['Gold'], available: true, resolved: 'full', segments }
];

function questExamples(lang: DemoProps['lang']): CardDefinition[] {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const base = {
    startingTier: 'Gold' as const,
    attributes: { Gold: {} },
    lines: [],
    enchantments: {}
  };
  const branch = (keyword: string, label: string) => ({
    condition: questLine(
      { text: t('购买6件', 'Buy 6 ') },
      { keyword, label },
      { text: t('物品', ' items') }
    ),
    reward: questLine({ text: t('造成6点', 'Apply 6 ') }, { keyword, label })
  });
  return [
    {
      ...base,
      title: t('地图集', 'Atlas'),
      size: 'Medium',
      tags: ['Tool'],
      quests: [
        {
          entries: [
            {
              condition: questLine(
                { text: t('造访一个', 'Visit a ') },
                { keyword: 'Gold', label: t('黄金', 'Gold') },
                { text: t('级遭遇事件', '-tier Encounter') }
              ),
              reward: questLine(
                { text: t('出售时获得2件', 'When sold, get 2 ') },
                { keyword: 'Loot', label: t('战利品', 'Loot') },
                { text: t('物品', ' items') }
              )
            }
          ]
        },
        {
          entries: [
            {
              condition: questLine({
                text: t(
                  '造访一个钻石级遭遇事件',
                  'Visit a Diamond-tier Encounter'
                )
              }),
              reward: questLine(
                { text: t('出售时获得2点', 'When sold, gain 2 ') },
                { keyword: 'Experience', label: t('经验值', 'XP') }
              )
            }
          ]
        }
      ]
    },
    {
      ...base,
      title: t('魂石', 'Soulstone'),
      size: 'Small',
      tags: ['Relic'],
      quests: [
        {
          entries: [
            branch('Poison', t('剧毒', 'Poison')),
            branch('Burn', t('灼烧', 'Burn'))
          ]
        }
      ]
    }
  ];
}

const edgeCases: Record<
  'zh' | 'en',
  Array<{
    id: string;
    heading: string;
    tier: 'Bronze' | 'Silver' | 'Gold' | 'Diamond' | null;
    definition: CardDefinition;
  }>
> = {
  zh: [
    {
      id: 'demo-sparrow',
      heading: '冷却随品质变化（当前黄金，展示全品质阶梯）',
      tier: 'Gold',
      definition: {
        title: '信使麻雀',
        type: 'Item',
        size: 'Small',
        tags: ['Friend'],
        startingTier: 'Silver',
        attributes: {
          Silver: { CooldownMax: 6000 },
          Gold: { CooldownMax: 5000 },
          Diamond: { CooldownMax: 4000 }
        },
        lines: [
          {
            id: 0,
            tiers: ['Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'full',
            segments: [
              { keyword: 'Haste', label: '加速' },
              { text: '一件物品' },
              {
                token: '{ability.0}',
                unit: 'seconds',
                keyword: 'Haste',
                tiers: { Silver: 1, Gold: 1, Diamond: 1 }
              },
              { text: '秒' }
            ]
          },
          {
            id: 1,
            tiers: ['Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'full',
            segments: [
              { text: '为其他' },
              { keyword: 'Flying', label: '飞行' },
              { text: '物品' },
              { keyword: 'Charge', label: '充能' },
              {
                token: '{ability.1}',
                unit: 'seconds',
                keyword: 'Charge',
                tiers: { Silver: 1, Gold: 1, Diamond: 1 }
              },
              { text: '秒' }
            ]
          }
        ],
        enchantments: {}
      }
    },
    {
      id: 'demo-piggles',
      heading: '多段换行与字面 \\n\\n 兼容',
      tier: 'Bronze',
      definition: {
        title: '小圆猪发射器',
        type: 'Item',
        size: 'Medium',
        tags: ['Toy', 'Weapon'],
        startingTier: 'Bronze',
        attributes: {
          Bronze: { CooldownMax: 6000 },
          Silver: { CooldownMax: 6000 },
          Gold: { CooldownMax: 6000 },
          Diamond: { CooldownMax: 6000 }
        },
        lines: [
          {
            id: 0,
            tiers: ['Bronze', 'Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'full',
            segments: [
              { text: '造成' },
              {
                token: '{ability.1}',
                unit: 'number',
                keyword: 'Damage',
                tiers: { Bronze: 10, Silver: 20, Gold: 40, Diamond: 80 }
              },
              { keyword: 'Damage', label: '伤害' },
              { text: '\\n\\n获得' },
              {
                token: '{ability.2}',
                unit: 'number',
                keyword: 'Shield',
                tiers: { Bronze: 10, Silver: 20, Gold: 40, Diamond: 80 }
              },
              { keyword: 'Shield', label: '护盾' },
              { text: '\\n\\n获得' },
              {
                token: '{ability.3}',
                unit: 'number',
                keyword: 'Heal',
                tiers: { Bronze: 10, Silver: 20, Gold: 40, Diamond: 80 }
              },
              { keyword: 'Heal', label: '治疗' },
              { text: '\\n\\n造成' },
              {
                token: '{ability.4}',
                unit: 'number',
                keyword: 'Burn',
                tiers: { Bronze: 2, Silver: 4, Gold: 6, Diamond: 8 }
              },
              { keyword: 'Burn', label: '灼烧' }
            ]
          }
        ],
        enchantments: {}
      }
    },
    {
      id: 'demo-rage-destroy',
      heading: '怒火、暴怒、摧毁关键词与运行时动态括号清理',
      tier: null,
      definition: {
        title: '安心毯',
        type: 'Item',
        size: 'Medium',
        tags: [],
        startingTier: 'Bronze',
        attributes: {
          Bronze: { CooldownMax: 7000 },
          Silver: { CooldownMax: 6000 },
          Gold: { CooldownMax: 5000 },
          Diamond: { CooldownMax: 4000 }
        },
        lines: [
          {
            id: 0,
            tiers: ['Bronze', 'Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'full',
            segments: [
              { text: '此物品被' },
              { keyword: 'Slow', label: '减速' },
              { text: '、' },
              { keyword: 'Freeze', label: '冻结' },
              { text: '或' },
              { keyword: 'Destroy', label: '摧毁' },
              { text: '时，获得' },
              {
                token: '{ability.2}',
                unit: 'number',
                keyword: 'Rage',
                tiers: { Bronze: 10, Silver: 10, Gold: 10, Diamond: 10 }
              },
              { keyword: 'Rage', label: '怒火' }
            ]
          },
          {
            id: 1,
            tiers: ['Bronze', 'Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'partial',
            segments: [
              { text: '你的' },
              { keyword: 'Enraged', label: '暴怒' },
              { text: '时间缩短' },
              {
                token: '{aura.8}',
                unit: 'number',
                tiers: { Bronze: 1, Silver: 1, Gold: 1, Diamond: 1 }
              },
              { text: '秒 [总持续时间：' },
              { token: '{aura.9}' },
              { text: ']' }
            ]
          }
        ],
        enchantments: {}
      }
    }
  ],
  en: [
    {
      id: 'demo-sparrow',
      heading: 'Tier-scaled cooldown (Gold active with full tier ladder)',
      tier: 'Gold',
      definition: {
        title: 'Messenger Sparrow',
        type: 'Item',
        size: 'Small',
        tags: ['Friend'],
        startingTier: 'Silver',
        attributes: {
          Silver: { CooldownMax: 6000 },
          Gold: { CooldownMax: 5000 },
          Diamond: { CooldownMax: 4000 }
        },
        lines: [
          {
            id: 0,
            tiers: ['Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'full',
            segments: [
              { keyword: 'Haste', label: 'Haste' },
              { text: ' an item ' },
              {
                token: '{ability.0}',
                unit: 'seconds',
                keyword: 'Haste',
                tiers: { Silver: 1, Gold: 1, Diamond: 1 }
              },
              { text: ' second(s)' }
            ]
          },
          {
            id: 1,
            tiers: ['Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'full',
            segments: [
              { keyword: 'Charge', label: 'Charge' },
              { text: ' your other ' },
              { keyword: 'Flying', label: 'Flying' },
              { text: ' items ' },
              {
                token: '{ability.1}',
                unit: 'seconds',
                keyword: 'Charge',
                tiers: { Silver: 1, Gold: 1, Diamond: 1 }
              },
              { text: ' second' }
            ]
          }
        ],
        enchantments: {}
      }
    },
    {
      id: 'demo-piggles',
      heading: 'Multi-paragraph breaks and escaped \\n\\n',
      tier: 'Bronze',
      definition: {
        title: 'Piggles Launcher',
        type: 'Item',
        size: 'Medium',
        tags: ['Toy', 'Weapon'],
        startingTier: 'Bronze',
        attributes: {
          Bronze: { CooldownMax: 6000 },
          Silver: { CooldownMax: 6000 },
          Gold: { CooldownMax: 6000 },
          Diamond: { CooldownMax: 6000 }
        },
        lines: [
          {
            id: 0,
            tiers: ['Bronze', 'Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'full',
            segments: [
              { text: 'Deal ' },
              {
                token: '{ability.1}',
                unit: 'number',
                keyword: 'Damage',
                tiers: { Bronze: 10, Silver: 20, Gold: 40, Diamond: 80 }
              },
              { text: ' ' },
              { keyword: 'Damage', label: 'Damage' },
              { text: '\n\n' },
              { keyword: 'Shield', label: 'Shield' },
              { text: ' ' },
              {
                token: '{ability.2}',
                unit: 'number',
                keyword: 'Shield',
                tiers: { Bronze: 10, Silver: 20, Gold: 40, Diamond: 80 }
              },
              { text: '\n\n' },
              { keyword: 'Heal', label: 'Heal' },
              { text: ' ' },
              {
                token: '{ability.3}',
                unit: 'number',
                keyword: 'Heal',
                tiers: { Bronze: 10, Silver: 20, Gold: 40, Diamond: 80 }
              },
              { text: '\n\n' },
              { keyword: 'Burn', label: 'Burn' },
              { text: ' ' },
              {
                token: '{ability.4}',
                unit: 'number',
                keyword: 'Burn',
                tiers: { Bronze: 2, Silver: 4, Gold: 6, Diamond: 8 }
              }
            ]
          }
        ],
        enchantments: {}
      }
    },
    {
      id: 'demo-rage-destroy',
      heading: 'Rage, Enraged, Destroy keywords and untiered cooldown ladder',
      tier: null,
      definition: {
        title: 'Security Blanket',
        type: 'Item',
        size: 'Medium',
        tags: [],
        startingTier: 'Bronze',
        attributes: {
          Bronze: { CooldownMax: 7000 },
          Silver: { CooldownMax: 6000 },
          Gold: { CooldownMax: 5000 },
          Diamond: { CooldownMax: 4000 }
        },
        lines: [
          {
            id: 0,
            tiers: ['Bronze', 'Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'full',
            segments: [
              { text: 'When this is ' },
              { keyword: 'Slow', label: 'Slowed' },
              { text: ', ' },
              { keyword: 'Frozen', label: 'Frozen' },
              { text: ' or ' },
              { keyword: 'Destroy', label: 'Destroyed' },
              { text: ', gain ' },
              {
                token: '{ability.2}',
                unit: 'number',
                keyword: 'Rage',
                tiers: { Bronze: 10, Silver: 10, Gold: 10, Diamond: 10 }
              },
              { text: ' ' },
              { keyword: 'Rage', label: 'Rage' }
            ]
          },
          {
            id: 1,
            tiers: ['Bronze', 'Silver', 'Gold', 'Diamond'],
            available: true,
            resolved: 'partial',
            segments: [
              { text: 'You are ' },
              { keyword: 'Enraged', label: 'Enraged' },
              { text: ' for ' },
              {
                token: '{aura.8}',
                unit: 'number',
                tiers: { Bronze: 1, Silver: 1, Gold: 1, Diamond: 1 }
              },
              { text: ' second shorter [Total Duration: ' },
              { token: '{aura.9}' },
              { text: ']' }
            ]
          }
        ],
        enchantments: {}
      }
    }
  ]
};

export default function Detail({ lang }: DemoProps) {
  const first = pinned.find((p) => p.id === data.id) ?? pinned[0];
  const terms = gameTerms[lang];
  const tagLabels = data.tags[lang];
  const socketEffect = socketEffectMeta(
    '04eca54a-69bf-4874-8b6d-56d284bb58be',
    lang
  )!;

  return (
    <div className="grid gap-8">
      <section className="grid gap-3">
        <h2 className="text-bpp-title">
          {translate(
            lang,
            '标准卡牌详情与附魔',
            'Standard card detail and enchantments'
          )}
        </h2>
        {detail(lang, card(lang, first), first.id, false)}
      </section>
      <section className="grid gap-3 border-t border-bpp-line pt-6">
        <h2 className="text-bpp-title">
          {translate(lang, '槽位效果详情', 'Socket effect detail')}
        </h2>
        <SocketEffectDetail
          card={{
            name: socketEffect.title,
            art: null,
            tier: 'Gold',
            tierLabel: terms.tiers.Gold,
            enchant: null,
            enchantLabel: '',
            socketEffect
          }}
          labels={terms.card}
          titleId="socket-effect-detail-demo"
        />
      </section>
      <section className="grid gap-4 border-t border-bpp-line pt-6">
        <h2 className="text-bpp-title">
          {translate(
            lang,
            '独立任务与分支任务',
            'Independent quests and alternative branches'
          )}
        </h2>
        <div className="grid gap-4 md:grid-cols-2">
          {questExamples(lang).map((definition) => (
            <CardDetail
              key={definition.title}
              card={{
                name: definition.title ?? '',
                art: null,
                tier: 'Gold',
                tierLabel: terms.tiers.Gold,
                enchant: null,
                enchantLabel: ''
              }}
              definition={definition}
              labels={terms.card}
              tagLabels={tagLabels}
              tierLabels={terms.tiers}
              enchantLabels={terms.enchantments}
              className="content-start"
              preview
            />
          ))}
        </div>
      </section>
      <section className="grid gap-4 border-t border-bpp-line pt-6">
        <h2 className="text-bpp-title">
          {translate(
            lang,
            '阶梯冷却、换行与关键词边界样例',
            'Tiered cooldown, line breaks and keyword edge cases'
          )}
        </h2>
        <div className="grid gap-4 md:grid-cols-2">
          {edgeCases[lang].map((item) => (
            <div
              key={item.id}
              className="grid content-start gap-2 rounded-bpp-panel border border-bpp-line bg-bpp-canvas p-4"
            >
              <p className="text-bpp-small text-bpp-text-2">{item.heading}</p>
              <CardDetail
                card={{
                  name: item.definition.title ?? '',
                  art: null,
                  tier: item.tier,
                  tierLabel: item.tier ? terms.tiers[item.tier] : '',
                  enchant: null,
                  enchantLabel: ''
                }}
                definition={item.definition}
                labels={terms.card}
                tagLabels={tagLabels}
                tierLabels={terms.tiers}
                enchantLabels={terms.enchantments}
                preview
              />
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}
