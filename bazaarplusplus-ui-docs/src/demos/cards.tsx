import { useState } from 'react';
import {
  Dialog,
  DialogBody,
  DialogCard,
  DialogHeader
} from '@bazaarplusplus/ui';
import {
  CardTile,
  cardTiers,
  enchantments,
  type CardStats
} from '@bazaarplusplus/ui/game';
import { card, detail, pinned } from '../cards';
import { type DemoProps, translate } from '../copy';

export default function Cards({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const [selected, setSelected] = useState<ReturnType<typeof card> | null>(
    null
  );
  const samples = [
    { ...card(lang, pinned[0]), socketFx: 'heated' as const, fxTime: 2.25 },
    card(
      lang,
      pinned.find((p) => p.tier === 'Legendary' && p.size === 'Small')!
    ),
    card(lang, pinned[3], 'Golden')
  ];
  const statsSamples: readonly (ReturnType<typeof card> & {
    stats: CardStats;
  })[] = [
    {
      ...card(lang, pinned[1]),
      stats: {
        gems: [
          { kind: 'damage', value: 45 },
          { kind: 'burn', value: 6 }
        ],
        ammo: { current: 3, max: 5 }
      }
    },
    {
      ...card(lang, pinned[8]),
      stats: {
        gems: [{ kind: 'poison', value: 12 }],
        ammo: { current: 8, max: 10 }
      }
    },
    {
      ...card(lang, pinned[6]),
      stats: {
        gems: [
          { kind: 'heal', value: 40 },
          { kind: 'shield', value: 60 }
        ],
        multicast: 2
      }
    }
  ];
  const inspect = (shown: ReturnType<typeof card>) => ({
    ...shown,
    onOpen: () => setSelected(shown)
  });
  const close = () => setSelected(null);

  return (
    <div className="grid grid-cols-1 gap-8">
      <section className="grid gap-4" aria-labelledby="named-cards-title">
        <h2 className="text-bpp-title" id="named-cards-title">
          {t('带卡名的卡牌', 'Cards with names')}
        </h2>
        <div className="grid max-w-4xl items-start gap-6 lg:grid-cols-2">
          <section
            className="grid gap-3"
            aria-labelledby="vertical-cards-title"
          >
            <h3
              className="text-bpp-body font-semibold"
              id="vertical-cards-title"
            >
              {t('竖排', 'Vertical')}
            </h3>
            <div className="named-card-gallery">
              {samples.map((shown) => (
                <CardTile
                  key={shown.id}
                  card={inspect(shown)}
                  nameLayout="below"
                />
              ))}
            </div>
          </section>
          <section
            className="grid gap-3"
            aria-labelledby="horizontal-cards-title"
          >
            <h3
              className="text-bpp-body font-semibold"
              id="horizontal-cards-title"
            >
              {t('横排', 'Horizontal')}
            </h3>
            <div className="grid justify-items-start gap-3">
              {samples.map((shown) => (
                <CardTile
                  key={shown.id}
                  card={inspect(shown)}
                  nameLayout="beside"
                />
              ))}
            </div>
          </section>
        </div>
      </section>
      <section
        className="grid grid-cols-1 gap-4 border-t border-bpp-line pt-6"
        aria-labelledby="card-frame-examples"
      >
        <h2 className="text-bpp-title" id="card-frame-examples">
          {t('品阶与附魔', 'Tiers and enchantments')}
        </h2>
        <div className="gallery">
          {cardTiers.map((tier) => (
            <CardTile
              key={tier}
              card={inspect(
                card(
                  lang,
                  pinned.find((p) => p.tier === tier)!
                )
              )}
            />
          ))}
        </div>
        <div className="gallery">
          {enchantments.flatMap((enchant, index) => {
            const items = [
              <CardTile
                key={enchant}
                card={inspect(card(lang, pinned[index], enchant))}
              />
            ];
            if (enchant === 'Tiny' && pinned[16]) {
              items.push(
                <CardTile
                  key="Tiny-large"
                  card={inspect(card(lang, pinned[16], enchant))}
                />
              );
            }
            return items;
          })}
        </div>
      </section>
      <section
        className="grid grid-cols-1 gap-4 border-t border-bpp-line pt-6"
        aria-labelledby="card-stats-examples"
      >
        <h2 className="text-bpp-title" id="card-stats-examples">
          {t(
            '卡面数值（原生卡框与列表模式）',
            'Card stats (native chrome & flat list)'
          )}
        </h2>
        <div className="grid max-w-4xl items-start gap-6 lg:grid-cols-2">
          <section
            className="grid gap-3"
            aria-labelledby="native-stats-cards-title"
          >
            <h3
              className="text-bpp-body font-semibold"
              id="native-stats-cards-title"
            >
              {t(
                '原生 2D 卡框（含高弹药折叠）',
                'Native 2D chrome (compact high ammo)'
              )}
            </h3>
            <div className="gallery pt-2">
              {statsSamples.map((shown) => (
                <CardTile key={shown.id} card={inspect(shown)} />
              ))}
            </div>
          </section>
          <section
            className="grid gap-3"
            aria-labelledby="flat-stats-cards-title"
          >
            <h3
              className="text-bpp-body font-semibold"
              id="flat-stats-cards-title"
            >
              {t(
                '列表模式（精简徽章）',
                'Flat list mode (restrained stat pills)'
              )}
            </h3>
            <div className="grid max-w-md grid-cols-2 items-stretch gap-3 pt-2 sm:grid-cols-[minmax(0,1fr)_minmax(0,1fr)_minmax(0,2fr)]">
              {statsSamples.map((shown) => (
                <CardTile
                  key={shown.id}
                  card={inspect(shown)}
                  nameLayout="below"
                />
              ))}
            </div>
          </section>
        </div>
      </section>
      {selected && (
        <Dialog labelledBy="gallery-detail-title" onClose={close}>
          <DialogCard>
            <DialogHeader
              titleId="gallery-detail-title"
              title={t('卡牌详情', 'Card details')}
              onClose={close}
              closeLabel={t('关闭', 'Close')}
            />
            <DialogBody>
              {detail(lang, selected, selected.id, false)}
            </DialogBody>
          </DialogCard>
        </Dialog>
      )}
    </div>
  );
}
