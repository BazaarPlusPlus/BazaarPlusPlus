import { useCallback, useEffect, useRef, useState } from 'react';
import { listen } from '@tauri-apps/api/event';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
import type { MainWindowBootState } from '../../types/generated/commands';
import { awaitMainWindowBootState } from '../shared/windowActivity';
import {
  claimStartupCheck,
  createUpdaterMachine,
  followNativeUpdateInstall,
  initialUpdaterSnapshot,
  tauriUpdaterImpl,
  UPDATER_PROGRESS_EVENT,
  type NativeUpdateProgressPayload,
  type UpdaterMachine,
  type UpdaterSnapshot
} from './updater';

export type UpdaterController = UpdaterSnapshot & {
  checkNow: () => void;
  install: () => void;
  restart: () => void;
  dismiss: () => void;
};

type BootInitOutcome =
  | { status: 'ready'; boot: MainWindowBootState | null }
  | { status: 'adopted' }
  | { status: 'unavailable' };

export function useUpdaterState(): UpdaterController {
  const [snapshot, setSnapshot] = useState(initialUpdaterSnapshot);
  const machineRef = useRef<UpdaterMachine | null>(null);
  machineRef.current ??= createUpdaterMachine(tauriUpdaterImpl, setSnapshot);
  const machine = machineRef.current;
  const bootOutcomeRef = useRef<BootInitOutcome | null>(
    hasTauriRuntime() ? null : { status: 'ready', boot: null }
  );
  const runningInstallRef = useRef<{
    installId: number;
    version: string;
  } | null>(null);
  const mountedRef = useRef(true);
  const manualCheckPendingRef = useRef(false);
  const initPromiseRef = useRef<Promise<BootInitOutcome> | null>(null);
  const stopFollowingRef = useRef<(() => void) | undefined>(undefined);

  const startFollowing = useCallback(
    (installId: number, version: string) => {
      runningInstallRef.current = { installId, version };
      stopFollowingRef.current?.();
      stopFollowingRef.current = followNativeUpdateInstall({
        machine,
        targetInstallId: installId,
        targetVersion: version,
        listenProgress: (handler) =>
          listen<NativeUpdateProgressPayload>(
            UPDATER_PROGRESS_EVENT,
            ({ payload }) => handler(payload)
          ),
        getStatus: () => commandClient.getUpdaterInstallStatus()
      });
    },
    [machine]
  );

  const ensureBootInitialized = useCallback((): Promise<BootInitOutcome> => {
    if (!hasTauriRuntime()) {
      const ready: BootInitOutcome = { status: 'ready', boot: null };
      bootOutcomeRef.current = ready;
      return Promise.resolve(ready);
    }
    if (bootOutcomeRef.current) {
      const running = runningInstallRef.current;
      if (
        running &&
        !stopFollowingRef.current &&
        machine.getSnapshot().phase === 'installing'
      ) {
        startFollowing(running.installId, running.version);
      }
      return Promise.resolve(bootOutcomeRef.current);
    }
    initPromiseRef.current ??= awaitMainWindowBootState()
      .then((boot): BootInitOutcome => {
        if (!mountedRef.current || !boot) {
          return { status: 'unavailable' };
        }
        if (boot.updaterInstall.kind === 'running') {
          startFollowing(
            boot.updaterInstall.installId,
            boot.updaterInstall.version
          );
          const adopted: BootInitOutcome = { status: 'adopted' };
          bootOutcomeRef.current = adopted;
          return adopted;
        }
        if (boot.updaterInstall.kind === 'succeeded') {
          machine.adoptNativeInstallSucceeded(
            boot.updaterInstall.installId,
            boot.updaterInstall.version
          );
          const adopted: BootInitOutcome = { status: 'adopted' };
          bootOutcomeRef.current = adopted;
          return adopted;
        }
        if (boot.updaterInstall.kind === 'failed') {
          machine.adoptNativeInstallFailed(
            boot.updaterInstall.installId,
            boot.updaterInstall.version,
            boot.updaterInstall.diagnostic
          );
          const adopted: BootInitOutcome = { status: 'adopted' };
          bootOutcomeRef.current = adopted;
          return adopted;
        }
        const ready: BootInitOutcome = { status: 'ready', boot };
        bootOutcomeRef.current = ready;
        return ready;
      })
      .finally(() => {
        initPromiseRef.current = null;
      });
    return initPromiseRef.current;
  }, [machine, startFollowing]);

  useEffect(() => {
    mountedRef.current = true;
    let effectActive = true;
    if (!hasTauriRuntime()) {
      bootOutcomeRef.current = { status: 'ready', boot: null };
      return;
    }

    void ensureBootInitialized().then((outcome) => {
      if (!effectActive || outcome.status !== 'ready' || !outcome.boot) return;
      if (manualCheckPendingRef.current) return;
      if (!claimStartupCheck(outcome.boot.skipStartupUpdateCheck)) return;
      void machine.checkNow({ silent: true });
    });
    return () => {
      effectActive = false;
      mountedRef.current = false;
      stopFollowingRef.current?.();
      stopFollowingRef.current = undefined;
    };
  }, [ensureBootInitialized, machine]);

  const { phase } = snapshot;
  useEffect(() => {
    const isHeaderResult = phase === 'current' || phase === 'preview';
    if (!isHeaderResult) return;
    const timer = window.setTimeout(() => machine.dismiss(), 3000);
    return () => window.clearTimeout(timer);
  }, [phase, machine]);

  // Stable identities: GlobalShell's updater toast effect depends on `checkNow`,
  // so a fresh arrow per render would reschedule the effect on every render.
  const checkNow = useCallback(() => {
    if (bootOutcomeRef.current) {
      void machine.checkNow();
      return;
    }
    if (manualCheckPendingRef.current) return;
    const current = machine.getSnapshot();
    if (
      current.phase === 'failed' &&
      current.problem.code === 'updater_check_failed'
    ) {
      machine.dismiss();
    }
    manualCheckPendingRef.current = true;
    void ensureBootInitialized().then((outcome) => {
      manualCheckPendingRef.current = false;
      if (!mountedRef.current) return;
      if (outcome.status === 'ready') {
        claimStartupCheck(true);
        void machine.checkNow();
      } else if (outcome.status === 'unavailable') {
        machine.failCheck(new Error('Main window boot state is unavailable.'));
      }
    });
  }, [ensureBootInitialized, machine]);
  const install = useCallback(() => void machine.install(), [machine]);
  const restart = useCallback(() => void machine.restart(), [machine]);

  return {
    ...snapshot,
    checkNow,
    install,
    restart,
    dismiss: machine.dismiss
  };
}
