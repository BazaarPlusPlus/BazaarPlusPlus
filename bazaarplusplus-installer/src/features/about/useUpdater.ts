import { useCallback, useEffect, useRef, useState } from 'react';
import { listen } from '@tauri-apps/api/event';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
import {
  awaitMainWindowBootState,
  currentWindowGeneration
} from '../shared/windowActivity';
import {
  claimStartupCheck,
  createUpdaterMachine,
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

  useEffect(() => {
    if (!hasTauriRuntime()) return;
    let active = true;
    let unlisten: (() => void) | undefined;
    void awaitMainWindowBootState().then(async (boot) => {
      if (!active) return;
      if (boot?.updaterInProgress) {
        const version = boot.updaterInstallingVersion ?? '';
        machine.adoptNativeInstallInProgress(version);
        const stop = await listen<NativeUpdateProgressPayload>(
          UPDATER_PROGRESS_EVENT,
          ({ payload }) => {
            if (!active) return;
            if (payload.event.event === 'Completed') {
              machine.onNativeInstallCompleted(payload.event.data.version);
            } else if (payload.event.event === 'Failed') {
              machine.onNativeInstallFailed(
                payload.event.data.version,
                payload.event.data.diagnostic
              );
            }
          }
        );
        if (!active) {
          stop();
          return;
        }
        unlisten = stop;
        // Re-check once after subscribing in case the in-flight install finished
        // between boot-state read and event listener attachment.
        const latest = await commandClient
          .beginMainWindowDocument(currentWindowGeneration())
          .catch(() => null);
        if (active && latest && !latest.updaterInProgress) {
          if (latest.installedUpdateVersion) {
            machine.onNativeInstallCompleted(latest.installedUpdateVersion);
          } else {
            machine.onNativeInstallFailed(
              version,
              'Update installation ended before completion.'
            );
          }
        }
        return;
      }
      const skip =
        boot === null || boot.skipStartupUpdateCheck || boot.updaterInProgress;
      if (!claimStartupCheck(skip)) return;
      void machine.checkNow({ silent: true });
    });
    return () => {
      active = false;
      unlisten?.();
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
  const checkNow = useCallback(() => void machine.checkNow(), [machine]);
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
