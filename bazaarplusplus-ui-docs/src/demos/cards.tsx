import { useState } from 'react';
import {
  Dialog,
  DialogBody,
  DialogCard,
  DialogHeader
} from '@bazaarplusplus/ui';
import {
  CardChip,
  CardTile,
  cardTiers,
  enchantments
} from '@bazaarplusplus/ui/game';
import { card, detail, pinned } from '../cards';
import { type DemoProps, translate } from '../copy';

export default function Cards({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const [selected, setSelected] = useState<ReturnType<typeof card> | null>(
    null
  );
  const first = card(lang, pinned[0]);
  const samples = [
    first,
    card(
      lang,
      pinned.find((p) => p.tier === 'Legendary' && p.size === 'Small')!
    ),
    card(lang, pinned[3], 'Golden')
  ];
  const inspect = (shown: ReturnType<typeof card>) => ({
    ...shown,
    onOpen: () => setSelected(shown)
  });
  const close = () => setSelected(null);

  return (
    <div className="grid grid-cols-1 gap-8">
      <section className="grid gap-4" aria-labelledby="named-cards-title">
        <h2 className="text-title" id="named-cards-title">
          {t('带卡名的卡牌', 'Cards with names')}
        </h2>
        <div className="grid max-w-4xl items-start gap-6 lg:grid-cols-2">
          <section
            className="grid gap-3"
            aria-labelledby="vertical-cards-title"
          >
            <h3 className="text-body font-semibold" id="vertical-cards-title">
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
            <h3 className="text-body font-semibold" id="horizontal-cards-title">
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
      <section className="grid grid-cols-1 gap-4 border-t border-line pt-6">
        <h2 className="text-title">
          {t('品阶、附魔和缺图', 'Tiers, enchantments and missing art')}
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
        <div className="flex flex-wrap gap-3">
          <CardChip card={first} title={first.name} />
          <CardChip
            placeholder
            card={{
              ...first,
              art: null,
              name: translate(lang, '缺少插画', 'Missing illustration')
            }}
            title=""
          />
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
