import {
  Copy,
  ExternalLink,
  Minus,
  Play,
  Plus,
  RotateCw,
  Settings2
} from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import type { GameLocale } from '@bazaarplusplus/ui/game';
import { overlayV2Url } from '../overlay-v2/options';
import type { StreamOverlayDisplayMode } from '../types/backend';
import {
  Badge,
  Button,
  Field,
  FilterPill,
  Input,
  SegmentedControl
} from '@bazaarplusplus/ui';
import { PageShell } from '../components/ui/PageShell';
import { useToast, type ToastTone } from '../components/ui/Toast';
import { useStreamPage } from '../features/stream/useStreamPage';
import { presentStreamSnapshot } from '../features/stream/streamPresentation';
import {
  presentStreamProblem,
  type StreamProblem
} from '../features/stream/streamProblems';
import { useI18n } from '../i18n/LocaleProvider';
import type { MessageKey } from '../i18n/messages';

const displayModes: Array<{
  value: StreamOverlayDisplayMode;
  labelKey: MessageKey;
}> = [
  { value: 'current', labelKey: 'streamModeCurrent' },
  { value: 'hero', labelKey: 'streamModeHero' },
  { value: 'herohalf', labelKey: 'streamModeHeroHalf' }
];

export default function Stream() {
  const { t } = useI18n();
  const { snapshot, intents } = useStreamPage();
  const presentation = useMemo(
    () => presentStreamSnapshot(snapshot, t),
    [snapshot, t]
  );
  const status = snapshot.service.status;
  const cropSettings = snapshot.crop.settings;
  const statusTone = presentation.status.tone;

  useStreamProblemToast(
    snapshot.service.problem,
    'stream:service',
    'error',
    t('streamRestart'),
    intents.restart
  );
  useStreamProblemToast(
    snapshot.polling.problem,
    'stream:polling',
    'warning',
    t('streamRetryStatus'),
    intents.retryStatus
  );
  useStreamProblemToast(
    snapshot.oneOff.problems.open_overlay,
    'stream:open-overlay'
  );
  useStreamProblemToast(snapshot.oneOff.problems.copy, 'stream:copy');
  useStreamProblemToast(snapshot.window.problem, 'stream:window');
  useStreamProblemToast(
    snapshot.crop.problem,
    'stream:crop',
    'error',
    snapshot.crop.problem?.params.operation === 'load'
      ? t('streamRetryCrop')
      : undefined,
    snapshot.crop.problem?.params.operation === 'load'
      ? intents.reloadCropSettings
      : undefined
  );
  useStreamProblemToast(
    snapshot.oneOff.problems.open_settings,
    'stream:open-settings'
  );
  useStreamNoticeToast(presentation.notice);

  const statusBadge = (
    {
      loading: 'busy',
      running: 'ok',
      idle: 'neutral',
      degraded: 'bad',
      stale: 'warn'
    } as const
  )[statusTone];

  return (
    <PageShell
      title={t('streamTitle')}
      meta={<Badge tone={statusBadge}>{presentation.status.label}</Badge>}
      action={
        <>
          <Button
            size="sm"
            disabled={!snapshot.oneOff.canOpenOverlay}
            onClick={() => void intents.openOverlay()}
            icon={<ExternalLink />}
          >
            {t('streamOpenOverlay')}
          </Button>
          <Button
            variant="primary"
            size="sm"
            disabled={!snapshot.service.canRestart}
            busy={snapshot.service.operation === 'restart'}
            onClick={() => void intents.restart()}
            icon={status?.running ? <RotateCw /> : <Play />}
          >
            {status?.running ? t('streamRestart') : t('streamStart')}
          </Button>
        </>
      }
    >
      <p className="bpp-page-meta -mt-2 m-0">
        {presentation.status.detail}
        {status?.running && snapshot.polling.freshness === 'fresh'
          ? ` · ${presentation.dbLabel}`
          : ''}
      </p>

      <section className="bpp-panel bpp-panel-pad">
        <h3 className="bpp-panel-title">{t('streamObsUrlLabel')}</h3>
        <div className="bpp-field-row">
          <div
            id="stream-obs-url"
            className={`bpp-input is-readonly bpp-selectable flex-1 ${snapshot.oneOff.obsUrl ? 'bpp-mono' : ''}`}
            aria-label={t('streamObsUrlLabel')}
          >
            {snapshot.oneOff.obsUrl ?? t('streamObsPlaceholder')}
          </div>
          <Button
            disabled={!snapshot.oneOff.canCopyObsUrl}
            onClick={() => void intents.copyObsUrl()}
            icon={<Copy />}
          >
            {t('copy')}
          </Button>
        </div>
      </section>

      <section className="bpp-panel">
        <div className="bpp-row">
          <div className="bpp-row-copy">
            <span className="bpp-row-title">{t('streamWindowSection')}</span>
            <span className="bpp-row-description">
              {presentation.windowLabel}
            </span>
          </div>
          <div className="flex flex-none items-center gap-2">
            <Button
              size="sm"
              disabled={!snapshot.window.canMoveLessHistory}
              onClick={() => void intents.moveWindow(-1)}
              icon={<Minus />}
            >
              {t('streamLessHistory')}
            </Button>
            <Button
              size="sm"
              disabled={!snapshot.window.canMoveMoreHistory}
              onClick={() => void intents.moveWindow(1)}
              icon={<Plus />}
            >
              {t('streamMoreHistory')}
            </Button>
          </div>
        </div>
        <div className="bpp-kv">
          <InfoMetric
            mono
            label={t('streamInfoHost')}
            value={status?.host ?? '-'}
          />
          <InfoMetric
            mono
            label={t('streamInfoPort')}
            value={status?.port ? String(status.port) : '-'}
          />
          <InfoMetric label={t('streamInfoDb')} value={presentation.dbLabel} />
          <InfoMetric
            label={t('streamInfoWindow')}
            value={String(status?.active_window_offset ?? 0)}
          />
        </div>
      </section>

      <section className="bpp-panel bpp-panel-pad">
        <h3 className="bpp-panel-title">{t('streamOverlayConfig')}</h3>
        <Field label={t('streamDisplayModeLabel')}>
          <SegmentedControl
            className="self-start"
            label={t('streamDisplayModeLabel')}
            name="displayMode"
            value={cropSettings.display_mode}
            disabled={!snapshot.crop.canEdit}
            options={displayModes.map((mode) => ({
              value: mode.value,
              label: t(mode.labelKey)
            }))}
            onChange={(mode) => void intents.changeDisplayMode(mode)}
          />
        </Field>
        <Field label={t('streamCropCodeLabel')} htmlFor="stream-crop-code" row>
          <Input
            id="stream-crop-code"
            type="text"
            placeholder={t('streamCropCodePlaceholder')}
            value={snapshot.crop.code}
            disabled={!snapshot.crop.canEdit}
            onChange={(event) => intents.setCropCode(event.target.value)}
            className="bpp-mono min-w-[180px] flex-1"
          />
          <Button
            variant="primary"
            onClick={() => void intents.submitCropCode()}
            disabled={!snapshot.crop.canEdit}
          >
            {t('streamApplyCrop')}
          </Button>
          <Button
            onClick={() => void intents.resetCropCode()}
            disabled={!snapshot.crop.canEdit}
          >
            {t('streamResetCrop')}
          </Button>
          <Button
            variant="ghost"
            disabled={!snapshot.oneOff.canOpenSettings}
            onClick={() => void intents.openSettings()}
            icon={<Settings2 />}
          >
            {t('streamOpenSettings')}
          </Button>
        </Field>
      </section>
      <OverlayV2Panel
        crop={snapshot.crop}
        oneOff={snapshot.oneOff}
        intents={intents}
      />
    </PageShell>
  );
}

function OverlayV2Panel({
  crop,
  oneOff,
  intents
}: {
  crop: ReturnType<typeof useStreamPage>['snapshot']['crop'];
  oneOff: ReturnType<typeof useStreamPage>['snapshot']['oneOff'];
  intents: ReturnType<typeof useStreamPage>['intents'];
}) {
  const { t, locale } = useI18n();
  const [lang, setLang] = useState<GameLocale>(locale);
  const v2 = crop.settings.v2;
  const showStash = v2?.show_stash ?? true;
  const showDays = v2?.show_days ?? true;
  const showHistory = v2?.show_history ?? true;
  const urlOptions = { lang };
  const url = oneOff.obsUrl && overlayV2Url(oneOff.obsUrl, urlOptions);
  return (
    <section className="bpp-panel bpp-panel-pad" aria-labelledby="stream-v2">
      <h3 className="bpp-panel-title" id="stream-v2">
        {t('streamV2Title')}
      </h3>
      <Field label={t('streamV2Modules')}>
        <div className="flex flex-wrap gap-2">
          <FilterPill
            pressed={showStash}
            disabled={!crop.canEdit}
            onClick={() =>
              void intents.updateV2Settings({ show_stash: !showStash })
            }
          >
            {t('streamV2ModuleStash')}
          </FilterPill>
          <FilterPill
            pressed={showDays}
            disabled={!crop.canEdit}
            onClick={() =>
              void intents.updateV2Settings({ show_days: !showDays })
            }
          >
            {t('streamV2ModuleDays')}
          </FilterPill>
          <FilterPill
            pressed={showHistory}
            disabled={!crop.canEdit}
            onClick={() =>
              void intents.updateV2Settings({ show_history: !showHistory })
            }
          >
            {t('streamV2ModuleHistory')}
          </FilterPill>
        </div>
      </Field>
      <Field label={t('streamV2Language')}>
        <SegmentedControl<GameLocale>
          className="self-start"
          label={t('streamV2Language')}
          name="lang"
          value={lang}
          options={[
            { value: 'zh', label: '中文' },
            { value: 'en', label: 'English' }
          ]}
          onChange={setLang}
        />
      </Field>
      <div className="bpp-field-row">
        <Input
          readOnly
          aria-label="Overlay v2 OBS URL"
          className="bpp-mono min-w-0 flex-1"
          value={url ?? ''}
          placeholder={t('streamObsPlaceholder')}
        />
        <Button
          disabled={!oneOff.canCopyObsUrl}
          onClick={() => void intents.copyObsUrl(urlOptions)}
          icon={<Copy />}
        >
          {t('streamV2Copy')}
        </Button>
        <Button
          disabled={!oneOff.canOpenOverlay}
          onClick={() => void intents.openOverlay(urlOptions)}
          icon={<ExternalLink />}
        >
          {t('streamV2Open')}
        </Button>
      </div>
    </section>
  );
}

function useStreamProblemToast(
  problem: StreamProblem | null,
  id: string,
  tone: Extract<ToastTone, 'error' | 'warning'> = 'error',
  actionLabel?: string,
  onAction?: () => void
) {
  const { t } = useI18n();
  const { dismissToast, showToast } = useToast();

  useEffect(() => {
    if (!problem) {
      dismissToast(id);
      return;
    }
    showToast({
      id,
      tone,
      message: presentStreamProblem(problem, t),
      action:
        actionLabel && onAction
          ? { label: actionLabel, onClick: onAction }
          : undefined
    });
  }, [actionLabel, dismissToast, id, onAction, problem, showToast, t, tone]);
}

function useStreamNoticeToast(notice: string | null) {
  const { dismissToast, showToast } = useToast();

  useEffect(() => {
    if (!notice) {
      dismissToast('stream:notice');
      return;
    }
    showToast({ id: 'stream:notice', tone: 'success', message: notice });
  }, [dismissToast, notice, showToast]);
}

function InfoMetric({
  label,
  value,
  mono = false
}: {
  label: string;
  value: string;
  mono?: boolean;
}) {
  return (
    <>
      <span className="bpp-kv-key">{label}</span>
      <span
        className={`bpp-kv-value bpp-selectable ${mono ? 'bpp-mono' : 'bpp-tnum'}`}
        title={value}
      >
        {value}
      </span>
      <span />
    </>
  );
}
