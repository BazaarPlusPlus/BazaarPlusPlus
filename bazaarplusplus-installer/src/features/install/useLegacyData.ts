import { useEffect, useMemo, useSyncExternalStore } from 'react';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
import type { InstallState } from '../../types/backend';
import { acquireMainWindowKeepMountedLease } from '../shared/windowActivity';
import { createLegacyDataWorkflow } from './legacyDataWorkflow';

export function useLegacyData(installState: InstallState | null) {
  const workflow = useMemo(
    () =>
      createLegacyDataWorkflow({
        commands: commandClient,
        acquireKeepMounted: hasTauriRuntime()
          ? acquireMainWindowKeepMountedLease
          : undefined
      }),
    []
  );
  const snapshot = useSyncExternalStore(
    workflow.subscribe,
    workflow.getSnapshot,
    workflow.getSnapshot
  );

  useEffect(() => {
    if (!installState) return;
    void workflow.load(installState.selected_game_path);
  }, [workflow, installState]);

  return { snapshot, workflow };
}
