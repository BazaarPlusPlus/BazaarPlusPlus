import { useState } from 'react';
import {
  ChevronRight,
  History as HistoryIcon,
  Image as ImageIcon,
  ImageOff,
  RefreshCw
} from 'lucide-react';
import { Link } from 'react-router-dom';
import {
  Button,
  buttonClassName,
  StatusPanel,
  StatusBanner
} from '@bazaarplusplus/ui';
import {
  useCardCatalog,
  HeroBadge,
  heroName,
  RankBadge,
  RunOutcomeBadge
} from '@bazaarplusplus/ui/game';
import { CardBoard } from '../features/shared/CardBoard';
import { PageShell } from '../components/ui/PageShell';
import { ProblemBanner } from '../components/ui/ProblemBanner';
import {
  formatDateTime,
  formatGameMode,
  formatRank,
  formatRatingDelta,
  formatRunResultLabel,
  ratingDeltaTrend
} from '../features/history/format';
import { HistoryCardCatalog } from '../features/history/HistoryCardCatalog';
import { HistoryFilters } from '../features/history/HistoryFilters';
import { HistoryOverview } from '../features/history/HistoryOverview';
import { isFiltered } from '../features/history/pagination';
import {
  presentHistoryProblem,
  type HistoryPageProblem
} from '../features/history/historyProblems';
import { useHistoryPage } from '../features/history/useHistoryPage';
import { useHistoryUnavailableGuidance } from '../features/history/useHistoryUnavailableGuidance';
import { LEGACY_DATA_SECTION_ID } from '../features/install/LegacyDataPanel';
import type {
  EndGameProcessOutcome,
  HistoryThumbnails
} from '../features/history/historyListWorkflow';
import { isWindowsPlatform } from '../features/shared/platform';
import { useToast } from '../components/ui/Toast';
import { useI18n } from '../i18n/LocaleProvider';
import type { MessageKey } from '../i18n/messages';
import type { HistoryRunRow } from '../types/backend';

export default function History() {
  const page = useHistoryPage();
  const { t } = useI18n();
  const { pagination } = page;

  return (
    <PageShell
      title={t('historyTitle')}
      action={
        <Button
          variant="ghost"
          size="sm"
          onClick={page.refresh}
          busy={page.busy}
          icon={<RefreshCw />}
        >
          {t('refresh')}
        </Button>
      }
    >
      {page.state.phase === 'initial-loading' ? (
        <StatusPanel
          headingLevel={3}
          kind="loading"
          title={t('historyLoading')}
        />
      ) : page.state.phase === 'blocking-failure' ? (
        <HistoryProblemBanner
          problem={page.state.problem}
          onRetry={page.refresh}
          onEndGameProcess={page.endLeftoverGameProcess}
          endingGameProcess={page.endingGameProcess}
        />
      ) : (
        <HistoryCardCatalog
          preloadLocaleText={false}
          showProgress={false}
          dialog={false}
        >
          <HistoryOverview
            summary={page.state.data.summary}
            onCompleted={page.refresh}
          />

          {page.state.refresh.phase === 'failed' && (
            <HistoryProblemBanner
              problem={page.state.refresh.problem}
              onRetry={page.refresh}
              onEndGameProcess={page.endLeftoverGameProcess}
              endingGameProcess={page.endingGameProcess}
            />
          )}

          {page.state.phase === 'ready-content' &&
            page.thumbnailsUnavailable && (
              <ThumbnailWarning runs={page.state.data.runs} />
            )}

          {(page.state.data.heroes.length > 0 || isFiltered(page.filter)) && (
            <HistoryFilters
              filter={page.filter}
              heroes={page.state.data.heroes}
              heroRatings={page.state.data.hero_ratings}
              keyCards={page.state.data.key_cards}
              onChange={page.setFilter}
            />
          )}

          <div className="bpp-history-run-list">
            {page.state.phase === 'ready-empty' && isFiltered(page.filter) ? (
              <StatusPanel
                headingLevel={3}
                kind="empty"
                icon={<HistoryIcon />}
                title={t('historyNoMatchingRuns')}
              />
            ) : page.state.phase === 'ready-empty' ? (
              <StatusPanel
                headingLevel={3}
                kind="empty"
                icon={<HistoryIcon />}
                title={t('noLocalRuns')}
                body={t('historyEmptyDescription')}
                actions={
                  <>
                    <Button
                      size="sm"
                      busy={page.busy}
                      onClick={page.refresh}
                      icon={<RefreshCw />}
                    >
                      {t('historyEmptyRefresh')}
                    </Button>
                    <Link
                      to="/"
                      className={buttonClassName({
                        variant: 'ghost',
                        size: 'sm'
                      })}
                    >
                      {t('historyEmptyInstall')}
                    </Link>
                  </>
                }
              />
            ) : (
              page.state.data.runs.map((run: HistoryRunRow) => (
                <RunRow
                  key={run.run_id}
                  run={run}
                  historySearch={page.search}
                  thumbnailUrl={page.thumbnailUrl(run)}
                  thumbnailAttempt={page.thumbnailAttempt}
                  thumbnails={page.thumbnails}
                />
              ))
            )}
          </div>
          {page.state.phase === 'ready-content' && (
            <nav
              className="bpp-history-pagination"
              aria-label={t('historyPagination')}
            >
              <span role="status" aria-live="polite">
                {t('historyPageRange', {
                  start: pagination.start,
                  end: pagination.end,
                  total: pagination.total ?? 0
                })}
              </span>
              <div className="flex items-center gap-3">
                <Button
                  size="sm"
                  disabled={pagination.previousDisabled}
                  onClick={() => page.goToPage(pagination.page - 1)}
                >
                  {t('historyPreviousPage')}
                </Button>
                <span>
                  {t('historyPageNumber', {
                    page: pagination.page,
                    total: pagination.pageCount
                  })}
                </span>
                <Button
                  size="sm"
                  disabled={pagination.nextDisabled}
                  onClick={() => page.goToPage(pagination.page + 1)}
                >
                  {t('historyNextPage')}
                </Button>
              </div>
            </nav>
          )}
        </HistoryCardCatalog>
      )}
    </PageShell>
  );
}

function needsThumbnail(run: HistoryRunRow, available: boolean) {
  return run.final_board === null || (!available && run.thumbnail_url !== null);
}

function ThumbnailWarning({ runs }: { runs: HistoryRunRow[] }) {
  const { t } = useI18n();
  const { ready } = useCardCatalog();
  if (!runs.some((run) => run.screenshot_id && needsThumbnail(run, ready)))
    return null;
  return (
    <StatusBanner
      tone="warning"
      icon={<ImageOff size={16} />}
      message={
        <p className="m-0">{t('historyProblemThumbnailsUnavailable')}</p>
      }
    />
  );
}

function RunRow({
  run,
  historySearch,
  thumbnailUrl,
  thumbnailAttempt,
  thumbnails
}: {
  run: HistoryRunRow;
  historySearch: string;
  thumbnailUrl: string | null;
  thumbnailAttempt: number;
  thumbnails: HistoryThumbnails;
}) {
  const { locale, t } = useI18n();
  const { ready, terms } = useCardCatalog();
  const result = formatRunResultLabel(run);
  const ratingDelta = formatRatingDelta(run.final_player_rating_delta);
  const rankName =
    run.final_player_rank && formatRank(run.final_player_rank, t);
  const rankTitle = [
    rankName,
    run.final_player_rating !== null &&
      `${t('runStatRating')} ${run.final_player_rating}${ratingDelta ? ` (${ratingDelta})` : ''}`,
    run.final_player_peak_rating !== null &&
      `${t('seasonPeak')} ${run.final_player_peak_rating}`
  ]
    .filter(Boolean)
    .join(' · ');
  const detailPath = `/history/${encodeURIComponent(run.run_id)}`;
  const fallbackLabel = t(
    !run.screenshot_id
      ? 'historyPreviewEmpty'
      : thumbnails === 'pending'
        ? 'historyPreviewLoading'
        : 'historyPreviewFallback'
  );

  return (
    <Link
      to={detailPath}
      state={{ historySearch }}
      className="bpp-history-run-card"
    >
      {run.final_board && !needsThumbnail(run, ready) ? (
        <div className="bpp-history-run-preview">
          <CardBoard
            cards={run.final_board}
            frame="auto"
            className="bpp-history-board"
            ariaLabel={terms.replay.board}
            emptyLabel={terms.emptyBoard}
          />
        </div>
      ) : (
        <RunThumbnail
          key={thumbnailUrl ?? 'thumbnail-unavailable'}
          thumbnailUrl={thumbnailUrl}
          thumbnailAttempt={thumbnailAttempt}
          fallbackLabel={fallbackLabel}
        />
      )}
      <span className="bpp-history-run-info">
        <span className="bpp-history-run-main">
          <span className="bpp-history-run-title">
            <HeroBadge
              name={heroName(run.hero, locale, 'playable')}
              heroKey={run.hero}
              variant="portrait"
            />
            {result.tier ? (
              <RunOutcomeBadge
                tier={result.tier}
                label={t(
                  result.tier === 'misfortune' ? 'historyDefeat' : result.key
                )}
              />
            ) : (
              <span className="bpp-outcome" data-state={result.state}>
                {t(
                  result.state === 'abandoned'
                    ? 'runStatusAbandoned'
                    : 'runStatusActive'
                )}
              </span>
            )}
            <ChevronRight
              size={16}
              className="bpp-history-run-chevron"
              aria-label={t('viewDetail')}
            />
          </span>
          <span className="bpp-history-run-metrics">
            {run.victories === null ? (
              <span className="bpp-history-run-empty">
                {t('historyNoBattles')}
              </span>
            ) : (
              <span className="bpp-history-run-record">
                <span className="bpp-history-run-wins">
                  <strong>{run.victories}</strong>
                  {t('historyWinUnit')}
                </span>
                {run.losses !== null && (
                  <>
                    {' '}
                    {run.losses}
                    {t('historyLossUnit')}
                  </>
                )}
              </span>
            )}
            {rankTitle && (
              <span className="bpp-history-run-rating" title={rankTitle}>
                {run.final_player_rank && (
                  <RankBadge
                    rank={run.final_player_rank}
                    label={rankName}
                    compact
                  />
                )}
                {run.final_player_rating !== null && (
                  <span>
                    {run.final_player_rating}
                    {run.is_new_peak && (
                      <span
                        className="bpp-history-peak"
                        aria-label={t('newSeasonPeak')}
                        role="img"
                      >
                        ★
                      </span>
                    )}
                    {ratingDelta && run.final_player_rating_delta !== null && (
                      <span
                        className="bpp-history-rating-delta"
                        data-trend={ratingDeltaTrend(
                          run.final_player_rating_delta
                        )}
                      >
                        {ratingDelta}
                      </span>
                    )}
                  </span>
                )}
              </span>
            )}
          </span>
        </span>
        <span className="bpp-history-run-footer">
          <time dateTime={run.started_at_utc}>
            {formatDateTime(run.started_at_utc, locale)}
          </time>
          <span>{formatGameMode(run.game_mode, t)}</span>
        </span>
      </span>
    </Link>
  );
}

function RunThumbnail({
  thumbnailUrl,
  thumbnailAttempt,
  fallbackLabel
}: {
  thumbnailUrl: string | null;
  thumbnailAttempt: number;
  fallbackLabel: string;
}) {
  // A failed image retries after the next thumbnail preparation, not on every render.
  const [failed, setFailed] = useState<{
    url: string;
    attempt: number;
  } | null>(null);
  const visibleUrl =
    thumbnailUrl &&
    !(failed?.url === thumbnailUrl && failed.attempt === thumbnailAttempt)
      ? thumbnailUrl
      : null;

  return (
    <div className="bpp-history-run-preview">
      {visibleUrl ? (
        // The server rounds crop dimensions to source pixels, so display the entire strip.
        <img
          src={visibleUrl}
          alt=""
          loading="lazy"
          decoding="async"
          onError={() =>
            setFailed({ url: visibleUrl, attempt: thumbnailAttempt })
          }
          className="bpp-history-run-preview-image"
        />
      ) : (
        <span className="bpp-history-run-preview-empty">
          <ImageIcon size={16} aria-hidden="true" />
          <span>{fallbackLabel}</span>
        </span>
      )}
    </div>
  );
}

function HistoryProblemBanner({
  problem,
  onRetry,
  onEndGameProcess,
  endingGameProcess
}: {
  problem: HistoryPageProblem;
  onRetry: () => void;
  onEndGameProcess: (gamePath: string) => Promise<EndGameProcessOutcome>;
  endingGameProcess: boolean;
}) {
  const { t } = useI18n();
  const { showToast } = useToast();
  const guidance = useHistoryUnavailableGuidance(
    problem.code === 'history_unavailable'
  );

  const endGameProcess = async () => {
    const outcome = await onEndGameProcess(problem.params.game_path);
    showToast({
      tone: outcome === 'failed' ? 'error' : 'success',
      message: t(endGameProcessMessageKey(outcome))
    });
  };

  return (
    <ProblemBanner
      message={
        guidance === 'reinstall'
          ? t('historyUnavailableReinstall')
          : presentHistoryProblem(problem, t)
      }
      problem={problem}
      onRetry={onRetry}
      actions={
        <>
          {problem.code === 'history_unavailable' && (
            <Link
              to={guidance ? `/#${LEGACY_DATA_SECTION_ID}` : '/'}
              className={buttonClassName({ size: 'sm' })}
            >
              {t('historyOpenInstall')}
            </Link>
          )}
          {problem.code === 'history_read_blocked_by_game' && (
            <Button
              size="sm"
              variant="danger"
              onClick={() => void endGameProcess()}
              busy={endingGameProcess}
            >
              {t('historyEndGameProcess')}
            </Button>
          )}
        </>
      }
    />
  );
}

function endGameProcessMessageKey(outcome: EndGameProcessOutcome): MessageKey {
  switch (outcome) {
    case 'terminated':
      return 'historyEndGameProcessDone';
    case 'already-exited':
      return 'historyEndGameProcessNotFound';
    case 'failed':
      // The recovery step names a real OS surface, so it has to match the host.
      return isWindowsPlatform()
        ? 'historyEndGameProcessFailedWindows'
        : 'historyEndGameProcessFailedMac';
  }
}
