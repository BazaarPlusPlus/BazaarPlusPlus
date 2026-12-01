import { useMemo, useState } from 'react';

import type { Locale, ResolvedSpaLocation } from '../../app/router';
import {
  fillCopy,
  getHeroDisplayName,
  getSiteCopy
} from '../../content/site-copy';
import { Badge, SegmentedControl, StatusPanel } from '@bazaarplusplus/ui';
import HeroBadge from '../../shared/components/HeroBadge';
import { SectionHeading } from '../../shared/components/PageLayout';
import StatsPageShell from '../../shared/components/StatsPageShell';
import {
  WINDOW_LABELS,
  formatInteger,
  formatNullablePercent,
  formatShortDate
} from '../../shared/lib/dashboard';
import {
  analyzeHeroes,
  type AnalysisScope,
  type HeroMatchup,
  type MetricWindow
} from './hero-analysis';
import type {
  HeroMetricsDataset,
  HeroMetricsSegment
} from './hero-metrics-dataset';
import HeroRankingTable from './HeroRankingTable';
import HeroTrendPanel from './HeroTrendPanel';

type HeroOverviewDashboardProps = {
  location: ResolvedSpaLocation;
  dataset: HeroMetricsDataset;
  onScopeChange: (scope: AnalysisScope) => void;
};

export default function HeroOverviewDashboard({
  location,
  dataset,
  onScopeChange
}: HeroOverviewDashboardProps) {
  const { locale, scope: requestedScope } = location;
  const copy = getSiteCopy(locale);
  const heroCopy = copy.stats.heroes;
  const scopeCopy = copy.common.scope;
  const coverageCopy = heroCopy.coverage;
  const noValueLabel = copy.common.noValueLabel;

  const { window: selectedWindow, segment: selectedSegment } = requestedScope;
  const [focusedHero, setFocusedHero] = useState<string | null>(null);

  const analysis = useMemo(
    () =>
      analyzeHeroes(
        dataset,
        { window: selectedWindow, segment: selectedSegment },
        focusedHero
      ),
    [dataset, focusedHero, selectedSegment, selectedWindow]
  );

  // Keep the resolved hero so a scope change does not reset the focus.
  if (analysis.focus.hero !== focusedHero) {
    setFocusedHero(analysis.focus.hero);
  }

  const selectSegment = (segment: HeroMetricsSegment) => {
    onScopeChange({ window: selectedWindow, segment });
  };

  const selectWindow = (window: MetricWindow) => {
    onScopeChange({ window, segment: selectedSegment });
  };

  const availableWindows = analysis.scope.availableWindows;
  const availableSegments = analysis.scope.availableSegments;
  const loadedWindowDays = analysis.coverage.usableDates;
  const failedWindowDays = analysis.coverage.failedDates;
  const resolvedFocusedHero = analysis.focus.hero;
  const focusedTrendSeries = analysis.focus.trend ?? undefined;
  const matchups = analysis.focus.matchups;
  const hasAnyData = dataset.days.length > 0;
  const rankingHasRows = analysis.ranking.length > 0;

  return (
    <StatsPageShell
      location={location}
      title={heroCopy.title}
      generatedAt={analysis.generatedAt}
    >
      {!hasAnyData ? (
        <StatusPanel
          kind="empty"
          title={heroCopy.unavailable.title}
          body={heroCopy.unavailable.body}
        />
      ) : (
        <>
          <section className="grid min-w-0 gap-4">
            <div className="flex flex-col gap-1">
              <SectionHeading>{heroCopy.trend.title}</SectionHeading>
              <p className="text-bpp-body text-bpp-text-2">
                {WINDOW_LABELS['7d']} {heroCopy.trend.winrateTrend}
              </p>
            </div>

            <div className="grid min-w-0 gap-4 xl:grid-cols-[minmax(0,1.65fr)_minmax(300px,0.85fr)]">
              <HeroTrendPanel
                locale={locale}
                trend={analysis.trend}
                focusedHero={resolvedFocusedHero}
                onFocusHero={setFocusedHero}
              />

              <section className="bpp-panel flex min-w-0 flex-col gap-4 p-4 sm:p-5">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <h3 className="text-bpp-body font-semibold text-bpp-text-1">
                    {heroCopy.matchups.title}
                  </h3>
                  {focusedTrendSeries ? (
                    <div
                      data-testid="selected-matchup-hero"
                      aria-label={fillCopy(
                        heroCopy.matchups.selectedHeroLabel,
                        {
                          hero: getHeroDisplayName(
                            focusedTrendSeries.hero,
                            locale
                          )
                        }
                      )}
                      className="min-w-0"
                    >
                      <HeroBadge
                        hero={focusedTrendSeries.hero}
                        locale={locale}
                        variant="portrait"
                        selected
                      >
                        {WINDOW_LABELS[selectedWindow]}
                      </HeroBadge>
                    </div>
                  ) : null}
                </div>
                <MatchupList
                  rows={matchups}
                  matchupCopy={heroCopy.matchups}
                  locale={locale}
                  noValueLabel={noValueLabel}
                />
              </section>
            </div>
          </section>

          <section
            data-testid="ranking-panel"
            className="bpp-panel min-w-0 overflow-hidden"
          >
            <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-3 border-b border-bpp-line px-3 py-3 sm:px-5">
              <div className="flex flex-wrap items-center gap-3">
                <SectionHeading>{heroCopy.snapshot.title}</SectionHeading>
                <Badge dot={false}>{heroCopy.snapshot.label}</Badge>
              </div>

              {availableWindows.length > 0 ? (
                <div
                  role="group"
                  aria-label={copy.common.filters}
                  className="flex min-w-0 flex-wrap items-center gap-x-5 gap-y-2 max-sm:[&_.bpp-segmented-option]:px-1.5"
                >
                  <div className="flex min-w-0 max-w-full items-center gap-1.5 sm:gap-2">
                    <p className="shrink-0 text-sm font-medium whitespace-nowrap text-bpp-text-2 max-sm:min-w-14">
                      {scopeCopy.window}
                    </p>
                    <SegmentedControl
                      label={scopeCopy.window}
                      name="hero-analysis-window"
                      value={selectedWindow}
                      options={availableWindows.map((option) => ({
                        value: option,
                        label: WINDOW_LABELS[option]
                      }))}
                      onChange={selectWindow}
                    />
                  </div>
                  <div className="flex min-w-0 max-w-full items-center gap-1.5 sm:gap-2">
                    <p className="shrink-0 text-sm font-medium whitespace-nowrap text-bpp-text-2 max-sm:min-w-14">
                      {scopeCopy.segment}
                    </p>
                    <SegmentedControl
                      label={scopeCopy.segment}
                      name="hero-analysis-segment"
                      value={selectedSegment}
                      options={availableSegments.map((option) => ({
                        value: option,
                        label: scopeCopy.segmentLabels[option]
                      }))}
                      onChange={selectSegment}
                    />
                  </div>
                </div>
              ) : null}
            </div>

            {failedWindowDays.length > 0 && rankingHasRows ? (
              <p className="flex flex-wrap items-center gap-x-2 gap-y-1 border-b border-bpp-line px-5 py-2.5 text-bpp-body text-bpp-text-2">
                <span
                  aria-hidden="true"
                  className="size-1.5 shrink-0 rounded-full bg-bpp-warning"
                />
                {coverageCopy.someDaysUnavailable}{' '}
                <span className="text-bpp-text-3 tabular-nums">
                  {loadedWindowDays.length > 0
                    ? `${formatShortDate(loadedWindowDays[0], locale)} – ${formatShortDate(
                        loadedWindowDays.at(-1)!,
                        locale
                      )}`
                    : ''}
                </span>
              </p>
            ) : null}

            {rankingHasRows ? (
              <HeroRankingTable
                locale={locale}
                rows={analysis.ranking}
                focusedHero={resolvedFocusedHero}
                onFocusHero={setFocusedHero}
              />
            ) : (
              <StatusPanel
                kind="empty"
                framed={false}
                headingLevel={3}
                title={
                  loadedWindowDays.length === 0
                    ? heroCopy.unavailable.title
                    : heroCopy.segmentEmpty.title
                }
                body={
                  loadedWindowDays.length === 0
                    ? heroCopy.unavailable.body
                    : heroCopy.segmentEmpty.body
                }
              />
            )}
          </section>
        </>
      )}
    </StatsPageShell>
  );
}

type MatchupsCopy = ReturnType<
  typeof getSiteCopy
>['stats']['heroes']['matchups'];

function MatchupList({
  rows,
  matchupCopy,
  locale,
  noValueLabel
}: {
  rows: HeroMatchup[];
  matchupCopy: MatchupsCopy;
  locale: Locale;
  noValueLabel: string;
}) {
  if (rows.length === 0) {
    return <p className="text-bpp-body text-bpp-text-2">{matchupCopy.empty}</p>;
  }

  return (
    <ul
      data-testid="matchup-list"
      className="grid gap-x-6 gap-y-2.5 md:grid-cols-2 xl:grid-cols-1"
    >
      {rows.map((row) => {
        const noValue = row.isLowSample || row.winRate == null;
        return (
          <li
            key={row.opponentHero}
            className="grid grid-cols-[minmax(0,8rem)_minmax(0,1fr)_auto] items-center gap-2 sm:gap-3"
          >
            <div className="min-w-0">
              <HeroBadge
                hero={row.opponentHero}
                locale={locale}
                variant="portrait"
              />
            </div>
            <span className="flex min-w-0 items-center justify-end gap-1 sm:justify-start sm:gap-2.5">
              <span
                className="shrink-0 text-right text-bpp-body font-medium text-bpp-text-1 tabular-nums sm:min-w-[7ch]"
                aria-label={noValue ? noValueLabel : undefined}
              >
                {row.isLowSample ? '—' : formatNullablePercent(row.winRate)}
              </span>
              {row.isLowSample ? (
                <Badge dot={false}>{matchupCopy.lowSampleTag}</Badge>
              ) : (
                <span
                  aria-hidden="true"
                  className="hidden h-1.5 min-w-0 flex-1 overflow-hidden rounded-full bg-bpp-hover sm:block"
                >
                  <span
                    className="block h-full rounded-full bg-bpp-text-3"
                    style={{ width: `${(row.winRate ?? 0) * 100}%` }}
                  />
                </span>
              )}
            </span>
            <span className="text-sm text-bpp-text-3 tabular-nums">
              {formatInteger(row.decided, locale)} {matchupCopy.sample}
            </span>
          </li>
        );
      })}
    </ul>
  );
}
