import { useEffect, useMemo, useRef } from 'react';
import { CardCatalog, publishedCardSource } from '@bazaarplusplus/ui/game';
import { HistoryRunList } from './HistoryRunList';
import { LiveStashBoard } from './LiveStashBoard';
import { RunDayStrip } from './RunDayStrip';
import type { OverlayOptions } from './options';
import { resolveSettings, useOverlayState } from './state';

function OverlayShellHeader({ statusLabel }: { statusLabel: string }) {
  return (
    <header className="v2-header">
      <div
        className="v2-header-lockup"
        aria-label="BazaarPlusPlus overlay status"
      >
        <div className="v2-header-brand" aria-hidden="true">
          BazaarPlusPlus
        </div>
        <div className="v2-status-pill">
          <span className="v2-status-dot" aria-hidden="true" />
          <p className="v2-status-line">{statusLabel}</p>
        </div>
      </div>
    </header>
  );
}

function reloadOverlay() {
  window.location.reload();
}

export function OverlayV2App({
  options,
  onVersionSwitch = reloadOverlay
}: {
  options: OverlayOptions;
  onVersionSwitch?: () => void;
}) {
  const { lang, frame } = options;
  const { state, stale } = useOverlayState();
  const settings = resolveSettings(state?.settings);
  const reloadedRef = useRef(false);

  useEffect(() => {
    if (
      !reloadedRef.current &&
      state?.settings?.overlay_version === 'v1' &&
      window.location.pathname === '/overlay'
    ) {
      reloadedRef.current = true;
      onVersionSwitch();
    }
  }, [onVersionSwitch, state?.settings?.overlay_version]);

  const revision = state?.catalog_revision;
  const source = useMemo(
    () =>
      revision ? { base: '/card-catalog', revision } : publishedCardSource,
    [revision]
  );

  const isLiveRun = state?.mode === 'live';
  const showStash = isLiveRun && settings.show_stash && state.stash_available;
  const hasDays =
    isLiveRun &&
    state?.run != null &&
    ((state.battles.length ?? 0) > 0 || state.run.day != null);
  const showDays = settings.show_days && hasDays;
  const historyRuns = state?.history_runs ?? [];
  const showHistory = settings.show_history && historyRuns.length > 0;
  const hasCurrentRun = showStash || showDays;
  const hasContent = hasCurrentRun || showHistory;

  const statusTone = stale ? 'stale' : hasContent ? 'live' : 'empty';
  const statusLabel = stale ? 'Retrying' : hasContent ? 'Live' : 'Waiting';

  if (!state || !hasContent) {
    return (
      <main className={`v2-overlay ${statusTone}`}>
        <section className="v2-shell">
          <OverlayShellHeader statusLabel={statusLabel} />
          <section className="v2-empty-state">
            <p className="v2-empty-title">
              {lang === 'zh' ? '等待对局开始…' : 'Waiting for match…'}
            </p>
            <p className="v2-empty-detail">
              {lang === 'zh'
                ? '进入对局后将自动展示实时背包、每日对阵与本场历史战绩。'
                : 'Start a match and the overlay will update automatically.'}
            </p>
          </section>
        </section>
      </main>
    );
  }

  return (
    <CardCatalog source={source} locale={lang} preloadLocaleText={false}>
      <main className={`v2-overlay ${statusTone}`}>
        <section className="v2-shell">
          <OverlayShellHeader statusLabel={statusLabel} />

          {showStash && <LiveStashBoard state={state} frame={frame} />}

          {showDays && state.run && (
            <RunDayStrip run={state.run} battles={state.battles} live />
          )}

          {hasCurrentRun && showHistory && (
            <div className="v2-section-divider" aria-hidden="true" />
          )}

          {showHistory && (
            <HistoryRunList
              runs={historyRuns}
              displayMode={settings.display_mode}
              frame={frame}
            />
          )}
        </section>
      </main>
    </CardCatalog>
  );
}
