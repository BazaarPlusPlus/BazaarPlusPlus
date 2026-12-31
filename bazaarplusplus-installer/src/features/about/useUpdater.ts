import { useCallback, useEffect, useRef, useState } from 'react';
import { listen } from '@tauri-apps/api/event';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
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

export function useUpdaterState(): UpdaterController {
  const [snapshot, setSnapshot] = useState(initialUpdaterSnapshot);
  const machineRef = useRef<UpdaterMachine | null>(null);
  machineRef.current ??= createUpdaterMachine(tauriUpdaterImpl, setSnapshot);
  const machine = machineRef.current;
  const bootReadyRef = useRef(!hasTauriRuntime());
  const queuedManualCheckRef = useRef(false);

  useEffect(() => {
    if (!hasTauriRuntime()) {
      bootReadyRef.current = true;
      return;
    }
    let active = true;
    let stopFollowing: (() => void) | undefined;
    bootReadyRef.current = false;

    void awaitMainWindowBootState().then((boot) => {
      if (!active) return;
      bootReadyRef.current = true;
      const queuedManualCheck = queuedManualCheckRef.current;
      queuedManualCheckRef.current = false;

      if (boot?.updaterInstall.kind === 'running') {
        stopFollowing = followNativeUpdateInstall({
          machine,
          targetInstallId: boot.updaterInstall.installId,
          targetVersion: boot.updaterInstall.version,
          listenProgress: (handler) =>
            listen<NativeUpdateProgressPayload>(
              UPDATER_PROGRESS_EVENT,
              ({ payload }) => handler(payload)
            ),
          getStatus: () => commandClient.getUpdaterInstallStatus()
        });
        return;
      }
      if (boot?.updaterInstall.kind === 'succeeded') {
        machine.adoptNativeInstallSucceeded(
          boot.updaterInstall.installId,
          boot.updaterInstall.version
        );
        return;
      }
      if (boot?.updaterInstall.kind === 'failed') {
        machine.adoptNativeInstallFailed(
          boot.updaterInstall.installId,
          boot.updaterInstall.version,
          boot.updaterInstall.diagnostic
        );
        return;
      }
      if (queuedManualCheck) {
        void machine.checkNow();
        return;
      }
      const skip = boot === null || boot.skipStartupUpdateCheck;
      if (!claimStartupCheck(skip)) return;
      void machine.checkNow({ silent: true });
    });
    return () => {
      active = false;
      stopFollowing?.();
    };
  }, [machine]);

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
    if (!bootReadyRef.current) {
      queuedManualCheckRef.current = true;
      return;
    }
    void machine.checkNow();
  }, [machine]);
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
