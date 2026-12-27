import {
  heroName,
  useCardCatalog,
  type CardFrameMode
} from '@bazaarplusplus/ui/game';
import { memo, useLayoutEffect, useRef } from 'react';
import type { StreamOverlayDisplayMode } from '../types/backend';
import {
  metaStackAspectRatio,
  secondaryBadgeAsset,
  winsBadgeAsset
} from './badges';
import { CardBoard } from '../features/shared/CardBoard';
import type { HistoryRun } from './state';

const HistoryRunRow = memo(function HistoryRunRow({
  run,
  displayMode,
  frame
}: {
  run: HistoryRun;
  displayMode: StreamOverlayDisplayMode;
  frame: CardFrameMode;
}) {
  const catalog = useCardCatalog();
  const { locale } = catalog;
  const zh = locale === 'zh';
  const metaRef = useRef<HTMLElement | null>(null);
  const visualRef = useRef<HTMLDivElement | null>(null);
  const ratio = metaStackAspectRatio(displayMode);

  useLayoutEffect(() => {
    const meta = metaRef.current;
    const visual = visualRef.current;
    if (!meta || !visual) return;

    const getMeasureTarget = (): HTMLElement =>
      visual.querySelector<HTMLElement>('.bpp-card-frame') ??
      visual.querySelector<HTMLElement>('.bpp-board-card') ??
      visual.querySelector<HTMLElement>('.bpp-board-slot') ??
      visual.querySelector<HTMLElement>('.v2-strip-stage img') ??
      visual;

    const syncHeight = () => {
      const measuredHeight = getMeasureTarget().getBoundingClientRect().height;
      const visualHeight =
        measuredHeight > 0
          ? measuredHeight
          : visual.getBoundingClientRect().height;
      if (visualHeight <= 0) return;

      const stack = meta.querySelector<HTMLElement>('.v2-meta-stack');
      const gap = stack
        ? Number.parseFloat(getComputedStyle(stack).rowGap) || 0
        : 0;
      const targetHeight = Math.round(visualHeight * 100) / 100;
      const targetWidth =
        Math.round(Math.max(0, (targetHeight - gap) * ratio) * 100) / 100;
      const prevHeight = Number.parseFloat(meta.style.height) || 0;
      const prevWidth = Number.parseFloat(meta.style.width) || 0;
      if (Math.abs(targetHeight - prevHeight) > 0.1) {
        meta.style.height = `${targetHeight}px`;
      }
      if (Math.abs(targetWidth - prevWidth) > 0.1) {
        meta.style.width = `${targetWidth}px`;
      }
    };

    syncHeight();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(syncHeight);
    observer.observe(visual);
    return () => observer.disconnect();
  }, [catalog, frame, ratio, run.board_cards.length, run.strip_url]);

  const title = heroName(run.hero || 'Unknown', locale);
  const winsSrc = winsBadgeAsset(run.victories, run.prestige);
  const secondarySrc = secondaryBadgeAsset(
    run.hero,
    run.battle_count,
    displayMode
  );

  return (
    <article className="v2-run-row">
      <div className="v2-run-card">
        <section className="v2-run-meta" ref={metaRef}>
          <div className={`v2-meta-stack mode-${displayMode}`}>
            <div className="v2-metric-tile">
              <img
                className="v2-metric-badge-svg"
                src={winsSrc}
                alt={`${run.victories ?? 0} wins`}
                loading="eager"
              />
            </div>
            <div className="v2-metric-tile">
              <img
                className="v2-metric-badge-svg"
                src={secondarySrc}
                alt={
                  displayMode === 'current'
                    ? `${run.battle_count ?? 0} battles with ${title}`
                    : `${title} hero badge`
                }
                loading="eager"
              />
            </div>
          </div>
        </section>
        <div className="v2-run-visual" ref={visualRef}>
          {run.board_cards.length > 0 ? (
            <CardBoard
              className="v2-board-embedded"
              cards={run.board_cards}
              frame={frame}
              showStats={false}
              ariaLabel={zh ? `${title} 终局阵容` : `${title} final board`}
            />
          ) : run.strip_url ? (
            <div className="v2-strip-stage">
              <img
                src={run.strip_url}
                alt={zh ? `${title} 战绩截图` : `${title} run strip`}
                loading="eager"
              />
            </div>
          ) : (
            <CardBoard
              className="v2-board-embedded"
              cards={[]}
              frame={frame}
              showStats={false}
              ariaLabel={zh ? `${title} 终局阵容` : `${title} final board`}
            />
          )}
        </div>
      </div>
    </article>
  );
});

export function HistoryRunList({
  runs,
  displayMode,
  frame
}: {
  runs: HistoryRun[];
  displayMode: StreamOverlayDisplayMode;
  frame: CardFrameMode;
}) {
  const { locale } = useCardCatalog();
  const zh = locale === 'zh';
  if (runs.length === 0) return null;
  return (
    <section
      className="v2-run-list"
      aria-label={zh ? '本场历史战绩' : 'Session history'}
    >
      {runs.map((run) => (
        <HistoryRunRow
          key={run.run_id}
          run={run}
          displayMode={displayMode}
          frame={frame}
        />
      ))}
    </section>
  );
}
