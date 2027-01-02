import { useAnnouncements } from '../features/announcements/useAnnouncements';
import { ReleaseNotes } from '../features/announcements/ChangelogSection';
import { CloudDownload, Download, ExternalLink, RefreshCw } from 'lucide-react';
import { openUrl } from '@tauri-apps/plugin-opener';
import { hasTauriRuntime } from '../api/runtime';
import {
  Button,
  Dialog,
  DialogBody,
  DialogCard,
  DialogFooter,
  DialogHeader,
  SpinnerIcon
} from '@bazaarplusplus/ui';
import { useActiveModalDismissalPolicy } from '../components/ui/ModalCoordinator';
import { ConfirmNote } from '../components/ui/ConfirmDialog';
import { ProblemBanner } from '../components/ui/ProblemBanner';
import type { UpdaterController } from '../features/about/useUpdater';
import type { UpdaterUiContract } from '../features/about/updaterPresentation';
import { presentUpdaterProblem } from '../features/about/updaterProblems';
import { useI18n } from '../i18n/LocaleProvider';
import type { MessageKey } from '../i18n/messages';

type ShellUpdateModalProps = {
  updater: UpdaterController;
  presentation: NonNullable<UpdaterUiContract['modal']>;
};

function formatMegabytes(bytes: number): string {
  return (bytes / (1024 * 1024)).toFixed(1);
}

export function ShellUpdateModal({
  updater,
  presentation
}: ShellUpdateModalProps) {
  const { locale, t } = useI18n();
  const release = useAnnouncements()?.releases.find(
    (item) => item.version === updater.version
  );
  const dismissible = presentation.dismissalPolicy === 'dismissible';
  const modalDismissible = useActiveModalDismissalPolicy() !== 'blocked';
  const action = presentation.action;
  const actionHandler =
    action === 'install' || action === 'retry-install'
      ? updater.install
      : updater.restart;
  // Use the locale as the available signal for users who may need the Mainland Mirror.
  const mainlandDownloadUrl =
    presentation.offersMainlandMirror && locale === 'zh'
      ? updater.mainlandDownloadUrl
      : null;

  return (
    <Dialog
      dismissible={modalDismissible}
      onClose={updater.dismiss}
      labelledBy="update-modal-title"
      focusContainerOnOpen
    >
      <DialogCard>
        <DialogHeader
          titleId="update-modal-title"
          title={t(presentation.titleKey)}
          tone="accent"
          icon={
            updater.phase === 'downloading' ||
            updater.phase === 'installing' ||
            updater.phase === 'restarting' ? (
              <SpinnerIcon size={16} />
            ) : updater.phase === 'ready-to-restart' ||
              (updater.phase === 'failed' &&
                updater.problem.code === 'updater_restart_failed') ? (
              <RefreshCw size={16} />
            ) : (
              <Download size={16} />
            )
          }
        />

        <DialogBody>
          {updater.phase === 'available' && (
            <>
              <p className="text-bpp-text-1">
                {t('updateModalBody', { version: updater.version })}
              </p>
              {mainlandDownloadUrl && (
                <MainlandMirrorNote
                  url={mainlandDownloadUrl}
                  hintKey="updateMainlandDownloadHint"
                />
              )}
              {release ? (
                <div className="max-h-44 overflow-y-auto">
                  <ReleaseNotes release={release} />
                </div>
              ) : (
                updater.notes && (
                  <div className="flex flex-col gap-1.5">
                    <p className="text-bpp-text-3 text-sm font-semibold">
                      {t('updateNotesLabel')}
                    </p>
                    <p className="bpp-confirm-target max-h-44 overflow-y-auto whitespace-pre-wrap font-bpp-sans text-bpp-body leading-6 text-bpp-text-2">
                      {updater.notes}
                    </p>
                  </div>
                )
              )}
            </>
          )}

          {updater.phase === 'downloading' && (
            <>
              <UpdateDownloadProgress progress={updater.progress} />
              {mainlandDownloadUrl && (
                <MainlandMirrorNote
                  url={mainlandDownloadUrl}
                  hintKey="updateMainlandDownloadHint"
                />
              )}
            </>
          )}

          {updater.phase === 'installing' && (
            <p role="status" aria-live="polite">
              {t('updateInstallingBody', { version: updater.version })}
            </p>
          )}

          {updater.phase === 'ready-to-restart' && (
            <p>{t('updateReadyBody', { version: updater.version })}</p>
          )}

          {updater.phase === 'restarting' && (
            <p role="status" aria-live="polite">
              {t('updateRestarting')}
            </p>
          )}

          {updater.phase === 'failed' && (
            <>
              <ProblemBanner
                message={presentUpdaterProblem(updater.problem, t)}
                problem={updater.problem}
              />
              {mainlandDownloadUrl && (
                <MainlandMirrorNote
                  url={mainlandDownloadUrl}
                  hintKey="updateMainlandDownloadFailedHint"
                />
              )}
            </>
          )}
        </DialogBody>

        {dismissible && (
          <DialogFooter>
            <Button variant="ghost" onClick={updater.dismiss}>
              {t('updateModalLater')}
            </Button>
            {action && presentation.actionLabelKey && (
              <Button
                variant="primary"
                onClick={actionHandler}
                icon={action === 'install' ? <Download /> : <RefreshCw />}
              >
                {t(presentation.actionLabelKey)}
              </Button>
            )}
          </DialogFooter>
        )}
      </DialogCard>
    </Dialog>
  );
}

function MainlandMirrorNote({
  url,
  hintKey
}: {
  url: string;
  hintKey: MessageKey;
}) {
  const { t } = useI18n();
  const openMainlandDownload = (event: React.MouseEvent<HTMLAnchorElement>) => {
    if (!hasTauriRuntime()) return;
    event.preventDefault();
    void openUrl(url).catch((error: unknown) => {
      console.error('Failed to open the mainland installer download.', error);
    });
  };

  return (
    <ConfirmNote tone="neutral" icon={<CloudDownload size={16} />}>
      <p className="text-bpp-text-1">{t('updateMainlandDownloadTitle')}</p>
      <p>{t(hintKey)}</p>
      <a
        href={url}
        target="_blank"
        rel="noopener noreferrer"
        onClick={openMainlandDownload}
        className="bpp-dialog-link"
      >
        {t('updateMainlandDownload')}
        <ExternalLink size={14} aria-hidden="true" />
      </a>
    </ConfirmNote>
  );
}

export function UpdateDownloadProgress({
  progress
}: {
  progress: UpdaterController['progress'];
}) {
  const { t } = useI18n();
  const downloaded = progress?.downloaded ?? 0;
  const total = progress?.total ?? null;
  const percent =
    total && total > 0
      ? Math.min(100, Math.round((downloaded / total) * 100))
      : null;
  const accessibleValue =
    total === null ? undefined : Math.min(downloaded, total);
  const status =
    percent === null
      ? t('updateDownloadProgressUnknown', {
          downloaded: formatMegabytes(downloaded)
        })
      : t('updateDownloadProgressKnown', {
          downloaded: formatMegabytes(downloaded),
          total: formatMegabytes(total ?? 0),
          percent
        });

  return (
    <div>
      <div
        role="progressbar"
        aria-label={t('updateDownloadProgressLabel')}
        aria-valuemin={0}
        aria-valuemax={total ?? undefined}
        aria-valuenow={accessibleValue}
        aria-valuetext={status}
        className="h-1.5 w-full overflow-hidden rounded-full bg-bpp-hover"
      >
        <div
          className={`h-full rounded-full bg-bpp-accent transition-[width] duration-200 ${
            percent === null ? 'w-1/3 animate-pulse' : ''
          }`}
          style={percent === null ? undefined : { width: `${percent}%` }}
        />
      </div>
      <p
        role="status"
        aria-live="polite"
        className="m-0 mt-3 text-sm tabular-nums text-bpp-text-2"
      >
        {status}
      </p>
    </div>
  );
}
