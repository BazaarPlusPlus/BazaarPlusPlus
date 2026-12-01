import { FolderClock } from 'lucide-react';
import { Button, StatusBanner } from '@bazaarplusplus/ui';
import { useI18n } from '../../i18n/LocaleProvider';
import { formatBytes } from '../history/format';
import { InstallProblemBanner } from './InstallProblemBanner';
import type {
  LegacyDataSnapshot,
  LegacyDataWorkflow
} from './legacyDataWorkflow';

/** History's reinstall link targets this anchor. */
export const LEGACY_DATA_SECTION_ID = 'legacy-data';

export function LegacyDataPanel({
  snapshot,
  workflow,
  modInstalled,
  gamePath
}: {
  snapshot: LegacyDataSnapshot;
  workflow: LegacyDataWorkflow;
  modInstalled: boolean;
  gamePath: string | null;
}) {
  const { t, locale } = useI18n();
  const load = snapshot.load;

  if (load.phase === 'failed') {
    return (
      <InstallProblemBanner
        problem={load.problem}
        onRetry={() => void workflow.load(gamePath)}
      />
    );
  }
  const data = load.phase === 'idle' ? null : load.data;
  if (!data?.game_path) return null;

  const reinstallRequired =
    modInstalled && data.installed_mod_data_root === 'reinstall_required';
  if (data.roots.length === 0 && !reinstallRequired) return null;

  const deleting =
    snapshot.confirmation?.phase === 'running'
      ? snapshot.confirmation.target.name
      : null;

  return (
    <section
      id={LEGACY_DATA_SECTION_ID}
      className="bpp-panel"
      aria-labelledby="legacy-data-heading"
    >
      <div className="bpp-row">
        <FolderClock size={16} aria-hidden="true" />
        <span className="bpp-row-copy">
          <span id="legacy-data-heading" className="bpp-row-title">
            {t('legacyDataHeading')}
          </span>
          <span className="bpp-row-description">{t('legacyDataHint')}</span>
        </span>
      </div>
      {reinstallRequired && (
        <div className="px-4 py-3">
          <StatusBanner
            tone="warning"
            message={t('legacyModReinstallRequired')}
          />
        </div>
      )}
      {data.roots.map((root) => (
        <div className="bpp-row" key={root.name}>
          <div className="bpp-row-copy">
            <span className="bpp-row-title font-bpp-mono">{root.name}</span>
            <span className="bpp-row-description">
              {t('legacyRootSize', {
                size: formatBytes(root.size_bytes, locale),
                files: root.file_count
              })}
            </span>
            {root.hard_linked_file_count > 0 && (
              <span className="bpp-row-description">
                {t('legacyRootHardLinked', {
                  count: root.hard_linked_file_count
                })}
              </span>
            )}
            {root.unreadable_entry_count > 0 && (
              <span className="bpp-row-description">
                {t('legacyRootUnreadable', {
                  count: root.unreadable_entry_count
                })}
              </span>
            )}
          </div>
          <Button
            variant="danger"
            size="sm"
            disabled={snapshot.confirmation !== null}
            busy={deleting === root.name}
            onClick={() => workflow.requestDelete(root.name)}
            aria-label={t('legacyDeleteAction', { name: root.name })}
          >
            {t('actionDelete')}
          </Button>
        </div>
      ))}
    </section>
  );
}
