import {
  CardTile,
  useCardCatalog,
  type CardStats,
  enchantments,
  type Enchantment
} from '@bazaarplusplus/ui/game';
import { card, pinned } from '../cards';
import { type DemoProps, translate } from '../copy';

const FIXED_FX_TIME = 2.25;
const effects: readonly (readonly [Enchantment | null, number])[] = [
  ...enchantments.map((enchant, index) => [enchant, index] as const),
  [null, enchantments.length]
];

const badges: readonly CardStats[] = [
  { gems: [{ kind: 'damage', value: 8 }] },
  {
    gems: [
      { kind: 'damage', value: 18 },
      { kind: 'burn', value: 6 }
    ],
    multicast: 2
  },
  {
    gems: [
      { kind: 'heal', value: 42 },
      { kind: 'shield', value: 60 },
      { kind: 'poison', value: 12 }
    ],
    multicast: 3,
    ammo: { current: 4, max: 9 }
  }
];

export default function EnchantmentFx({ lang }: DemoProps) {
  const { socketFx } = useCardCatalog();
  const t = (zh: string, en: string) => translate(lang, zh, en);
  return (
    <div className="grid gap-6">
      <section className="grid gap-2" aria-labelledby="fx-fixed-time-title">
        <h2 className="text-bpp-title" id="fx-fixed-time-title">
          {t('固定时间采样', 'Fixed-time samples')}
        </h2>
        <p className="text-bpp-body text-bpp-text-2">
          {t(
            `所有效果在 ${FIXED_FX_TIME.toFixed(2)}s 渲染，方便逐像素比较。`,
            `Every effect is rendered at ${FIXED_FX_TIME.toFixed(2)}s for repeatable visual comparison.`
          )}
        </p>
        <div className="gallery fx-gallery">
          {effects.map(([enchant, index]) => {
            const shown = card(lang, pinned[index], enchant);
            return (
              <figure
                className={`grid gap-2 fx-figure fx-size-${shown.size}`}
                key={enchant ?? 'plain'}
              >
                <CardTile card={{ ...shown, fxTime: FIXED_FX_TIME }} />
                <figcaption className="text-bpp-caption text-bpp-text-2">
                  {enchant ? shown.enchantLabel : t('未附魔', 'Unenchanted')}
                </figcaption>
              </figure>
            );
          })}
        </div>
      </section>
      {(['heated', 'chilled'] as const).map((attribute) => {
        if (!socketFx(attribute)) return null;
        const label =
          attribute === 'heated' ? t('加热', 'Heated') : t('冷却', 'Chilled');
        return (
          <section key={attribute} className="grid gap-2">
            <h2 className="text-bpp-title">{label}</h2>
            <div className="gallery fx-gallery">
              {([null, 'Golden', 'Fiery', 'Obsidian'] as const).map(
                (enchant, index) => {
                  const shown = card(
                    lang,
                    pinned[[0, 3, 4, 6][index]],
                    enchant
                  );
                  return (
                    <figure
                      key={enchant ?? 'plain'}
                      className={`grid gap-2 fx-figure fx-size-${shown.size}`}
                    >
                      <CardTile
                        card={{
                          ...shown,
                          socketFx: attribute,
                          fxTime: FIXED_FX_TIME,
                          stats: badges[shown.size - 1]
                        }}
                      />
                      <figcaption className="text-bpp-caption text-bpp-text-2">
                        {shown.enchantLabel || t('未附魔', 'Unenchanted')}
                      </figcaption>
                    </figure>
                  );
                }
              )}
            </div>
          </section>
        );
      })}
      <section className="grid gap-2" aria-labelledby="fx-badges-title">
        <h2 className="text-bpp-title" id="fx-badges-title">
          {t('数值徽标与弹药', 'Badge coverage')}
        </h2>
        <div className="gallery">
          {badges.map((stats, index) => (
            <CardTile
              key={index}
              card={{
                ...card(lang, pinned[index + 8], null),
                stats,
                fxTime: FIXED_FX_TIME
              }}
            />
          ))}
        </div>
      </section>
    </div>
  );
}
