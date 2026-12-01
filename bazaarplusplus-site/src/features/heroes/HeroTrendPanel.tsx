import {
  useEffect,
  useRef,
  useState,
  type MouseEvent as ReactMouseEvent,
  type TouchEvent as ReactTouchEvent
} from 'react';

import type { Locale } from '../../app/router';
import { getHeroDisplayName, getSiteCopy } from '../../content/site-copy';
import {
  formatNullablePercent,
  formatPercent,
  formatShortDate
} from '../../shared/lib/dashboard';
import HeroBadge from '../../shared/components/HeroBadge';
import type { HeroAnalysis } from './hero-analysis';

type HeroTrendPanelProps = {
  locale: Locale;
  trend: HeroAnalysis['trend'];
  focusedHero: string | null;
  onFocusHero: (hero: string) => void;
};

type ChartPoint = {
  day: string;
  winRate: number;
  x: number;
  y: number;
};

type HoveredTrendPoint = ChartPoint & {
  hero: string;
  color: string;
};

const CHART_PADDING = { top: 20, right: 36, bottom: 36, left: 52 };
const POINT_TOOLTIP_WIDTH = 168;
const POINT_TOOLTIP_HEIGHT = 56;
const POINT_TOOLTIP_OFFSET = 18;

function clamp(value: number, min: number, max: number): number {
  return Math.min(Math.max(value, min), max);
}

function trendPath(points: ChartPoint[]): string {
  if (!points.length) return '';
  const slopes = points.slice(1).map((point, index) => {
    const from = points[index];
    return (point.y - from.y) / (point.x - from.x);
  });
  // Monotone tangents keep the curve within adjacent recorded values.
  const tangents = points.map((_, index) => {
    const before = slopes[index - 1];
    const after = slopes[index];
    if (before === undefined || after === undefined)
      return before ?? after ?? 0;
    return before * after > 0 ? (2 * before * after) / (before + after) : 0;
  });
  let path = `M ${points[0].x} ${points[0].y}`;
  for (let index = 1; index < points.length; index++) {
    const from = points[index - 1];
    const to = points[index];
    const handle = (to.x - from.x) / 3;
    path += ` C ${from.x + handle} ${from.y + handle * tangents[index - 1]} ${to.x - handle} ${to.y - handle * tangents[index]} ${to.x} ${to.y}`;
  }
  return path;
}

function getNearestChartPoint(
  event: ReactMouseEvent<SVGElement> | ReactTouchEvent<SVGElement>,
  points: ChartPoint[],
  chartWidth: number
): ChartPoint | undefined {
  if (points.length === 0) {
    return undefined;
  }

  const svg =
    event.currentTarget.ownerSVGElement ||
    (event.currentTarget as SVGSVGElement);
  const rect = svg?.getBoundingClientRect();
  if (rect == null || rect.width <= 0) {
    return points.at(-1);
  }

  const clientX = 'touches' in event ? event.touches[0].clientX : event.clientX;
  const pointerX = ((clientX - rect.left) / rect.width) * chartWidth;
  return points.reduce((nearest, point) =>
    Math.abs(point.x - pointerX) < Math.abs(nearest.x - pointerX)
      ? point
      : nearest
  );
}

export default function HeroTrendPanel({
  locale,
  trend,
  focusedHero,
  onFocusHero
}: HeroTrendPanelProps) {
  const heroCopy = getSiteCopy(locale).stats.heroes;
  const chartRef = useRef<HTMLDivElement>(null);
  const [chartWidth, setChartWidth] = useState(960);
  useEffect(() => {
    const chart = chartRef.current;
    if (!chart) return;
    const observer = new ResizeObserver(([entry]) =>
      setChartWidth(Math.max(1, entry.contentRect.width))
    );
    observer.observe(chart);
    return () => observer.disconnect();
  }, []);
  const compact = chartWidth < 540;
  const chartHeight = compact ? 224 : 320;
  const chartBottom = chartHeight - CHART_PADDING.bottom;
  const getChartX = (index: number, count: number) => {
    const plotWidth = Math.max(
      1,
      chartWidth - CHART_PADDING.left - CHART_PADDING.right
    );
    return (
      CHART_PADDING.left + plotWidth * (count <= 1 ? 0.5 : index / (count - 1))
    );
  };
  const { dayAxis, series } = trend;
  const focusedSeries = series.find(
    (heroSeries) => heroSeries.hero === focusedHero
  );
  const [hoveredPoint, setHoveredPoint] = useState<HoveredTrendPoint | null>(
    null
  );
  const clearPoint = () => setHoveredPoint(null);

  const winRates = series.flatMap((heroSeries) =>
    heroSeries.points.map((point) => point.winRate)
  );
  const minWinRate = winRates.length > 0 ? Math.min(...winRates) : 0;
  const maxWinRate = winRates.length > 0 ? Math.max(...winRates) : 1;
  const spread = Math.max(maxWinRate - minWinRate, 0.04);
  const paddedMin = clamp(
    (Math.floor(((minWinRate - spread * 0.2) * 100) / 5) * 5) / 100,
    0,
    0.95
  );
  const paddedMax = clamp(
    (Math.ceil(((maxWinRate + spread * 0.2) * 100) / 5) * 5) / 100,
    0.05,
    1
  );
  const yMin = paddedMin;
  const yMax = paddedMax;
  const getChartY = (value: number) =>
    chartBottom -
    ((value - yMin) / (yMax - yMin)) * (chartBottom - CHART_PADDING.top);
  const tickStep = yMax - yMin > 0.5 ? 20 : yMax - yMin > 0.3 ? 10 : 5;
  const firstTick = Math.ceil((yMin * 100 - 0.01) / tickStep) * tickStep;
  const lastTick = Math.floor(yMax * 100 + 0.01);
  const yAxisTicks = Array.from(
    { length: Math.floor((lastTick - firstTick) / tickStep) + 1 },
    (_, index) => firstTick + tickStep * index
  );
  const tooltipX =
    hoveredPoint == null
      ? 0
      : clamp(
          hoveredPoint.x - POINT_TOOLTIP_WIDTH / 2,
          CHART_PADDING.left,
          Math.max(CHART_PADDING.left, chartWidth - POINT_TOOLTIP_WIDTH - 8)
        );
  const tooltipY =
    hoveredPoint == null
      ? 0
      : clamp(
          hoveredPoint.y >=
            CHART_PADDING.top + POINT_TOOLTIP_HEIGHT + POINT_TOOLTIP_OFFSET
            ? hoveredPoint.y - POINT_TOOLTIP_HEIGHT - POINT_TOOLTIP_OFFSET
            : hoveredPoint.y + POINT_TOOLTIP_OFFSET,
          CHART_PADDING.top,
          chartBottom - POINT_TOOLTIP_HEIGHT
        );

  const toChartPoint = (point: {
    day: string;
    winRate: number;
  }): ChartPoint => ({
    day: point.day,
    winRate: point.winRate,
    x: getChartX(dayAxis.indexOf(point.day), dayAxis.length),
    y: getChartY(point.winRate)
  });
  const orderedSeries = focusedSeries
    ? [...series.filter((line) => line !== focusedSeries), focusedSeries]
    : series;

  return (
    <section className="hero-trend-panel bpp-panel grid min-w-0 content-start gap-3 p-3 sm:p-4">
      <div ref={chartRef} data-testid="daily-winrate-chart" className="min-w-0">
        {series.length > 0 && dayAxis.length === 1 ? (
          <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1 border-b border-bpp-line pb-3 text-sm">
            <time
              dateTime={dayAxis[0]}
              className="font-semibold text-bpp-text-1"
            >
              {formatShortDate(dayAxis[0], locale)}
            </time>
            <span className="text-bpp-text-2">{heroCopy.trend.singleDay}</span>
          </div>
        ) : series.length > 0 ? (
          <svg
            viewBox={`0 0 ${chartWidth} ${chartHeight}`}
            height={chartHeight}
            className="block w-full"
            role="img"
            aria-label={heroCopy.trend.chartAriaLabel}
          >
            {yAxisTicks.map((tick) => {
              const y = getChartY(tick / 100);
              return (
                <g key={`tick-${tick.toFixed(4)}`}>
                  <line
                    x1={CHART_PADDING.left}
                    y1={y}
                    x2={chartWidth - CHART_PADDING.right}
                    y2={y}
                    className="stroke-bpp-line"
                    strokeWidth="1"
                  />
                  <text
                    x={CHART_PADDING.left - 12}
                    y={y + 4}
                    className="fill-bpp-text-3 font-bpp-sans text-sm tabular-nums"
                    textAnchor="end"
                  >
                    {tick}%
                  </text>
                </g>
              );
            })}

            {dayAxis.map((day, index) => {
              const x = getChartX(index, dayAxis.length);
              const isLast = index === dayAxis.length - 1;
              return (
                <g key={day}>
                  {(!compact ||
                    dayAxis.length <= 4 ||
                    index === 0 ||
                    index === Math.floor(dayAxis.length / 2) ||
                    isLast) && (
                    <text
                      x={x}
                      y={chartHeight - 12}
                      className={`font-bpp-sans text-sm tabular-nums ${
                        isLast
                          ? 'fill-bpp-text-1 font-semibold'
                          : 'fill-bpp-text-3'
                      }`}
                      textAnchor="middle"
                    >
                      {formatShortDate(day, locale)}
                    </text>
                  )}
                </g>
              );
            })}

            {orderedSeries.map((heroSeries) => {
              const isFocused = heroSeries.hero === focusedSeries?.hero;
              const lineColor = isFocused
                ? `color-mix(in srgb, ${heroSeries.color} 78%, var(--bpp-text-1))`
                : heroSeries.color;
              const segments = heroSeries.segments.map((segment) => {
                const points = segment.map(toChartPoint);
                return { points, path: trendPath(points) };
              });
              const showPoint = (point: ChartPoint | undefined) => {
                if (point == null) {
                  return;
                }
                onFocusHero(heroSeries.hero);
                setHoveredPoint({
                  ...point,
                  hero: heroSeries.hero,
                  color: heroSeries.color
                });
              };

              return (
                <g
                  key={heroSeries.hero}
                  data-testid="daily-winrate-line"
                  data-hero={heroSeries.hero}
                  className="transition-opacity duration-(--bpp-t-fast)"
                >
                  {segments.map(({ path }, segmentIndex) => (
                    <path
                      key={`line-${segmentIndex}`}
                      fill="none"
                      stroke={lineColor}
                      strokeOpacity={isFocused ? '1' : '0.5'}
                      strokeWidth={isFocused ? '3' : '1.5'}
                      strokeLinejoin="round"
                      strokeLinecap="round"
                      d={path}
                    />
                  ))}
                  {segments.map(({ points, path }, segmentIndex) => (
                    <path
                      key={`hover-${segmentIndex}`}
                      fill="none"
                      stroke="transparent"
                      strokeWidth="22"
                      strokeLinejoin="round"
                      strokeLinecap="round"
                      d={path}
                      style={{ pointerEvents: 'stroke', cursor: 'pointer' }}
                      aria-hidden="true"
                      onMouseEnter={(event) =>
                        showPoint(
                          getNearestChartPoint(event, points, chartWidth)
                        )
                      }
                      onMouseMove={(event) =>
                        showPoint(
                          getNearestChartPoint(event, points, chartWidth)
                        )
                      }
                      onTouchStart={(event) =>
                        showPoint(
                          getNearestChartPoint(event, points, chartWidth)
                        )
                      }
                      onTouchMove={(event) =>
                        showPoint(
                          getNearestChartPoint(event, points, chartWidth)
                        )
                      }
                      onMouseLeave={clearPoint}
                      onTouchEnd={clearPoint}
                      onTouchCancel={clearPoint}
                      onClick={() => onFocusHero(heroSeries.hero)}
                    />
                  ))}
                  {segments.flatMap(({ points }) =>
                    points.map((point) => (
                      <circle
                        key={point.day}
                        cx={point.x}
                        cy={point.y}
                        r={isFocused ? '4.5' : '3'}
                        fill={lineColor}
                        opacity={isFocused ? 1 : points.length === 1 ? 0.65 : 0}
                        className="stroke-bpp-panel"
                        strokeWidth="2"
                        onMouseEnter={() => showPoint(point)}
                        onMouseLeave={clearPoint}
                        onFocus={() => showPoint(point)}
                        onBlur={clearPoint}
                        tabIndex={0}
                        aria-label={`${getHeroDisplayName(heroSeries.hero, locale)} ${formatShortDate(
                          point.day,
                          locale
                        )} ${formatPercent(point.winRate)}`}
                      />
                    ))
                  )}
                </g>
              );
            })}

            {hoveredPoint ? (
              <g data-testid="trend-point-tooltip" pointerEvents="none">
                <line
                  x1={hoveredPoint.x}
                  y1={CHART_PADDING.top}
                  x2={hoveredPoint.x}
                  y2={chartBottom}
                  className="stroke-bpp-text-3"
                  strokeOpacity="0.6"
                  strokeWidth="1"
                  strokeDasharray="2 3"
                />
                <circle
                  cx={hoveredPoint.x}
                  cy={hoveredPoint.y}
                  r="8"
                  fill="none"
                  stroke={hoveredPoint.color}
                  strokeWidth="2"
                  strokeOpacity="0.6"
                />
                <rect
                  data-testid="trend-tooltip-box"
                  x={tooltipX}
                  y={tooltipY}
                  width={POINT_TOOLTIP_WIDTH}
                  height={POINT_TOOLTIP_HEIGHT}
                  rx="6"
                  className="fill-bpp-selected stroke-bpp-line-strong"
                  strokeWidth="1"
                />
                <text
                  x={tooltipX + 12}
                  y={tooltipY + 22}
                  className="fill-bpp-text-1 font-bpp-sans text-sm font-semibold"
                >
                  {getHeroDisplayName(hoveredPoint.hero, locale)}
                </text>
                <text
                  x={tooltipX + 12}
                  y={tooltipY + 42}
                  className="fill-bpp-text-3 font-bpp-sans text-sm tabular-nums"
                >
                  {formatShortDate(hoveredPoint.day, locale)}
                </text>
                <text
                  x={tooltipX + POINT_TOOLTIP_WIDTH - 14}
                  y={tooltipY + 42}
                  className="fill-bpp-text-1 font-bpp-sans text-base font-semibold tabular-nums"
                  textAnchor="end"
                >
                  {formatPercent(hoveredPoint.winRate)}
                </text>
              </g>
            ) : null}
          </svg>
        ) : (
          <div className="flex h-full min-h-[220px] items-center justify-center text-bpp-body text-bpp-text-2">
            {heroCopy.snapshot.noData}
          </div>
        )}
      </div>

      {focusedSeries != null && focusedSeries.nullPointCount > 0 ? (
        <p className="text-sm text-bpp-text-3">
          {heroCopy.coverage.noTrendValue}
        </p>
      ) : null}

      <div className="hero-trend-legend">
        {series.map((heroSeries) => {
          const isFocused = heroSeries.hero === focusedSeries?.hero;
          return (
            <button
              key={heroSeries.hero}
              type="button"
              onMouseEnter={() => onFocusHero(heroSeries.hero)}
              onFocus={() => onFocusHero(heroSeries.hero)}
              onClick={() => onFocusHero(heroSeries.hero)}
              className="min-w-0 cursor-pointer rounded-bpp-control"
              aria-pressed={isFocused}
              aria-label={`${getHeroDisplayName(heroSeries.hero, locale)} ${formatNullablePercent(heroSeries.latestWinRate)}`}
            >
              <HeroBadge
                hero={heroSeries.hero}
                locale={locale}
                variant="portrait"
                selected={isFocused}
              >
                {formatNullablePercent(heroSeries.latestWinRate)}
              </HeroBadge>
            </button>
          );
        })}
      </div>
    </section>
  );
}
