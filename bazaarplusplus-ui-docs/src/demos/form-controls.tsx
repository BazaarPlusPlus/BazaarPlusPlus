import { useState } from 'react';
import { Button, Field, FilterPill, Input, Select } from '@bazaarplusplus/ui';
import { cardTiers, gameTerms } from '@bazaarplusplus/ui/game';
import { translate, type DemoProps } from '../copy';

const tagOptions = [
  ['weapon', '武器', 'Weapon'],
  ['burn', '灼烧', 'Burn'],
  ['shield', '护盾', 'Shield'],
  ['tool', '工具', 'Tool']
] as const;

export default function Demo({ lang }: DemoProps) {
  const t = (zh: string, en: string) => translate(lang, zh, en);
  const [query, setQuery] = useState('');
  const [tier, setTier] = useState<string>('all');
  const [selectedTags, setSelectedTags] = useState<readonly string[]>([
    'weapon'
  ]);

  const toggleTag = (key: string) => {
    setSelectedTags((prev) =>
      prev.includes(key) ? prev.filter((item) => item !== key) : [...prev, key]
    );
  };

  const reset = () => {
    setQuery('');
    setTier('all');
    setSelectedTags([]);
  };

  const tierLabel =
    tier === 'all'
      ? t('全部品阶', 'All tiers')
      : gameTerms[lang].tiers[tier as keyof typeof gameTerms.en.tiers];
  const activeTagLabels = tagOptions
    .filter(([key]) => selectedTags.includes(key))
    .map(([, zh, en]) => t(zh, en));

  return (
    <div className="grid max-w-2xl gap-5">
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label={t('搜索卡牌', 'Search cards')}>
          {(id) => (
            <Input
              id={id}
              type="search"
              value={query}
              onChange={(event) => setQuery(event.target.value)}
              placeholder={t('输入名称或关键词…', 'Card name or keyword…')}
            />
          )}
        </Field>
        <Field label={t('品阶筛选', 'Tier')}>
          {(id) => (
            <Select
              id={id}
              value={tier}
              onChange={(event) => setTier(event.target.value)}
            >
              <option value="all">{t('全部品阶', 'All tiers')}</option>
              {cardTiers.map((item) => (
                <option key={item} value={item}>
                  {gameTerms[lang].tiers[item]}
                </option>
              ))}
            </Select>
          )}
        </Field>
      </div>

      <Field label={t('标签筛选', 'Tags')} row>
        {tagOptions.map(([key, zh, en]) => (
          <FilterPill
            key={key}
            pressed={selectedTags.includes(key)}
            onClick={() => toggleTag(key)}
          >
            {t(zh, en)}
          </FilterPill>
        ))}
        {(query || tier !== 'all' || selectedTags.length > 0) && (
          <Button variant="ghost" size="sm" onClick={reset}>
            {t('重置', 'Reset')}
          </Button>
        )}
      </Field>

      <p className="border-t border-bpp-line pt-3 text-bpp-small text-bpp-text-2">
        {t('当前筛选：', 'Active filters: ')}
        <span className="text-bpp-text-1">
          {[
            query.trim() ? `“${query.trim()}”` : null,
            tierLabel,
            activeTagLabels.length
              ? activeTagLabels.join(lang === 'zh' ? '、' : ', ')
              : null
          ]
            .filter(Boolean)
            .join(' · ')}
        </span>
      </p>
    </div>
  );
}
