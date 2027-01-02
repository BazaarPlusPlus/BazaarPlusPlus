import { Button, StatusBanner } from '@bazaarplusplus/ui';
import { openUrl } from '@tauri-apps/plugin-opener';
import { useI18n } from '../../i18n/LocaleProvider';
import { resolveText } from './announcements';
import { useAnnouncements } from './useAnnouncements';

export function AnnouncementNoticeBanner() {
  const { locale, t } = useI18n();
  const data = useAnnouncements();
  if (!data?.notices.length) return null;
  return (
    <div className="mb-4 flex flex-col gap-2">
      {data.notices.map(
        ({ id, title, body, severity, action, dismissible }) => (
          <StatusBanner
            key={id}
            tone={
              severity === 'urgent'
                ? 'error'
                : severity === 'warn'
                  ? 'warning'
                  : 'info'
            }
            role={severity === 'urgent' ? 'alert' : 'status'}
            message={
              <>
                <strong>{resolveText(title, locale)}</strong>
                <p className="m-0 whitespace-pre-line">
                  {resolveText(body, locale)}
                </p>
              </>
            }
            actions={
              action || dismissible ? (
                <>
                  {action && (
                    <Button
                      size="sm"
                      onClick={() =>
                        void openUrl(action.url).catch(() => undefined)
                      }
                    >
                      {resolveText(action.label, locale)}
                    </Button>
                  )}
                  {dismissible && (
                    <Button size="sm" onClick={() => data.dismiss(id)}>
                      {t('close')}
                    </Button>
                  )}
                </>
              ) : undefined
            }
          />
        )
      )}
    </div>
  );
}
