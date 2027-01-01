// @vitest-environment jsdom

import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  it,
  vi
} from 'vite-plus/test';
import type { MainWindowBootState } from '../../types/generated/commands';
import type { NativeUpdateProgressPayload } from './updater';
import { useUpdaterState, type UpdaterController } from './useUpdater';
import { resetMainWindowBootStateForTest } from '../shared/windowActivity';

const commandApi = vi.hoisted(() => ({
  beginMainWindowDocument: vi.fn(),
  checkAppUpdate: vi.fn(),
  dismissAppUpdate: vi.fn(),
  installAppUpdate: vi.fn(),
  getUpdaterInstallStatus: vi.fn(),
  acknowledgeUpdaterInstall: vi.fn(),
  markStartupUpdateCheckSettled: vi.fn(),
  acquireMainWindowKeepMounted: vi.fn(),
  releaseMainWindowKeepMounted: vi.fn()
}));
vi.mock('../../api/commandClient', () => ({ commandClient: commandApi }));
vi.mock('../../api/runtime', () => ({ hasTauriRuntime: () => true }));

const eventApi = vi.hoisted(() => ({
  listen: vi.fn()
}));
vi.mock('@tauri-apps/api/event', () => eventApi);

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => {
    resolve = r;
  });
  return { promise, resolve };
}

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true);
  resetMainWindowBootStateForTest();
  for (const fn of Object.values(commandApi)) fn.mockReset();
  eventApi.listen.mockReset();
  commandApi.acknowledgeUpdaterInstall.mockResolvedValue(null);
  commandApi.markStartupUpdateCheckSettled.mockResolvedValue(null);
  commandApi.getUpdaterInstallStatus.mockResolvedValue({ kind: 'idle' });
  container = document.createElement('div');
  document.body.appendChild(container);
  root = createRoot(container);
});

afterEach(async () => {
  await act(async () => root.unmount());
  container.remove();
  resetMainWindowBootStateForTest();
  vi.unstubAllGlobals();
});

function mountHook() {
  let current!: UpdaterController;
  function Probe() {
    current = useUpdaterState();
    return null;
  }
  return {
    render: async () => {
      await act(async () => {
        root.render(<Probe />);
      });
    },
    current: () => current
  };
}

describe('useUpdaterState boot initialization and recovery', () => {
  it('restores unacknowledged Succeeded result on boot and acknowledges by installId on dismiss', async () => {
    commandApi.beginMainWindowDocument.mockResolvedValueOnce({
      documentId: 2,
      skipStartupUpdateCheck: true,
      installedUpdateVersion: '7.2.0',
      streamReadOnlyOnMount: false,
      updaterInstall: { kind: 'succeeded', installId: 1, version: '7.2.0' }
    } satisfies MainWindowBootState);

    const hook = mountHook();
    await hook.render();
    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(hook.current().phase).toBe('ready-to-restart');
    expect(hook.current().version).toBe('7.2.0');
    expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();

    await act(async () => {
      hook.current().dismiss();
    });
    expect(commandApi.acknowledgeUpdaterInstall).toHaveBeenCalledWith(1);
    expect(hook.current().phase).toBe('idle');
  });

  it('restores unacknowledged Failed result on boot without confusing an earlier installed version', async () => {
    commandApi.beginMainWindowDocument.mockResolvedValueOnce({
      documentId: 3,
      skipStartupUpdateCheck: true,
      installedUpdateVersion: '7.2.0',
      streamReadOnlyOnMount: false,
      updaterInstall: {
        kind: 'failed',
        installId: 2,
        version: '7.3.0',
        diagnostic: 'checksum mismatch'
      }
    } satisfies MainWindowBootState);

    const hook = mountHook();
    await hook.render();
    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(hook.current().phase).toBe('failed');
    expect(hook.current().version).toBe('7.3.0');
    expect(hook.current().problem).toMatchObject({
      code: 'updater_install_failed',
      diagnostic: 'checksum mismatch'
    });
    expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();

    await act(async () => {
      hook.current().dismiss();
    });
    expect(commandApi.acknowledgeUpdaterInstall).toHaveBeenCalledWith(2);
  });

  it('defers manual checkNow while boot is pending so running native install recovery is never preempted', async () => {
    const bootDeferred = deferred<MainWindowBootState>();
    commandApi.beginMainWindowDocument.mockReturnValueOnce(
      bootDeferred.promise
    );
    commandApi.getUpdaterInstallStatus.mockResolvedValue({
      kind: 'running',
      installId: 2,
      version: '7.3.0'
    });

    let emitEvent:
      | ((event: { payload: NativeUpdateProgressPayload }) => void)
      | undefined;
    eventApi.listen.mockImplementationOnce(
      async (
        _name: string,
        handler: (event: { payload: NativeUpdateProgressPayload }) => void
      ) => {
        emitEvent = handler;
        return () => undefined;
      }
    );

    const hook = mountHook();
    await hook.render();

    // User clicks manual Check for Updates BEFORE boot state resolves.
    await act(async () => {
      hook.current().checkNow();
    });
    expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();
    expect(hook.current().phase).toBe('idle');

    // Boot resolves with running installId=2: manual check is discarded, blocking install takes over.
    await act(async () => {
      bootDeferred.resolve({
        documentId: 4,
        skipStartupUpdateCheck: false,
        installedUpdateVersion: '7.2.0',
        streamReadOnlyOnMount: false,
        updaterInstall: { kind: 'running', installId: 2, version: '7.3.0' }
      });
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();
    expect(hook.current().phase).toBe('installing');
    expect(hook.current().version).toBe('7.3.0');

    // Matching Failed event for installId=2 presents the exact failure to the user.
    await act(async () => {
      emitEvent?.({
        payload: {
          handleId: 9,
          event: {
            event: 'Failed',
            data: {
              installId: 2,
              version: '7.3.0',
              diagnostic: 'disk full'
            }
          }
        }
      });
    });

    expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();
    expect(hook.current().phase).toBe('failed');
    expect(hook.current().version).toBe('7.3.0');
    expect(hook.current().problem).toMatchObject({
      code: 'updater_install_failed',
      diagnostic: 'disk full'
    });
  });

  it('runs a queued manual check once boot settles to idle', async () => {
    const bootDeferred = deferred<MainWindowBootState>();
    commandApi.beginMainWindowDocument.mockReturnValueOnce(
      bootDeferred.promise
    );
    commandApi.checkAppUpdate.mockResolvedValueOnce(null);

    const hook = mountHook();
    await hook.render();

    await act(async () => {
      hook.current().checkNow();
    });
    expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();

    await act(async () => {
      bootDeferred.resolve({
        documentId: 5,
        skipStartupUpdateCheck: true,
        installedUpdateVersion: null,
        streamReadOnlyOnMount: false,
        updaterInstall: { kind: 'idle' }
      });
      await Promise.resolve();
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(commandApi.checkAppUpdate).toHaveBeenCalledOnce();
    expect(hook.current().phase).toBe('current');
  });

  it('acknowledges normal install failure by installId from command result even when Failed event never arrives or arrives late', async () => {
    commandApi.beginMainWindowDocument.mockResolvedValueOnce({
      documentId: 10,
      skipStartupUpdateCheck: true,
      installedUpdateVersion: null,
      streamReadOnlyOnMount: false,
      updaterInstall: { kind: 'idle' }
    } satisfies MainWindowBootState);
    commandApi.checkAppUpdate.mockResolvedValueOnce({
      handleId: 7,
      version: '7.3.0',
      body: 'notes',
      rawJson: '{}',
      alreadyInstalled: false
    });
    commandApi.acquireMainWindowKeepMounted.mockResolvedValueOnce(11);
    commandApi.releaseMainWindowKeepMounted.mockResolvedValueOnce(null);
    let emitLate:
      | ((event: { payload: NativeUpdateProgressPayload }) => void)
      | undefined;
    eventApi.listen.mockImplementationOnce(
      async (
        _name: string,
        handler: (event: { payload: NativeUpdateProgressPayload }) => void
      ) => {
        emitLate = handler;
        return () => undefined;
      }
    );
    commandApi.installAppUpdate.mockResolvedValueOnce({
      outcome: 'failed',
      installId: 2,
      diagnostic: 'signature mismatch'
    });

    const hook = mountHook();
    await hook.render();
    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });

    await act(async () => {
      hook.current().checkNow();
      await Promise.resolve();
      await Promise.resolve();
      await Promise.resolve();
    });
    expect(hook.current().phase).toBe('available');

    // Command returns Failed { installId: 2 } with NO progress Failed event beforehand.
    await act(async () => {
      hook.current().install();
      await Promise.resolve();
      await Promise.resolve();
      await Promise.resolve();
      await Promise.resolve();
    });
    expect(hook.current().phase).toBe('failed');
    expect(hook.current().problem).toMatchObject({
      code: 'updater_download_failed',
      diagnostic: 'signature mismatch'
    });

    // Even if a late event fires after command resolution, dismiss acknowledges installId=2 once.
    emitLate?.({
      payload: {
        handleId: 7,
        event: {
          event: 'Failed',
          data: {
            installId: 2,
            version: '7.3.0',
            diagnostic: 'signature mismatch'
          }
        }
      }
    });

    await act(async () => {
      hook.current().dismiss();
    });
    expect(commandApi.acknowledgeUpdaterInstall).toHaveBeenCalledTimes(1);
    expect(commandApi.acknowledgeUpdaterInstall).toHaveBeenCalledWith(2);

    // Admission rejection (command rejects without installId) never sends a bogus ack.
    commandApi.acknowledgeUpdaterInstall.mockClear();
    commandApi.checkAppUpdate.mockResolvedValueOnce({
      handleId: 8,
      version: '7.3.0',
      body: 'notes',
      rawJson: '{}',
      alreadyInstalled: false
    });
    commandApi.acquireMainWindowKeepMounted.mockResolvedValueOnce(12);
    commandApi.releaseMainWindowKeepMounted.mockResolvedValueOnce(null);
    eventApi.listen.mockResolvedValueOnce(() => undefined);
    commandApi.installAppUpdate.mockRejectedValueOnce(
      new Error('Cannot update while data maintenance is in progress.')
    );

    await act(async () => {
      hook.current().checkNow();
      await Promise.resolve();
      await Promise.resolve();
      await Promise.resolve();
    });
    await act(async () => {
      hook.current().install();
      await Promise.resolve();
      await Promise.resolve();
      await Promise.resolve();
      await Promise.resolve();
    });
    expect(hook.current().phase).toBe('failed');
    await act(async () => {
      hook.current().dismiss();
    });
    expect(commandApi.acknowledgeUpdaterInstall).not.toHaveBeenCalled();
  });

  it('keeps boot uninitialized after three transient failures and adopts running/failed on the fourth attempt with zero update checks', async () => {
    vi.useFakeTimers();
    try {
      commandApi.beginMainWindowDocument
        .mockRejectedValueOnce(new Error('ipc temp 1'))
        .mockRejectedValueOnce(new Error('ipc temp 2'))
        .mockRejectedValueOnce(new Error('ipc temp 3'))
        .mockResolvedValueOnce({
          documentId: 20,
          skipStartupUpdateCheck: false,
          installedUpdateVersion: '7.2.0',
          streamReadOnlyOnMount: false,
          updaterInstall: { kind: 'running', installId: 2, version: '7.3.0' }
        } satisfies MainWindowBootState);
      commandApi.getUpdaterInstallStatus.mockResolvedValue({
        kind: 'running',
        installId: 2,
        version: '7.3.0'
      });
      eventApi.listen.mockResolvedValueOnce(() => undefined);

      const hook = mountHook();
      await hook.render();

      // User clicks Check for Updates while initial 3 retries are failing.
      await act(async () => {
        hook.current().checkNow();
        await vi.advanceTimersByTimeAsync(1_000);
      });

      expect(commandApi.beginMainWindowDocument).toHaveBeenCalledTimes(3);
      expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();
      expect(hook.current().phase).toBe('failed');
      expect(hook.current().problem?.code).toBe('updater_check_failed');

      // User retries: 4th registration returns running(id=2); adopts instead of calling checkAppUpdate!
      await act(async () => {
        hook.current().checkNow();
        await Promise.resolve();
        await Promise.resolve();
        await Promise.resolve();
      });

      expect(commandApi.beginMainWindowDocument).toHaveBeenCalledTimes(4);
      expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();
      expect(hook.current().phase).toBe('installing');
      expect(hook.current().version).toBe('7.3.0');
    } finally {
      vi.useRealTimers();
    }
  });

  it('adopts unacknowledged failed install on the fourth boot attempt after initial retries exhaust without running checkAppUpdate', async () => {
    vi.useFakeTimers();
    try {
      commandApi.beginMainWindowDocument
        .mockRejectedValueOnce(new Error('ipc temp 1'))
        .mockRejectedValueOnce(new Error('ipc temp 2'))
        .mockRejectedValueOnce(new Error('ipc temp 3'))
        .mockResolvedValueOnce({
          documentId: 21,
          skipStartupUpdateCheck: true,
          installedUpdateVersion: '7.2.0',
          streamReadOnlyOnMount: false,
          updaterInstall: {
            kind: 'failed',
            installId: 2,
            version: '7.3.0',
            diagnostic: 'disk full'
          }
        } satisfies MainWindowBootState);

      const hook = mountHook();
      await hook.render();

      await act(async () => {
        await vi.advanceTimersByTimeAsync(1_000);
      });
      expect(commandApi.beginMainWindowDocument).toHaveBeenCalledTimes(3);
      expect(hook.current().phase).toBe('idle');

      await act(async () => {
        hook.current().checkNow();
        await Promise.resolve();
        await Promise.resolve();
        await Promise.resolve();
      });

      expect(commandApi.beginMainWindowDocument).toHaveBeenCalledTimes(4);
      expect(commandApi.checkAppUpdate).not.toHaveBeenCalled();
      expect(hook.current().phase).toBe('failed');
      expect(hook.current().version).toBe('7.3.0');
      expect(hook.current().problem).toMatchObject({
        code: 'updater_install_failed',
        diagnostic: 'disk full'
      });
    } finally {
      vi.useRealTimers();
    }
  });
});
