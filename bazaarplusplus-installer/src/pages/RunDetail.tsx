import type { ReactNode } from 'react';
import { LocalDays } from '../features/history/LocalDays';
import {
  ArrowLeft,
  FileQuestion,
  FolderOpen,
  Image as ImageIcon,
  RefreshCw,
  Trash2,
  Video
} from 'lucide-react';
import { BattleBoards } from '../features/history/BattleBoards';
import { HistoryCardCatalog } from '../features/history/HistoryCardCatalog';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import {
  Button,
  buttonClassName,
  SpinnerIcon,
  StatusPanel
} from '@bazaarplusplus/ui';
import {
  fillTerm,
  gameTerms,
  HeroBadge,
  heroName,
  RankBadge,
  RunOutcomeBadge,
  useCardCatalog
} from '@bazaarplusplus/ui/game';
import { ConfirmDialog } from '../components/ui/ConfirmDialog';
import { PageShell } from '../components/ui/PageShell';
import { ProblemBanner } from '../components/ui/ProblemBanner';
import type { HistoryBattleRow } from '../types/backend';
import { useRunDetailPage } from '../features/history/useRunDetailPage';
import {
  formatBattleResult,
  formatBytes,
  formatDateTime,
  formatDuration,
  formatGameMode,
  formatRank,
  formatRatingDelta,
  formatRunResultLabel,
  formatRunStatusKey,
  toneColorClass
} from '../features/history/format';
import {
  presentRunDetailProblem,
  runDetailProblemFromError,
  type RunDetailProblem
} from '../features/history/runDetailProblems';
import { useConfirmedOperation } from '../features/shared/confirmedOperation';
import { useI18n } from '../i18n/LocaleProvider';
import { ModalSource } from '../components/ui/ModalCoordinator';
import {
  historyListPath,
  parseHistoryQuery
} from '../features/history/pagination';
import {
  VideoDeleteSummary,
  type VideoDeleteTarget
} from '../features/history/VideoDeleteSummary';

export default function RunDetail() {
  const navigate = useNavigate();
  const location = useLocation();
  const historyList = parseHistoryQuery(
    new URLSearchParams(String(location.state?.historySearch ?? ''))
  );
  const page = useRunDetailPage();
  const detail = page.detail;
  const { locale, t } = useI18n();
  const terms = gameTerms[locale];
  const runResult = detail ? formatRunResultLabel(detail.run) : null;
  const deleteOperation = useConfirmedOperation<
    VideoDeleteTarget,
    RunDetailProblem
  >();
  const pendingDelete = deleteOperation.state?.target ?? null;
  const screenshotAvailability = page.screenshot;
  const screenshotFailure = page.screenshot.problem;

  const confirmDelete = () =>
    deleteOperation.controller.run(
      (target) => page.deleteVideo(target.battleId, target.videoId),
      runDetailProblemFromError
    );

  const pageTitle =
    (detail ? heroName(detail.run.hero, locale, 'playable') : undefined) ??
    (page.state.phase === 'initial-loading'
      ? t('runDetailLoading')
      : page.state.phase === 'not-found'
        ? t('runDetailNotFound')
        : t('runDetailUnavailable'));

  return (
    <PageShell
      title={pageTitle}
      leading={
        <Button
          variant="ghost"
          size="icon"
          onClick={() => navigate(historyListPath(historyList))}
          title={t('runDetailBack')}
          aria-label={t('runDetailBack')}
          icon={<ArrowLeft />}
        />
      }
      meta={
        detail
          ? `${formatGameMode(detail.run.game_mode, t)} · ${t(formatRunStatusKey(detail.run.status))}`
          : undefined
      }
      action={
        <Button
          variant="ghost"
          size="sm"
          onClick={() => void page.refresh()}
          disabled={page.busy}
          busy={page.refreshing}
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
          title={t('runDetailLoading')}
        />
      ) : page.state.phase === 'not-found' ? (
        <StatusPanel
          headingLevel={3}
          kind="not-found"
          icon={<FileQuestion />}
          title={t('runDetailNotFound')}
          actions={
            <Button size="sm" onClick={() => void page.refresh()}>
              {t('retry')}
            </Button>
          }
        />
      ) : page.state.phase === 'blocking-failure' ? (
        <RunDetailProblemBanner
          problem={page.state.problem}
          onRetry={() => void page.refresh()}
        />
      ) : detail ? (
        <>
          {page.state.refresh.phase === 'failed' && (
            <RunDetailProblemBanner
              problem={page.state.refresh.problem}
              onRetry={() => void page.refresh()}
            />
          )}

          {page.state.refresh.phase === 'refreshing' && (
            <p role="status" aria-live="polite" className="bpp-inline-status">
              <SpinnerIcon size={14} />
              {t('runDetailRefreshing')}
            </p>
          )}

          <HistoryCardCatalog catalogKey={detail.run.run_id}>
            <section className="bpp-panel bpp-run-summary">
              <div className="bpp-row">
                <HeroBadge
                  name={heroName(detail.run.hero, locale, 'playable')}
                  heroKey={detail.run.hero}
                  variant="portrait"
                />
                {runResult?.tier ? (
                  <RunOutcomeBadge
                    tier={runResult.tier}
                    label={t(runResult.key)}
                  />
                ) : (
                  <span className="bpp-outcome" data-state={runResult?.state}>
                    {runResult ? t(runResult.key) : '-'}
                  </span>
                )}
                <div className="bpp-row-copy bpp-selectable">
                  <span className="bpp-row-title">
                    {t('runDetailPlayer')} {detail.run.player_name ?? '-'}
                  </span>
                  <span className="bpp-row-description bpp-tnum">
                    {formatDateTime(detail.run.started_at_utc, locale)} –{' '}
                    {formatDateTime(detail.run.ended_at_utc, locale)}
                  </span>
                </div>
                <Button
                  size="sm"
                  disabled={
                    !detail.run.screenshot_id || screenshotAvailability.disabled
                  }
                  busy={screenshotAvailability.running}
                  onClick={() => void page.revealScreenshot()}
                  icon={<ImageIcon />}
                >
                  {t('openScreenshotLocation')}
                </Button>
              </div>

              {screenshotFailure && (
                <div className="px-4 pb-3">
                  <RunDetailProblemBanner
                    problem={screenshotFailure}
                    onRetry={() => void page.revealScreenshot()}
                  />
                </div>
              )}

              <div className="bpp-run-detail-stats">
                <StatBlock
                  label={t('statWinLoss')}
                  value={`${detail.run.victories ?? '-'} / ${detail.run.losses ?? '-'}`}
                />
                <StatBlock
                  label={t('statFinalDay')}
                  value={
                    detail.run.final_day === null
                      ? '-'
                      : String(detail.run.final_day)
                  }
                />
                <StatBlock
                  label={t('statFinalRank')}
                  title={
                    detail.run.final_player_rank
                      ? formatRank(detail.run.final_player_rank, t)
                      : '-'
                  }
                  value={
                    detail.run.final_player_rank ? (
                      <RankBadge rank={detail.run.final_player_rank} />
                    ) : (
                      '-'
                    )
                  }
                />
                <StatBlock
                  label={t('statFinalRating')}
                  value={finalRating(
                    detail.run.final_player_rating,
                    detail.run.final_player_rating_delta
                  )}
                />
                {detail.run.final_player_peak_rating !== null && (
                  <StatBlock
                    label={t('seasonPeak')}
                    value={String(detail.run.final_player_peak_rating)}
                  />
                )}
              </div>
            </section>

            <LocalDays
              detail={detail}
              renderBattleActions={(battleId) => {
                const target = detail.battles.find(
                  (b) => b.battle_id === battleId
                );
                if (!target) return null;
                return (
                  <BattleVideoActions
                    battle={target}
                    page={page}
                    onRequestDelete={(b) => {
                      if (!b.video) return;
                      deleteOperation.controller.request({
                        kind: 'delete-video',
                        battleId: b.battle_id,
                        videoId: b.video.video_id,
                        runStartedAt: detail.run.started_at_utc,
                        day: b.day,
                        opponent:
                          [
                            b.opponent_name,
                            b.opponent_hero &&
                              heroName(b.opponent_hero, locale, 'playable')
                          ]
                            .filter(Boolean)
                            .join(' · ') || '-',
                        durationMs: b.video.duration_ms
                      });
                    }}
                  />
                );
              }}
              empty={
                <StatusPanel
                  headingLevel={3}
                  kind="empty"
                  framed={false}
                  icon={<Video />}
                  title={t('noLocalBattles')}
                  body={t('noLocalBattlesDescription')}
                  actions={
                    <Button
                      size="sm"
                      onClick={() => void page.refresh()}
                      disabled={page.busy}
                      busy={page.refreshing}
                      icon={<RefreshCw />}
                    >
                      {t('refresh')}
                    </Button>
                  }
                />
              }
              renderBattles={(dayBattles) => (
                <div className="overflow-x-auto">
                  <table className="bpp-table">
                    <colgroup>
                      <col style={{ width: '10%' }} />
                      <col style={{ width: '18%' }} />
                      <col style={{ width: '23%' }} />
                      <col style={{ width: '16%' }} />
                      <col style={{ width: '11%' }} />
                      <col style={{ width: '22%' }} />
                    </colgroup>
                    <thead>
                      <tr>
                        <th scope="col">{t('battleColResult')}</th>
                        <th scope="col">{t('battleColOpponentHero')}</th>
                        <th scope="col">{t('battleColOpponentPlayer')}</th>
                        <th scope="col">{t('battleColRank')}</th>
                        <th scope="col">{t('battleColRating')}</th>
                        <th scope="col" className="text-right">
                          {t('battleColVideo')}
                        </th>
                      </tr>
                    </thead>
                    <tbody>
                      {dayBattles.map((battle) =>
                        'battle_id' in battle ? (
                          <BattleRow
                            key={battle.battle_id}
                            battle={battle}
                            page={page}
                            onRequestDelete={(target) => {
                              if (!target.video) return;
                              deleteOperation.controller.request({
                                kind: 'delete-video',
                                battleId: target.battle_id,
                                videoId: target.video.video_id,
                                runStartedAt: detail.run.started_at_utc,
                                day: target.day,
                                opponent:
                                  [
                                    target.opponent_name,
                                    target.opponent_hero &&
                                      heroName(
                                        target.opponent_hero,
                                        locale,
                                        'playable'
                                      )
                                  ]
                                    .filter(Boolean)
                                    .join(' · ') || '-',
                                durationMs: target.video.duration_ms
                              });
                            }}
                          />
                        ) : (
                          <FallbackMonsterRow
                            key={battle.id}
                            encounterId={battle.encounterId}
                            outcome={battle.outcome}
                            hour={battle.hour}
                            terms={terms}
                          />
                        )
                      )}
                    </tbody>
                  </table>
                </div>
              )}
            />
          </HistoryCardCatalog>
        </>
      ) : null}

      <ModalSource
        id="route:delete-video"
        open={pendingDelete !== null}
        priority={
          deleteOperation.state?.phase === 'running'
            ? 'critical'
            : 'confirmation'
        }
        dismissalPolicy={
          deleteOperation.state?.phase === 'running' ? 'blocked' : 'dismissible'
        }
      >
        {pendingDelete && (
          <ConfirmDialog
            titleId="delete-video-modal-title"
            title={t('deleteVideoConfirmTitle')}
            tone="danger"
            confirmLabel={
              deleteOperation.state?.phase === 'failed'
                ? t('retry')
                : t('deleteVideoConfirmAction')
            }
            busyLabel={t('deleteVideoRunning')}
            busy={deleteOperation.state?.phase === 'running'}
            activeDismissalPolicy={{ kind: 'blocked' }}
            dismissLabel={
              deleteOperation.state?.phase === 'failed' ? t('close') : undefined
            }
            onConfirm={confirmDelete}
            onClose={deleteOperation.controller.dismiss}
          >
            <VideoDeleteSummary target={pendingDelete} />
            <p>{t('deleteVideoConfirmBody')}</p>
            {deleteOperation.state?.phase === 'failed' && (
              <RunDetailProblemBanner problem={deleteOperation.state.problem} />
            )}
          </ConfirmDialog>
        )}
      </ModalSource>
    </PageShell>
  );
}

function FallbackMonsterRow({
  encounterId,
  outcome,
  hour,
  terms
}: {
  encounterId: string | null;
  outcome: 'win' | 'loss' | null;
  hour: number | null;
  terms: (typeof gameTerms)['zh'];
}) {
  const { t } = useI18n();
  const { name } = useCardCatalog();
  const monsterLabel = encounterId
    ? (name(encounterId) ?? encounterId.slice(0, 8))
    : null;
  return (
    <tr>
      <td>
        {outcome &&
          t(outcome === 'win' ? 'battleResultWin' : 'battleResultLoss')}
      </td>
      <td colSpan={5}>
        {terms.replay.kinds.monster} {monsterLabel}{' '}
        {hour !== null && fillTerm(terms.replay.hour, { n: hour })}
      </td>
    </tr>
  );
}

function finalRating(rating: number | null, delta: number | null) {
  if (rating === null) return '-';
  const change = formatRatingDelta(delta);
  return change ? `${rating} (${change})` : String(rating);
}

function StatBlock({
  label,
  value,
  title
}: {
  label: string;
  value: ReactNode;
  title?: string;
}) {
  return (
    <div className="bpp-run-detail-stat">
      <span className="bpp-run-detail-stat-label">{label}</span>
      <span
        title={title ?? (typeof value === 'string' ? value : undefined)}
        className="bpp-run-detail-stat-value"
      >
        {value}
      </span>
    </div>
  );
}

function BattleRow({
  battle,
  page,
  onRequestDelete
}: {
  battle: HistoryBattleRow;
  page: ReturnType<typeof useRunDetailPage>;
  onRequestDelete: (battle: HistoryBattleRow) => void;
}) {
  const { locale, t } = useI18n();
  const battleResult = formatBattleResult(battle.result);
  const {
    reveal: videoAvailability,
    delete: deleteAvailability,
    failure
  } = page.battles[battle.battle_id];
  const actionLabel = (action: string) =>
    t('battleVideoActionLabel', {
      action,
      day: battle.day ?? '-',
      opponent:
        battle.opponent_name ??
        (battle.opponent_hero
          ? heroName(battle.opponent_hero, locale, 'playable')
          : '-')
    });

  const retryFailure = () => {
    if (!battle.video || !failure) return;
    if (failure.action === 'reveal') {
      void page.revealVideo(battle.battle_id, battle.video.video_id);
      return;
    }
    onRequestDelete(battle);
  };

  return (
    <>
      <tr>
        <td className={`font-semibold ${toneColorClass(battleResult.tone)}`}>
          {t(battleResult.key)}
        </td>
        <td className="font-medium" title={battle.opponent_hero ?? undefined}>
          {battle.opponent_hero ? (
            <HeroBadge
              name={heroName(battle.opponent_hero, locale, 'playable')}
              heroKey={battle.opponent_hero}
            />
          ) : (
            '-'
          )}
        </td>
        <td className="is-muted" title={battle.opponent_name ?? undefined}>
          {battle.opponent_name ?? '-'}
        </td>
        <td className="is-muted" title={battle.opponent_rank ?? undefined}>
          {battle.opponent_rank ? (
            <RankBadge rank={battle.opponent_rank} />
          ) : (
            '-'
          )}
        </td>
        <td className="is-num">
          {battle.opponent_rating === null ? '-' : battle.opponent_rating}
        </td>

        <td>
          {battle.video ? (
            <div className="flex items-center justify-end gap-2">
              <span className="text-bpp-text-3 bpp-tnum text-sm bpp-selectable">
                {formatDuration(battle.video.duration_ms, locale)} ·{' '}
                {formatBytes(battle.video.file_size_bytes, locale)}
              </span>
              <Button
                variant="ghost"
                size="icon-sm"
                disabled={videoAvailability.disabled}
                busy={videoAvailability.running}
                onClick={() => {
                  if (battle.video) {
                    void page.revealVideo(
                      battle.battle_id,
                      battle.video.video_id
                    );
                  }
                }}
                title={t('openVideoLocation')}
                aria-label={actionLabel(t('openVideoLocation'))}
                icon={<FolderOpen />}
              />
              <Button
                variant="ghost"
                size="icon-sm"
                disabled={deleteAvailability.disabled}
                busy={deleteAvailability.running}
                onClick={() => battle.video && onRequestDelete(battle)}
                title={t('deleteVideo')}
                aria-label={actionLabel(t('deleteVideo'))}
                icon={<Trash2 />}
              />
            </div>
          ) : (
            <span
              title={t('noVideo')}
              aria-label={t('noVideo')}
              className="flex justify-end text-bpp-text-3"
            >
              <FileQuestion size={14} />
            </span>
          )}
        </td>
      </tr>

      <tr>
        <td colSpan={6}>
          <BattleBoards battle={battle} />
        </td>
      </tr>
      {failure && (
        <tr>
          <td colSpan={6}>
            <RunDetailProblemBanner
              problem={failure.problem}
              onRetry={retryFailure}
            />
          </td>
        </tr>
      )}
    </>
  );
}

function BattleVideoActions({
  battle,
  page,
  onRequestDelete
}: {
  battle: HistoryBattleRow;
  page: ReturnType<typeof useRunDetailPage>;
  onRequestDelete: (battle: HistoryBattleRow) => void;
}) {
  const { locale, t } = useI18n();
  const state = page.battles[battle.battle_id];
  if (!state) return null;
  const {
    reveal: videoAvailability,
    delete: deleteAvailability,
    failure
  } = state;
  const actionLabel = (action: string) =>
    t('battleVideoActionLabel', {
      action,
      day: battle.day ?? '-',
      opponent:
        battle.opponent_name ??
        (battle.opponent_hero
          ? heroName(battle.opponent_hero, locale, 'playable')
          : '-')
    });
  const retryFailure = () => {
    if (!battle.video || !failure) return;
    if (failure.action === 'reveal') {
      void page.revealVideo(battle.battle_id, battle.video.video_id);
      return;
    }
    onRequestDelete(battle);
  };
  if (!battle.video && !failure) return null;
  return (
    <div className="flex flex-wrap items-center gap-2">
      {battle.video && (
        <>
          <span className="text-bpp-text-3 bpp-tnum text-sm bpp-selectable">
            {formatDuration(battle.video.duration_ms, locale)} ·{' '}
            {formatBytes(battle.video.file_size_bytes, locale)}
          </span>
          <Button
            variant="ghost"
            size="icon-sm"
            disabled={videoAvailability.disabled}
            busy={videoAvailability.running}
            onClick={() => {
              if (battle.video) {
                void page.revealVideo(battle.battle_id, battle.video.video_id);
              }
            }}
            title={t('openVideoLocation')}
            aria-label={actionLabel(t('openVideoLocation'))}
            icon={<FolderOpen />}
          />
          <Button
            variant="ghost"
            size="icon-sm"
            disabled={deleteAvailability.disabled}
            busy={deleteAvailability.running}
            onClick={() => battle.video && onRequestDelete(battle)}
            title={t('deleteVideo')}
            aria-label={actionLabel(t('deleteVideo'))}
            icon={<Trash2 />}
          />
        </>
      )}
      {failure && (
        <RunDetailProblemBanner
          problem={failure.problem}
          onRetry={retryFailure}
        />
      )}
    </div>
  );
}

function RunDetailProblemBanner({
  problem,
  onRetry
}: {
  problem: RunDetailProblem;
  onRetry?: () => void;
}) {
  const { t } = useI18n();
  return (
    <ProblemBanner
      message={presentRunDetailProblem(problem, t)}
      problem={problem}
      onRetry={onRetry}
      actions={
        problem.code === 'history_unavailable' ? (
          <Link to="/" className={buttonClassName({ size: 'sm' })}>
            {t('historyOpenInstall')}
          </Link>
        ) : undefined
      }
    />
  );
}
