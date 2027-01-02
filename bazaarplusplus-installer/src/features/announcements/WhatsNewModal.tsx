import {
  Button,
  Dialog,
  DialogBody,
  DialogCard,
  DialogFooter,
  DialogHeader
} from '@bazaarplusplus/ui';
import { ModalSource } from '../../components/ui/ModalCoordinator';
import { useI18n } from '../../i18n/LocaleProvider';
import { ReleaseNotes } from './ChangelogSection';
import { useAnnouncements } from './useAnnouncements';

export function WhatsNewModal() {
  const { t } = useI18n();
  const data = useAnnouncements();
  if (!data?.whatsNew) return null;
  return (
    <ModalSource
      id="shell:whats-new"
      open
      priority="informational"
      dismissalPolicy="dismissible"
    >
      <Dialog
        onClose={data.close}
        labelledBy="whats-new-title"
        focusContainerOnOpen
      >
        <DialogCard>
          <DialogHeader
            titleId="whats-new-title"
            title={t('whatsNew', { version: data.whatsNew.version })}
          />
          <DialogBody>
            <ReleaseNotes release={data.whatsNew} />
          </DialogBody>
          <DialogFooter>
            <Button onClick={data.close}>{t('close')}</Button>
          </DialogFooter>
        </DialogCard>
      </Dialog>
    </ModalSource>
  );
}
