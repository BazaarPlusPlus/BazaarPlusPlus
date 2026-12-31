import { useEffect, useMemo, useSyncExternalStore } from 'react';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
import { acquireMainWindowKeepMountedLease } from '../shared/windowActivity';
import { createInstallWorkflow } from './installWorkflow';

export function useInstallPage() {
  const workflow = useMemo(
    () =>
      createInstallWorkflow({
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
    void workflow.start();
    return () => workflow.dispose();
  }, [workflow]);

  return { snapshot, intents: workflow.intents };
}
