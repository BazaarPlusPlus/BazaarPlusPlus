import { useState } from 'react';
import {
  Dialog,
  DialogBody,
  DialogCard,
  DialogHeader,
  SegmentedControl
} from '@bazaarplusplus/ui';
import {
  CardChip,
  CardTile,
  cardTiers,
  enchantments
} from '@bazaarplusplus/ui/game';
import { card, detail, pinned } from '../cards';
import { type DemoProps, translate } from '../copy';

type Layout = 'art' | 'caption' | 'compact';

export default function Cards({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const [layout, setLayout] = useState<Layout>('caption');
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
    <div className="grid gap-8">
      <section className="grid gap-4">
        <div>
          <h2 className="text-title">
            {t('卡名展示对照', 'Compare card name layouts')}
          </h2>
          <p className="mt-1 text-small text-text-2">
            {t(
              '用同一组卡切换布局，点按卡牌可查看完整详情。',
              'Switch layouts for the same cards. Select a card to see its full details.'
            )}
          </p>
        </div>
        <SegmentedControl<Layout>
          className="justify-self-start"
          label={t('卡名展示方式', 'Card name layout')}
          name="card-name-layout"
          value={layout}
          onChange={setLayout}
          options={[
            { value: 'art', label: t('仅卡图', 'Art only') },
            { value: 'caption', label: t('图下卡名', 'Caption') },
            { value: 'compact', label: t('缩略图＋卡名', 'Compact row') }
          ]}
        />
        {layout === 'compact' ? (
          <ul className="max-w-md divide-y divide-line">
            {samples.map((shown) => (
              <li key={shown.id} className="py-2">
                <CardChip card={inspect(shown)} title={shown.name} />
              </li>
            ))}
          </ul>
        ) : (
          <div className="card-layout-gallery">
            {samples.map((shown) =>
              layout === 'caption' ? (
                <figure
                  className="card-caption-sample"
                  data-size={shown.size}
                  key={shown.id}
                >
                  <CardTile card={inspect(shown)} />
                  <figcaption className="mt-2 text-small font-semibold wrap-anywhere">
                    {shown.name}
                  </figcaption>
                </figure>
              ) : (
                <CardTile key={shown.id} card={inspect(shown)} />
              )
            )}
          </div>
        )}
      </section>
      <section className="grid gap-4 border-t border-line pt-6">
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
