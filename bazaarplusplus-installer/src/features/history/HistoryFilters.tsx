import { FilterPill, Select } from '@bazaarplusplus/ui';
import { HeroBadge, heroName } from '@bazaarplusplus/ui/game';
import { useI18n } from '../../i18n/LocaleProvider';
import type { MessageKey } from '../../i18n/messages';
import type {
  HistoryHeroRating,
  HistoryKeyCard,
  HistoryPeriod,
  HistoryResultFilter,
  HistoryRunFilter
} from '../../types/backend';
import { HISTORY_PERIODS, HISTORY_RESULTS } from './pagination';

const PERIOD_LABELS: Record<HistoryPeriod, MessageKey> = {
  all: 'historyPeriodAll',
  today: 'historyPeriodToday',
  last_7_days: 'historyPeriodLast7Days',
  last_30_days: 'historyPeriodLast30Days'
};

const RESULT_LABELS: Record<HistoryResultFilter, MessageKey> = {
  all: 'historyResultAll',
  win: 'historyResultWin',
  loss: 'historyResultLoss'
};

const ALL = '';

export function HistoryFilters({
  filter,
  heroes,
  heroRatings,
  keyCards,
  onChange
}: {
  filter: HistoryRunFilter;
  heroes: string[];
  heroRatings: HistoryHeroRating[];
  keyCards: HistoryKeyCard[];
  onChange: (filter: HistoryRunFilter) => void;
}) {
  const { locale, t } = useI18n();
  // A hero from the URL stays selectable even when no Run has it.
  const heroOptions = [...heroes];
  if (filter.hero && !heroes.includes(filter.hero))
    heroOptions.push(filter.hero);

  const ratings = new Map(
    heroRatings.map(({ hero, rating }) => [hero, rating])
  );
  // Stable sort keeps the backend order for ties and unrated heroes.
  heroOptions.sort((left, right) => {
    const a = ratings.get(left);
    const b = ratings.get(right);
    if (a === b) return 0;
    if (a === undefined) return 1;
    if (b === undefined) return -1;
    return b - a;
  });

  return (
    <div className="bpp-history-filters">
      <div
        className="bpp-history-heroes"
        role="group"
        aria-label={t('historyFilterHero')}
      >
        <FilterPill
          pressed={filter.hero === null}
          onClick={() => onChange({ ...filter, hero: null })}
        >
          {t('historyFilterAllHeroes')}
        </FilterPill>
        {heroOptions.map((hero) => (
          <FilterPill
            key={hero}
            pressed={filter.hero === hero}
            onClick={() =>
              onChange({ ...filter, hero: filter.hero === hero ? null : hero })
            }
          >
            <HeroBadge
              name={heroName(hero, locale, 'playable')}
              heroKey={hero}
              variant="portrait"
            >
              {ratings.get(hero)}
            </HeroBadge>
          </FilterPill>
        ))}
      </div>
      <FilterSelect
        label={t('historyFilterPeriod')}
        value={filter.period}
        options={HISTORY_PERIODS.map((period) => ({
          value: period,
          label: t(PERIOD_LABELS[period])
        }))}
        onChange={(period) =>
          onChange({ ...filter, period: period as HistoryPeriod })
        }
      />
      <FilterSelect
        label={t('historyFilterResult')}
        value={filter.result}
        options={HISTORY_RESULTS.map((result) => ({
          value: result,
          label: t(RESULT_LABELS[result])
        }))}
        onChange={(result) =>
          onChange({ ...filter, result: result as HistoryResultFilter })
        }
      />
      <FilterSelect
        label={t('historyFilterKeyCard')}
        value={filter.key_card ?? ALL}
        options={[
          { value: ALL, label: t('historyFilterAllKeyCards') },
          ...keyCards.map((card) => ({
            value: card.template_id,
            label: (locale === 'zh' && card.name_zh) || card.name
          }))
        ]}
        onChange={(keyCard) =>
          onChange({ ...filter, key_card: keyCard === ALL ? null : keyCard })
        }
      />
    </div>
  );
}

function FilterSelect({
  label,
  value,
  options,
  onChange
}: {
  label: string;
  value: string;
  options: Array<{ value: string; label: string }>;
  onChange: (value: string) => void;
}) {
  return (
    <Select
      aria-label={label}
      value={value}
      onChange={(event) => onChange(event.target.value)}
    >
      {options.map((option) => (
        <option key={option.value} value={option.value}>
          {option.label}
        </option>
      ))}
    </Select>
  );
}
