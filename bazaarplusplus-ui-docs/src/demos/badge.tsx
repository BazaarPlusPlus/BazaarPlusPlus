import { Badge } from '@bazaarplusplus/ui';
import { HeroBadge, RankBadge, RunOutcomeBadge } from '@bazaarplusplus/ui/game';
import { translate, type DemoProps } from '../copy';

export default function Demo({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  return (
    <div className="flex flex-wrap gap-3">
      <Badge tone="ok">{t('已安装', 'Installed')}</Badge>
      <Badge tone="warn">{t('有更新', 'Update available')}</Badge>
      <Badge tone="bad">{t('失败', 'Failed')}</Badge>
      <Badge dot={false}>{t('本地', 'Local')}</Badge>
      <RankBadge rank="Legendary" rating={795} />
      <RunOutcomeBadge tier="gold" label={t('黄金胜利', 'Gold victory')} />
      <RunOutcomeBadge
        tier="diamond"
        label={t('钻石胜利', 'Diamond victory')}
      />
      <HeroBadge
        name={t('凡妮莎', 'Vanessa')}
        heroKey="Vanessa"
        variant="portrait"
      />
      <HeroBadge
        name={t('杜利', 'Dooley')}
        heroKey="Dooley"
        variant="portrait"
        color="var(--bpp-hero-dooley)"
        selected
      >
        50.3%
      </HeroBadge>
    </div>
  );
}
