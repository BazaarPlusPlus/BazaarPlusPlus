import type { DownloadEvent } from '@tauri-apps/plugin-updater';
import { afterEach, describe, expect, it, vi } from 'vite-plus/test';
import {
  createUpdaterMachine,
  followNativeUpdateInstall,
  initialUpdaterSnapshot,
  PROGRESS_PUBLISH_INTERVAL_MS,
  type NativeUpdateProgressPayload,
  type UpdateHandle,
  type UpdaterImpl
} from './updater';
import type { UpdaterInstallSnapshot } from '../../types/generated/commands';

const mirrors = {
  'windows-x86_64': 'https://mirror.example/win',
  'darwin-aarch64': 'https://mirror.example/mac'
};

function rawManifest(
  version: string,
  urls: Partial<Record<keyof typeof mirrors, unknown>> = mirrors
): Record<string, unknown> {
  return {
    version,
    downloads: Object.fromEntries(
      Object.entries(urls).map(([platform, mainlandUrl]) => [
        platform,
        {
          url: `https://bppinstaller.example/${version}/${platform}/installer/x`,
          mainlandUrl
        }
      ])
    )
  };
}

function fakeUpdate(overrides: Partial<UpdateHandle> = {}): UpdateHandle {
  const version = overrides.version ?? '9.9.9';
  return {
    version,
    body: 'release notes',
    rawJson: rawManifest(version),
    downloadAndInstall: async () => undefined,
    close: async () => undefined,
    ...overrides
  };
}

function fakeImpl(overrides: Partial<UpdaterImpl> = {}): UpdaterImpl {
  return {
    check: async () => null,
    relaunch: async () => undefined,
    hasRuntime: () => true,
    isWindows: () => false,
    now: () => 0,
    ...overrides
  };
}

function harness(impl: UpdaterImpl) {
  const phases: string[] = [];
  const machine = createUpdaterMachine(impl, (snapshot) => {
    phases.push(snapshot.phase);
  });
  return { machine, phases, snapshot: () => machine.getSnapshot() };
}

function drivableDownload() {
  let emit: ((event: DownloadEvent) => void) | undefined;
  let finish: (() => void) | undefined;
  let fail: ((error: unknown) => void) | undefined;
  const downloadAndInstall: UpdateHandle['downloadAndInstall'] = (onEvent) => {
    emit = onEvent;
    return new Promise<void>((resolve, reject) => {
      finish = resolve;
      fail = reject;
    });
  };
  return {
    downloadAndInstall,
    emit: (event: DownloadEvent) => emit?.(event),
    finish: () => finish?.(),
    fail: (error: unknown) => fail?.(error)
  };
}

describe('createUpdaterMachine checkNow', () => {
  it('publishes one consistent available snapshot with version and notes', async () => {
    const update = fakeUpdate({ version: '5.0.0', body: 'fixes' });
    const { machine, snapshot } = harness(
      fakeImpl({ check: async () => update })
    );

    await machine.checkNow();

    expect(snapshot()).toEqual({
      phase: 'available',
      version: '5.0.0',
      notes: 'fixes',
      mainlandDownloadUrl: 'https://mirror.example/mac',
      progress: null,
      problem: null
    });
  });

  it('takes the mainland mirror of the host platform from the fetched manifest', async () => {
    const windows = harness(
      fakeImpl({ check: async () => fakeUpdate(), isWindows: () => true })
    );
    await windows.machine.checkNow();
    expect(windows.snapshot().mainlandDownloadUrl).toBe(
      'https://mirror.example/win'
    );

    const mac = harness(fakeImpl({ check: async () => fakeUpdate() }));
    await mac.machine.checkNow();
    expect(mac.snapshot().mainlandDownloadUrl).toBe(
      'https://mirror.example/mac'
    );
  });

  it('stays available without a mirror when the manifest publishes none or an unsafe one', async () => {
    for (const rawJson of [
      { version: '9.9.9' },
      rawManifest('9.9.9', {}),
      rawManifest('9.9.9', { 'darwin-aarch64': 'http://mirror.example/mac' })
    ]) {
      const { machine, snapshot } = harness(
        fakeImpl({ check: async () => fakeUpdate({ rawJson }) })
      );
      await machine.checkNow();
      expect(snapshot().phase).toBe('available');
      expect(snapshot().mainlandDownloadUrl).toBeNull();
    }
  });

  it('reports checking then current when no update is available', async () => {
    const { machine, phases, snapshot } = harness(fakeImpl());

    await machine.checkNow();

    expect(phases).toEqual(['checking', 'current']);
    expect(snapshot().problem).toBeNull();
  });

  it('short-circuits to preview outside the Tauri runtime', async () => {
    let checked = false;
    const { machine, snapshot } = harness(
      fakeImpl({
        hasRuntime: () => false,
        check: async () => {
          checked = true;
          return null;
        }
      })
    );

    await machine.checkNow();

    expect(snapshot().phase).toBe('preview');
    expect(checked).toBe(false);
  });

  it('classifies manual check failures without exposing diagnostics as state copy', async () => {
    const { machine, snapshot } = harness(
      fakeImpl({
        check: async () => {
          throw new Error('endpoint unreachable');
        }
      })
    );

    await machine.checkNow();

    expect(snapshot().phase).toBe('failed');
    expect(snapshot().problem).toMatchObject({
      code: 'updater_check_failed',
      params: { operation: 'check' },
      diagnostic: 'endpoint unreachable'
    });
  });

  it('keeps silent startup checks quiet unless an update is available', async () => {
    const failing = harness(
      fakeImpl({
        check: async () => {
          throw new Error('offline');
        }
      })
    );
    await failing.machine.checkNow({ silent: true });
    expect(failing.snapshot()).toEqual(initialUpdaterSnapshot);
    expect(failing.phases).toEqual([]);

    const available = harness(fakeImpl({ check: async () => fakeUpdate() }));
    await available.machine.checkNow({ silent: true });
    expect(available.snapshot().phase).toBe('available');
  });
});

describe('createUpdaterMachine install', () => {
  it('walks downloading → installing → ready-to-restart and accumulates progress', async () => {
    const download = drivableDownload();
    let clock = 0;
    const { machine, phases, snapshot } = harness(
      fakeImpl({
        check: async () =>
          fakeUpdate({ downloadAndInstall: download.downloadAndInstall }),
        now: () => clock
      })
    );
    await machine.checkNow();

    const installed = machine.install();
    expect(snapshot().phase).toBe('downloading');

    download.emit({ event: 'Started', data: { contentLength: 100 } });
    expect(snapshot().progress).toEqual({ downloaded: 0, total: 100 });
    download.emit({ event: 'Progress', data: { chunkLength: 30 } });
    clock += PROGRESS_PUBLISH_INTERVAL_MS;
    download.emit({ event: 'Progress', data: { chunkLength: 45 } });
    expect(snapshot().progress).toEqual({ downloaded: 75, total: 100 });

    download.emit({ event: 'Finished' });
    expect(snapshot().phase).toBe('installing');

    download.finish();
    await installed;
    expect(snapshot().phase).toBe('ready-to-restart');
    expect(snapshot().version).toBe('9.9.9');
    expect(phases).toEqual(
      expect.arrayContaining(['downloading', 'installing', 'ready-to-restart'])
    );
  });

  it('publishes chunk progress at most once per interval', async () => {
    const download = drivableDownload();
    let clock = 0;
    const published: (number | undefined)[] = [];
    const machine = createUpdaterMachine(
      fakeImpl({
        check: async () =>
          fakeUpdate({ downloadAndInstall: download.downloadAndInstall }),
        now: () => clock
      }),
      (snapshot) => {
        if (snapshot.phase === 'downloading') {
          published.push(snapshot.progress?.downloaded);
        }
      }
    );
    await machine.checkNow();
    const installed = machine.install();
    published.length = 0;

    // 50 MiB in 16 KiB chunks arriving every 2 ms: 3200 chunks over 6.4 s.
    const chunk = 16 * 1024;
    const chunks = (50 * 1024 * 1024) / chunk;
    download.emit({
      event: 'Started',
      data: { contentLength: chunks * chunk }
    });
    for (let index = 0; index < chunks; index += 1) {
      clock += 2;
      download.emit({ event: 'Progress', data: { chunkLength: chunk } });
    }

    expect(published.length).toBe(
      1 + Math.ceil((chunks * 2) / PROGRESS_PUBLISH_INTERVAL_MS)
    );
    expect(published.slice(0, 3)).toEqual([0, chunk, 51 * chunk]);
    expect(machine.getSnapshot().progress?.total).toBe(chunks * chunk);

    download.emit({ event: 'Finished' });
    expect(machine.getSnapshot().phase).toBe('installing');
    download.finish();
    await installed;
  });

  it('keeps an indeterminate total when Started has no contentLength', async () => {
    const download = drivableDownload();
    const { machine, snapshot } = harness(
      fakeImpl({
        check: async () =>
          fakeUpdate({ downloadAndInstall: download.downloadAndInstall })
      })
    );
    await machine.checkNow();

    const installed = machine.install();
    download.emit({ event: 'Started', data: {} });
    download.emit({ event: 'Progress', data: { chunkLength: 10 } });
    expect(snapshot().progress).toEqual({ downloaded: 10, total: null });

    download.emit({ event: 'Finished' });
    download.finish();
    await installed;
  });

  it('classifies a failure before Finished as download failure and retries with a fresh handle', async () => {
    let checks = 0;
    const brokenDownload = drivableDownload();
    const broken = fakeUpdate({
      downloadAndInstall: brokenDownload.downloadAndInstall
    });
    let healthyInstalls = 0;
    const healthy = fakeUpdate({
      downloadAndInstall: async () => {
        healthyInstalls += 1;
      }
    });
    const { machine, snapshot } = harness(
      fakeImpl({
        check: async () => {
          checks += 1;
          return checks === 1 ? broken : healthy;
        }
      })
    );

    await machine.checkNow();
    const failed = machine.install();
    brokenDownload.fail(new Error('signature mismatch'));
    await failed;

    expect(snapshot().phase).toBe('failed');
    expect(snapshot().mainlandDownloadUrl).toBe('https://mirror.example/mac');
    expect(snapshot().problem).toMatchObject({
      code: 'updater_download_failed',
      params: { operation: 'download', version: '9.9.9' },
      diagnostic: 'signature mismatch'
    });

    await machine.install();
    expect(checks).toBe(2);
    expect(healthyInstalls).toBe(1);
    expect(snapshot().phase).toBe('ready-to-restart');
  });

  it('classifies a failure after Finished as install failure', async () => {
    const download = drivableDownload();
    const { machine, snapshot } = harness(
      fakeImpl({
        check: async () =>
          fakeUpdate({ downloadAndInstall: download.downloadAndInstall })
      })
    );
    await machine.checkNow();

    const failed = machine.install();
    download.emit({ event: 'Finished' });
    download.fail(new Error('installer rejected package'));
    await failed;

    expect(snapshot().phase).toBe('failed');
    expect(snapshot().problem).toMatchObject({
      code: 'updater_install_failed',
      params: { operation: 'install', version: '9.9.9' },
      diagnostic: 'installer rejected package'
    });
  });

  it('falls back to current when retrying after the update disappeared', async () => {
    let checks = 0;
    const download = drivableDownload();
    const { machine, snapshot } = harness(
      fakeImpl({
        check: async () => {
          checks += 1;
          return checks === 1
            ? fakeUpdate({ downloadAndInstall: download.downloadAndInstall })
            : null;
        }
      })
    );
    await machine.checkNow();
    const failed = machine.install();
    download.fail(new Error('boom'));
    await failed;

    await machine.install();
    expect(snapshot().phase).toBe('current');
  });
});

describe('createUpdaterMachine restart, dismissal, and guards', () => {
  it('publishes restarting before relaunch and retains the installed result on failure', async () => {
    let attempts = 0;
    const { machine, phases, snapshot } = harness(
      fakeImpl({
        check: async () => fakeUpdate({ version: '5.1.0' }),
        relaunch: async () => {
          attempts += 1;
          if (attempts === 1) throw new Error('spawn failed');
        }
      })
    );
    await machine.checkNow();
    await machine.install();
    expect(snapshot().phase).toBe('ready-to-restart');

    await machine.restart();
    expect(phases).toContain('restarting');
    expect(snapshot().phase).toBe('failed');
    expect(snapshot().version).toBe('5.1.0');
    expect(snapshot().problem).toMatchObject({
      code: 'updater_restart_failed',
      params: { operation: 'restart', version: '5.1.0' },
      diagnostic: 'spawn failed'
    });

    await machine.restart();
    expect(attempts).toBe(2);
    expect(snapshot().phase).toBe('restarting');
  });

  it('blocks check, duplicate install, and dismissal during native work', async () => {
    let checks = 0;
    const download = drivableDownload();
    const { machine, snapshot } = harness(
      fakeImpl({
        check: async () => {
          checks += 1;
          return fakeUpdate({
            downloadAndInstall: download.downloadAndInstall
          });
        }
      })
    );
    await machine.checkNow();

    const installed = machine.install();
    await machine.checkNow();
    await machine.install();
    machine.dismiss();

    expect(checks).toBe(1);
    expect(snapshot().phase).toBe('downloading');

    download.emit({ event: 'Finished' });
    download.finish();
    await installed;
  });

  it('dismisses available and failed phases back to a clean idle snapshot', async () => {
    const available = harness(fakeImpl({ check: async () => fakeUpdate() }));
    await available.machine.checkNow();
    available.machine.dismiss();
    expect(available.snapshot()).toEqual(initialUpdaterSnapshot);

    const failed = harness(
      fakeImpl({
        check: async () => {
          throw new Error('offline');
        }
      })
    );
    await failed.machine.checkNow();
    failed.machine.dismiss();
    expect(failed.snapshot()).toEqual(initialUpdaterSnapshot);
  });
  it('guards install and restart with a keep-mounted lease held until dismiss or current', async () => {
    const release = vi.fn();
    let downloadCalled = false;
    const acquireKeepMounted = vi
      .fn<() => Promise<(() => void) | null>>()
      .mockResolvedValueOnce(null)
      .mockResolvedValueOnce(release);
    const relaunch = vi.fn().mockRejectedValueOnce(new Error('spawn failed'));
    const { machine, snapshot } = harness(
      fakeImpl({
        check: async () =>
          fakeUpdate({
            downloadAndInstall: async () => {
              downloadCalled = true;
            }
          }),
        relaunch,
        acquireKeepMounted
      })
    );

    await machine.checkNow();
    // Rejected lease (window closing) aborts install before downloadAndInstall runs.
    await machine.install();
    expect(downloadCalled).toBe(false);
    expect(snapshot().phase).toBe('available');

    // Granted lease stays held through ready-to-restart and updater_restart_failed.
    await machine.install();
    expect(downloadCalled).toBe(true);
    expect(snapshot().phase).toBe('ready-to-restart');
    expect(release).not.toHaveBeenCalled();

    await machine.restart();
    expect(snapshot().phase).toBe('failed');
    expect(snapshot().problem?.code).toBe('updater_restart_failed');
    expect(release).not.toHaveBeenCalled();

    machine.dismiss();
    expect(release).toHaveBeenCalledOnce();
  });

  it('marks startup update check settled only when silent check finishes current/preview or available is dismissed', async () => {
    const settledFailing = vi.fn();
    const failing = harness(
      fakeImpl({
        check: async () => {
          throw new Error('offline');
        },
        markStartupCheckSettled: settledFailing
      })
    );
    await failing.machine.checkNow({ silent: true });
    expect(settledFailing).not.toHaveBeenCalled();

    const settledCurrent = vi.fn();
    const current = harness(
      fakeImpl({
        check: async () => null,
        markStartupCheckSettled: settledCurrent
      })
    );
    await current.machine.checkNow({ silent: true });
    expect(settledCurrent).toHaveBeenCalledOnce();

    const settledAvailable = vi.fn();
    const available = harness(
      fakeImpl({
        check: async () => fakeUpdate(),
        markStartupCheckSettled: settledAvailable
      })
    );
    await available.machine.checkNow({ silent: true });
    expect(available.snapshot().phase).toBe('available');
    expect(settledAvailable).not.toHaveBeenCalled();
    available.machine.dismiss();
    expect(settledAvailable).toHaveBeenCalledOnce();
  });

  it('records installed version on completion and does not re-offer the same version after Later or restart failure', async () => {
    const settled = vi.fn();
    const relaunch = vi.fn().mockRejectedValueOnce(new Error('spawn failed'));
    const first = harness(
      fakeImpl({
        check: async () => fakeUpdate({ version: '7.2.0' }),
        relaunch,
        markStartupCheckSettled: settled
      })
    );
    await first.machine.checkNow({ silent: true });
    await first.machine.install();
    expect(first.snapshot().phase).toBe('ready-to-restart');
    expect(settled).toHaveBeenCalledWith('7.2.0');

    // Also covers dismissing after restart failure ("Later").
    await first.machine.restart();
    expect(first.snapshot().phase).toBe('failed');
    first.machine.dismiss();
    expect(settled).toHaveBeenLastCalledWith('7.2.0');

    // After tray destroy/recreate, the restored process remembers 7.2.0 is already installed.
    const close = vi.fn(async () => undefined);
    const restored = harness(
      fakeImpl({
        check: async () => fakeUpdate({ version: '7.2.0', close }),
        installedUpdateVersion: () => '7.2.0'
      })
    );
    await restored.machine.checkNow({ silent: true });
    expect(restored.snapshot().phase).toBe('idle');
    expect(close).toHaveBeenCalledTimes(1);

    await restored.machine.checkNow();
    expect(restored.snapshot().phase).toBe('ready-to-restart');
    expect(restored.snapshot().version).toBe('7.2.0');

    // Also covers reloading mid-download when Rust later marks the update alreadyInstalled.
    const nativeAlready = harness(
      fakeImpl({
        check: async () =>
          fakeUpdate({ version: '7.2.0', alreadyInstalled: true })
      })
    );
    await nativeAlready.machine.checkNow({ silent: true });
    expect(nativeAlready.snapshot().phase).toBe('idle');
    await nativeAlready.machine.checkNow();
    expect(nativeAlready.snapshot().phase).toBe('ready-to-restart');

    // Retry after an in-flight conflict transitions straight to ready-to-restart when the
    // follow-up check reports alreadyInstalled, without invoking downloadAndInstall again.
    let checks = 0;
    const secondDownload = vi.fn(async () => undefined);
    const retryConflict = harness(
      fakeImpl({
        check: async () => {
          checks += 1;
          return checks === 1
            ? fakeUpdate({
                version: '7.2.0',
                downloadAndInstall: async () => {
                  throw new Error(
                    'An update installation is already in progress.'
                  );
                }
              })
            : fakeUpdate({
                version: '7.2.0',
                alreadyInstalled: true,
                downloadAndInstall: secondDownload
              });
        }
      })
    );
    await retryConflict.machine.checkNow();
    await retryConflict.machine.install();
    expect(retryConflict.snapshot().phase).toBe('failed');
    await retryConflict.machine.install();
    expect(retryConflict.snapshot().phase).toBe('ready-to-restart');
    expect(secondDownload).not.toHaveBeenCalled();

    // Adopting an in-flight native install after reload blocks the UI until Rust emits result.
    const reloaded = harness(fakeImpl());
    reloaded.machine.adoptNativeInstallInProgress(1, '7.2.0');
    expect(reloaded.snapshot().phase).toBe('installing');
    reloaded.machine.onNativeInstallCompleted('7.2.0');
    expect(reloaded.snapshot().phase).toBe('ready-to-restart');

    const reloadedFail = harness(fakeImpl());
    reloadedFail.machine.adoptNativeInstallInProgress(2, '7.2.0');
    reloadedFail.machine.onNativeInstallFailed('7.2.0', 'disk full');
    expect(reloadedFail.snapshot().phase).toBe('failed');
    expect(reloadedFail.snapshot().problem?.code).toBe(
      'updater_install_failed'
    );
  });
});

describe('followNativeUpdateInstall recovery', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('recovers when event subscription rejects via status polling', async () => {
    vi.useFakeTimers();
    const { machine, snapshot } = harness(fakeImpl());
    const getStatus = vi
      .fn<() => Promise<UpdaterInstallSnapshot>>()
      .mockResolvedValueOnce({
        kind: 'running',
        installId: 3,
        version: '7.3.0'
      })
      .mockResolvedValueOnce({
        kind: 'succeeded',
        installId: 3,
        version: '7.3.0'
      });

    const stop = followNativeUpdateInstall({
      machine,
      targetInstallId: 3,
      targetVersion: '7.3.0',
      listenProgress: () => Promise.reject(new Error('listener failed')),
      getStatus,
      pollIntervalMs: 500
    });
    expect(snapshot().phase).toBe('installing');

    await vi.advanceTimersByTimeAsync(0);
    expect(snapshot().phase).toBe('installing');
    await vi.advanceTimersByTimeAsync(500);
    expect(snapshot().phase).toBe('ready-to-restart');
    expect(snapshot().version).toBe('7.3.0');
    stop();
  });

  it('recovers when Failed fires before subscribe with an older version already installed, and when initial re-check fails', async () => {
    vi.useFakeTimers();
    const { machine, snapshot } = harness(
      fakeImpl({ installedUpdateVersion: () => '7.2.0' })
    );
    const unlisten = vi.fn();
    let emit: ((payload: NativeUpdateProgressPayload) => void) | undefined;
    const getStatus = vi
      .fn<() => Promise<UpdaterInstallSnapshot>>()
      .mockRejectedValueOnce(new Error('transient ipc failure'))
      .mockResolvedValueOnce({
        kind: 'failed',
        installId: 2,
        version: '7.3.0',
        diagnostic: 'signature mismatch'
      });

    followNativeUpdateInstall({
      machine,
      targetInstallId: 2,
      targetVersion: '7.3.0',
      listenProgress: async (handler) => {
        emit = handler;
        return unlisten;
      },
      getStatus,
      pollIntervalMs: 500
    });
    // Event emitted for an unrelated earlier installId must be ignored.
    await vi.advanceTimersByTimeAsync(0);
    emit?.({
      handleId: 1,
      event: { event: 'Completed', data: { installId: 1, version: '7.2.0' } }
    });
    expect(snapshot().phase).toBe('installing');

    // First post-subscribe status check failed; next recovery poll retrieves Failed for 7.3.0
    // (never mistaking already-installed 7.2.0 as success) and unsubscribes.
    await vi.advanceTimersByTimeAsync(500);
    expect(snapshot().phase).toBe('failed');
    expect(snapshot().version).toBe('7.3.0');
    expect(snapshot().problem).toMatchObject({
      code: 'updater_install_failed',
      diagnostic: 'signature mismatch'
    });
    expect(unlisten).toHaveBeenCalledOnce();
  });
});

describe('claimStartupCheck and unavailable boot check', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    vi.resetModules();
  });

  it('throws instead of reporting current when tauriUpdaterImpl cannot obtain boot state', async () => {
    vi.resetModules();
    const { commandClient } = await import('../../api/commandClient');
    const checkSpy = vi.spyOn(commandClient, 'checkAppUpdate');
    const { tauriUpdaterImpl, createUpdaterMachine: createMachine } =
      await import('./updater');
    const settled = vi.fn();
    let latest = initialUpdaterSnapshot;
    const machine = createMachine(
      {
        ...tauriUpdaterImpl,
        hasRuntime: () => true,
        markStartupCheckSettled: settled
      },
      (s) => {
        latest = s;
      }
    );
    // In non-Tauri test env, awaitMainWindowBootState() returns null without invoking checkAppUpdate.
    await machine.checkNow({ silent: true });
    expect(latest.phase).toBe('idle');
    expect(settled).not.toHaveBeenCalled();

    await machine.checkNow();
    expect(latest.phase).toBe('failed');
    expect(latest.problem?.code).toBe('updater_check_failed');
    expect(checkSpy).not.toHaveBeenCalled();
  });

  it('skips startup checks when Rust boot state reports startup checks settled or updater in progress', async () => {
    vi.resetModules();
    const { claimStartupCheck } = await import('./updater');
    expect(claimStartupCheck(true)).toBe(false);
    expect(claimStartupCheck(false)).toBe(false);
  });

  it('claims once per fresh launch when Rust boot state has not settled startup checks', async () => {
    vi.resetModules();
    const { claimStartupCheck } = await import('./updater');
    expect(claimStartupCheck(false)).toBe(true);
    expect(claimStartupCheck(false)).toBe(false);
  });
});
