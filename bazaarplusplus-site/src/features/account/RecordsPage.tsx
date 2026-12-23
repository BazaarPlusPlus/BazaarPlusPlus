import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Button,
  SegmentedControl,
  Select,
  StatusPanel
} from '@bazaarplusplus/ui';
import {
  CardCatalog,
  HeroBadge,
  heroName,
  RankBadge
} from '@bazaarplusplus/ui/game';
import { lazy, Suspense, useId, useState } from 'react';

import {
  buildRouteHref,
  runHref,
  type AccountRoutePage,
  type Locale,
  type ResolvedSpaLocation
} from '../../app/router';
import { fillCopy, getSiteCopy } from '../../content/site-copy';
import { ChevronRightIcon } from '../../shared/components/icons';
import PageLayout, {
  PageHeading,
  SectionHeading
} from '../../shared/components/PageLayout';
import { siteCardSource } from '../../shared/lib/card-source';
import { getIntlLocale } from '../../shared/lib/intl-locale';
import { ReviewIcon } from '../runs/ReviewIcon';
import { ACHIEVEMENT_TOTAL, earnedAchievements } from '../runs/review-ids';
import {
  loadReviewAchievements,
  loadRuns,
  type AccountRecord
} from './account-api';
import {
  ACCOUNT_QUERY,
  RunOutcome,
  RunWinLoss,
  loadSyncedMe,
  runPeakTitle,
  runRatingDelta,
  useSignedOutRedirect
} from './account-ui';
import { recordStats, type RecordDay, type RecordStats } from './records';

type Props = {
  location: ResolvedSpaLocation;
  replacePage: (page: AccountRoutePage) => void;
};

const ReviewCatalogContent = lazy(() => import('../runs/ReviewCatalog'));

const RECORDS_TABS = ['runs', 'achievements'] as const;
type RecordsTab = (typeof RECORDS_TABS)[number];

const DAY_MS = 24 * 60 * 60 * 1000;
/** Earned titles and badges shown in the panel; the catalog lists the rest. */
const ACHIEVEMENTS_SHOWN = 8;
const CHART_WIDTH = 320;
const CHART_HEIGHT = 72;
const CHART_PAD = 6;

function Totals({ stats, locale }: { stats: RecordStats; locale: Locale }) {
  const copy = getSiteCopy(locale).account;
  const intl = getIntlLocale(locale);
  const number = new Intl.NumberFormat(intl);
  const decimal = new Intl.NumberFormat(intl, {
    minimumFractionDigits: 1,
    maximumFractionDigits: 1
  });
  const signed = new Intl.NumberFormat(intl, { signDisplay: 'exceptZero' });
  return (
    <dl className="bpp-panel grid grid-cols-2 gap-px overflow-hidden bg-bpp-line sm:grid-cols-4 lg:grid-cols-2">
      {[
        [copy.statRuns, number.format(stats.runs)],
        [copy.avgVictories, decimal.format(stats.avgVictories)],
        [copy.statTenWins, number.format(stats.tenWins)],
        [
          copy.ratingChange,
          stats.ratingChange == null ? '—' : signed.format(stats.ratingChange)
        ]
      ].map(([label, value]) => (
        <div
          key={label}
          className="flex min-w-0 flex-col-reverse gap-1 bg-bpp-panel px-3 py-3"
        >
          <dt className="text-bpp-small text-bpp-text-3">{label}</dt>
          <dd className="text-lg leading-none font-semibold text-bpp-text-1 tabular-nums">
            {value}
          </dd>
        </div>
      ))}
    </dl>
  );
}

function RatingChart({
  stats,
  locale
}: {
  stats: RecordStats;
  locale: Locale;
}) {
  const copy = getSiteCopy(locale).account;
  const { rating: points, ratingMode, peakRating } = stats;
  const label = ratingMode === 'peak' ? copy.seasonPeak : copy.rating;
  const last = points.at(-1);
  if (!last) return null;
  const values = points.map((p) => p.rating);
  const min = Math.min(...values);
  const span = Math.max(...values) - min;
  const xy = points.map((p, i) => [
    points.length === 1
      ? CHART_WIDTH / 2
      : CHART_PAD + ((CHART_WIDTH - 2 * CHART_PAD) * i) / (points.length - 1),
    span === 0
      ? CHART_HEIGHT / 2
      : CHART_PAD +
        (CHART_HEIGHT - 2 * CHART_PAD) * (1 - (p.rating - min) / span)
  ]);
  const [lx, ly] = xy.at(-1)!;
  const number = new Intl.NumberFormat(getIntlLocale(locale));
  return (
    <section className="bpp-panel bpp-panel-pad">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-baseline gap-2">
          <h3 className="bpp-panel-title">{label}</h3>
          <strong className="text-lg leading-none text-bpp-text-1 tabular-nums">
            {number.format(
              ratingMode === 'peak' ? (peakRating ?? last.rating) : last.rating
            )}
          </strong>
          {ratingMode === 'hero' && <RankBadge rank={last.rank} />}
        </div>
        {ratingMode === 'hero' && peakRating != null && (
          <span className="text-bpp-small text-bpp-text-3 tabular-nums">
            {fillCopy(copy.peakMeta, { rating: number.format(peakRating) })}
          </span>
        )}
      </div>
      <svg
        role="img"
        aria-label={fillCopy(copy.ratingChart, { label, count: points.length })}
        viewBox={`0 0 ${CHART_WIDTH} ${CHART_HEIGHT}`}
        preserveAspectRatio="none"
        className="h-16 w-full min-w-0 overflow-visible"
      >
        <polyline
          points={xy.map(([x, y]) => `${x},${y}`).join(' ')}
          fill="none"
          stroke="var(--bpp-accent)"
          strokeWidth="2"
          strokeLinejoin="round"
          strokeLinecap="round"
          vectorEffect="non-scaling-stroke"
        />
        {/* A zero-length round cap stays circular while the chart stretches. */}
        <line
          x1={lx}
          y1={ly}
          x2={lx}
          y2={ly}
          stroke="var(--bpp-accent)"
          strokeWidth="7"
          strokeLinecap="round"
          vectorEffect="non-scaling-stroke"
        />
      </svg>
    </section>
  );
}

function HeroTable({ stats, locale }: { stats: RecordStats; locale: Locale }) {
  const copy = getSiteCopy(locale).account;
  const [expanded, setExpanded] = useState(false);
  const intl = getIntlLocale(locale);
  const number = new Intl.NumberFormat(intl);
  const decimal = new Intl.NumberFormat(intl, {
    minimumFractionDigits: 1,
    maximumFractionDigits: 1
  });
  if (stats.heroes.length === 0) return null;
  return (
    <section className="bpp-panel min-w-0 overflow-hidden">
      <div className="flex items-center justify-between gap-2 px-3 py-1 sm:px-4 lg:py-2.5">
        <h3 className="bpp-panel-title">{copy.heroBreakdown}</h3>
        <Button
          variant="ghost"
          size="icon-sm"
          className="min-h-(--bpp-touch-target) min-w-(--bpp-touch-target) lg:hidden"
          aria-label={copy.heroBreakdown}
          aria-controls="record-hero-table"
          aria-expanded={expanded}
          icon={
            <ChevronRightIcon
              className={`size-4 ${expanded ? 'rotate-90' : ''}`}
            />
          }
          onClick={() => setExpanded(!expanded)}
        />
      </div>
      <div
        id="record-hero-table"
        className={`overflow-x-auto border-t border-bpp-line ${expanded ? '' : 'hidden lg:block'}`}
      >
        <table className="w-full text-left text-bpp-small tabular-nums">
          <thead className="text-bpp-text-3">
            <tr>
              <th className="py-2 pr-1 pl-3 font-medium">{copy.hero}</th>
              <th className="px-1.5 py-2 text-right font-medium">
                {copy.heroRuns}
              </th>
              <th className="px-1.5 py-2 text-right font-medium">
                {copy.avgVictories}
              </th>
              <th className="px-1.5 py-2 text-right font-medium">
                {copy.statTenWins}
              </th>
              <th className="py-2 pr-3 pl-1.5 text-right font-medium">
                {copy.rating}
              </th>
            </tr>
          </thead>
          <tbody>
            {stats.heroes.map((row) => (
              <tr key={row.hero} className="border-t border-bpp-line">
                <td className="py-2 pr-1 pl-3">
                  <HeroBadge
                    heroKey={row.hero}
                    name={heroName(row.hero, locale)}
                    variant="portrait"
                  />
                </td>
                <td className="px-1.5 py-2 text-right">
                  {number.format(row.runs)}
                </td>
                <td className="px-1.5 py-2 text-right">
                  {decimal.format(row.avgVictories)}
                </td>
                <td className="px-1.5 py-2 text-right">
                  {number.format(row.tenWins)}
                </td>
                <td className="py-2 pr-3 pl-1.5 text-right">
                  {row.latestRating == null
                    ? '—'
                    : number.format(row.latestRating)}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}

/** The account's lifetime title and badge counts; the History tabs share one fetch. */
function useReviewAchievements() {
  return useQuery({
    queryKey: [...ACCOUNT_QUERY, 'review-achievements'],
    queryFn: ({ signal }) => loadReviewAchievements(signal),
    staleTime: 60_000,
    retry: false
  });
}

/** The earned titles and badges, and the way into the achievements tab. */
function AchievementsPanel({
  locale,
  onViewAll
}: {
  locale: Locale;
  onViewAll: () => void;
}) {
  const copy = getSiteCopy(locale).account.review;
  const data = useReviewAchievements().data ?? null;
  const earned = data && data.totalReviewed > 0 ? earnedAchievements(data) : [];
  return (
    <section className="bpp-panel bpp-panel-pad flex flex-col gap-3">
      <div className="flex items-baseline justify-between gap-2">
        <h3 className="bpp-panel-title">{copy.catalog.panel}</h3>
        {data && data.totalReviewed > 0 && (
          <span className="text-bpp-small text-bpp-text-2 tabular-nums">
            {fillCopy(copy.catalog.progress, {
              count: earned.length,
              total: ACHIEVEMENT_TOTAL
            })}
          </span>
        )}
      </div>
      {earned.length > 0 && (
        <ul
          // oxlint-disable-next-line jsx-a11y/no-redundant-roles -- Safari drops the list role with list-style: none.
          role="list"
          className="bpp-review-achievements"
        >
          {earned.slice(0, ACHIEVEMENTS_SHOWN).map((entry) => {
            const name =
              entry.kind === 'titles'
                ? copy.titles[entry.id as keyof typeof copy.titles].name
                : copy.badges[entry.id as keyof typeof copy.badges].name;
            return (
              <li
                key={`${entry.kind}-${entry.id}`}
                className="bpp-review-achievement"
                title={name}
              >
                <ReviewIcon
                  kind={entry.kind}
                  id={entry.id}
                  fallback={<span className="bpp-review-badge-dot" />}
                />
                <span className="sr-only">{name}</span>
                <span className="bpp-review-achievement-count">
                  {fillCopy(copy.catalog.count, { count: entry.count })}
                </span>
              </li>
            );
          })}
        </ul>
      )}
      <Button
        size="sm"
        variant="ghost"
        className="-ms-2 self-start"
        onClick={onViewAll}
      >
        {copy.catalog.viewAll}
      </Button>
    </section>
  );
}

/** Every title, badge and key-moment tag with the account's lifetime counts. */
function Achievements({ locale }: { locale: Locale }) {
  const copy = getSiteCopy(locale).account;
  const achievements = useReviewAchievements();
  const loading = <StatusPanel kind="loading" compact title={copy.loading} />;
  return achievements.isPending ? (
    loading
  ) : (
    <section className="bpp-panel bpp-panel-pad">
      <Suspense fallback={loading}>
        <ReviewCatalogContent
          locale={locale}
          achievements={achievements.data ?? null}
          layout="page"
        />
      </Suspense>
    </section>
  );
}

function RunRow({
  run,
  locale,
  timeLabel
}: {
  run: AccountRecord;
  locale: Locale;
  timeLabel: string;
}) {
  const delta = runRatingDelta(run, locale);
  const hero = run.hero ?? '—';
  return (
    <li className="border-b border-bpp-line last:border-b-0">
      <a
        href={runHref(run.run_id, locale)}
        className="grid grid-cols-[minmax(0,1fr)_auto] items-center gap-x-2 gap-y-1 px-3 py-2 text-bpp-body text-bpp-text-1 no-underline transition-colors duration-(--bpp-t-fast) hover:bg-bpp-hover focus-visible:bg-bpp-hover focus-visible:outline-offset-[-2px] sm:grid-cols-[minmax(7.5rem,1fr)_minmax(8.5rem,1fr)_minmax(0,1.65fr)_auto] sm:gap-x-3 sm:px-4"
      >
        <span className="min-w-0">
          <HeroBadge
            heroKey={hero}
            name={heroName(hero, locale)}
            variant="portrait"
          />
        </span>
        <span
          title={runPeakTitle(run, locale)}
          className="flex items-center justify-end gap-1.5 text-bpp-small whitespace-nowrap tabular-nums sm:justify-start"
        >
          <RankBadge
            rank={run.final_player_rank}
            rating={run.final_player_rating}
          />
          {delta != null && <span className="text-bpp-text-2">{delta}</span>}
        </span>
        <span className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-0.5 text-bpp-small tabular-nums">
          <RunOutcome
            locale={locale}
            victories={run.victories}
            prestige={run.prestige}
          />
          <RunWinLoss run={run} locale={locale} badge />
        </span>
        <span className="flex items-center gap-1.5 justify-self-end text-bpp-small text-bpp-text-3 tabular-nums">
          <time dateTime={new Date(run.ended_at_ms).toISOString()}>
            {timeLabel}
          </time>
          <ChevronRightIcon className="size-3.5" />
        </span>
      </a>
    </li>
  );
}

function dayLabel(dayStartMs: number, locale: Locale): string {
  const copy = getSiteCopy(locale).account;
  const now = new Date();
  const today = new Date(
    now.getFullYear(),
    now.getMonth(),
    now.getDate()
  ).getTime();
  // Round: a day that crosses a daylight-saving change is not 24 hours long.
  const daysAgo = Math.round((today - dayStartMs) / DAY_MS);
  if (daysAgo === 0) return copy.today;
  if (daysAgo === 1) return copy.yesterday;
  return new Intl.DateTimeFormat(getIntlLocale(locale), {
    month: 'long',
    day: 'numeric',
    weekday: 'short'
  }).format(dayStartMs);
}

function RunDays({ days, locale }: { days: RecordDay[]; locale: Locale }) {
  const copy = getSiteCopy(locale).account;
  const intl = getIntlLocale(locale);
  const number = new Intl.NumberFormat(intl);
  const time = new Intl.DateTimeFormat(intl, { timeStyle: 'short' });
  return (
    <div className="flex flex-col gap-5">
      {days.map((day) => (
        <section key={day.dayStartMs} className="flex flex-col gap-2">
          <div className="flex items-baseline justify-between gap-3 px-1">
            <h3 className="text-bpp-small font-semibold text-bpp-text-2">
              {dayLabel(day.dayStartMs, locale)}
            </h3>
            <span className="text-bpp-small text-bpp-text-3 tabular-nums">
              {fillCopy(copy.recordDayCount, {
                count: number.format(day.runs.length)
              })}
            </span>
          </div>
          <ul className="bpp-panel overflow-hidden">
            {day.runs.map((run) => (
              <RunRow
                key={run.run_id}
                run={run}
                locale={locale}
                timeLabel={time.format(run.ended_at_ms)}
              />
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}

export default function RecordsPage({ location, replacePage }: Props) {
  const { locale } = location;
  const siteCopy = getSiteCopy(locale);
  const copy = siteCopy.account;
  const queryClient = useQueryClient();
  const me = useQuery({
    queryKey: [...ACCOUNT_QUERY, 'me'],
    queryFn: ({ signal }) => loadSyncedMe(queryClient, signal),
    staleTime: 0,
    retry: false
  });
  const records = useQuery({
    queryKey: [...ACCOUNT_QUERY, 'runs'],
    queryFn: ({ signal }) => loadRuns(signal),
    staleTime: 0,
    retry: false
  });
  const [tab, setTab] = useState<RecordsTab>('runs');
  const tabName = useId();
  const signedOut = useSignedOutRedirect(
    [me.error, records.error],
    replacePage
  );
  if (signedOut) return null;
  const pending = me.isPending || records.isPending;
  const failed = me.isError || records.isError;
  const runs = records.data ?? [];
  const linked = Boolean(me.data?.game);
  return (
    <PageLayout location={location} width="wide" busy={pending}>
      <PageHeading
        compact
        title={siteCopy.pageTitles.records}
        intro={
          linked && tab === 'achievements'
            ? copy.review.catalog.kept
            : copy.recordsWindow
        }
        actions={
          <Button size="sm" href={buildRouteHref('/account', locale)}>
            {siteCopy.pageTitles.account}
          </Button>
        }
      />
      {pending && !failed && (
        <StatusPanel kind="loading" compact title={copy.loading} />
      )}
      {failed && (
        <StatusPanel
          kind="error"
          title={copy.loadError}
          actions={
            <Button
              onClick={() => {
                void me.refetch();
                void records.refetch();
              }}
            >
              {copy.retry}
            </Button>
          }
        />
      )}
      {!failed &&
        me.data &&
        records.data &&
        (!me.data.game ? (
          <StatusPanel
            kind="empty"
            title={copy.recordsUnlinked}
            actions={
              <Button
                variant="primary"
                href={buildRouteHref('/account', locale)}
              >
                {copy.goBind}
              </Button>
            }
          />
        ) : (
          <div className="flex min-w-0 flex-col gap-6">
            <SegmentedControl<RecordsTab>
              className="self-start"
              label={copy.review.catalog.tabs.label}
              name={tabName}
              value={tab}
              options={RECORDS_TABS.map((value) => ({
                value,
                label: copy.review.catalog.tabs[value]
              }))}
              onChange={setTab}
            />
            {tab === 'achievements' ? (
              <Achievements locale={locale} />
            ) : runs.length === 0 ? (
              <StatusPanel kind="empty" title={copy.noRuns} />
            ) : (
              <Records
                runs={runs}
                locale={locale}
                onViewAll={() => {
                  setTab('achievements');
                  window.scrollTo({ top: 0 });
                }}
              />
            )}
          </div>
        ))}
    </PageLayout>
  );
}

function Records({
  runs,
  locale,
  onViewAll
}: {
  runs: AccountRecord[];
  locale: Locale;
  onViewAll: () => void;
}) {
  const [hero, setHero] = useState<string | null>(null);
  const stats = recordStats(runs, hero);
  if (hero !== stats.selectedHero) setHero(stats.selectedHero);
  const copy = getSiteCopy(locale).account;
  return (
    <CardCatalog
      source={siteCardSource}
      locale={locale}
      preloadLocaleText={false}
    >
      <div className="grid min-w-0 items-start gap-6 lg:grid-cols-[minmax(0,1fr)_24rem]">
        <aside
          aria-labelledby="record-overview-title"
          className="grid min-w-0 gap-3 lg:col-start-2 lg:row-start-1 lg:top-18 lg:[@media(min-height:56rem)]:sticky"
        >
          <div className="flex flex-wrap items-center justify-between gap-2">
            <SectionHeading id="record-overview-title">
              {copy.recordsOverview}
            </SectionHeading>
            {stats.heroes.length > 0 && (
              <Select
                aria-label={copy.hero}
                value={hero ?? ''}
                onChange={(event) => setHero(event.target.value || null)}
              >
                <option value="">{copy.allHeroes}</option>
                {stats.heroes.map((row) => (
                  <option key={row.hero} value={row.hero}>
                    {heroName(row.hero, locale)}
                  </option>
                ))}
              </Select>
            )}
          </div>
          <Totals stats={stats} locale={locale} />
          <RatingChart stats={stats} locale={locale} />
          <HeroTable stats={stats} locale={locale} />
          <AchievementsPanel locale={locale} onViewAll={onViewAll} />
        </aside>
        <section
          aria-labelledby="record-history-title"
          className="grid min-w-0 gap-3 lg:col-start-1 lg:row-start-1"
        >
          <SectionHeading id="record-history-title">
            {copy.runHistory}
          </SectionHeading>
          <RunDays days={stats.days} locale={locale} />
        </section>
      </div>
    </CardCatalog>
  );
}
