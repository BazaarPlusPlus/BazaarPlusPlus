import { Badge } from '@bazaarplusplus/ui';
import {
  HeroBadge,
  heroName,
  RankBadge,
  RunOutcomeBadge,
  runOutcomeTier
} from '@bazaarplusplus/ui/game';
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
      <RunOutcomeBadge
        tier={runOutcomeTier(10, 19)}
        label={t('黄金胜利', 'Gold victory')}
      />
      <RunOutcomeBadge
        tier={runOutcomeTier(10, 20)}
        label={t('钻石胜利', 'Diamond victory')}
      />
      <HeroBadge
        name={heroName('Vanessa', lang)}
        heroKey="Vanessa"
        variant="portrait"
      />
      <HeroBadge
        name={heroName('Dooley', lang)}
        heroKey="Dooley"
        variant="portrait"
        selected
      >
        50.3%
      </HeroBadge>
    </div>
  );
}
