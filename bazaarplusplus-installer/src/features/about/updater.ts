import { listen } from '@tauri-apps/api/event';
import type { DownloadEvent, Update } from '@tauri-apps/plugin-updater';
import { relaunch } from '@tauri-apps/plugin-process';
import {
  DOWNLOAD_PLATFORM_KEYS,
  decodeMainlandDownloadUrl
} from '../../../../release/downloads';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
import type { UpdaterInstallSnapshot } from '../../types/generated/commands';
import { isWindowsPlatform } from '../shared/platform';
import {
  acquireMainWindowKeepMountedLease,
  awaitMainWindowBootState,
  currentWindowGeneration,
  installedUpdateVersionOnBoot
} from '../shared/windowActivity';
import {
  updaterProblemFromError,
  type UpdaterProblem
} from './updaterProblems';

export const UPDATER_PROGRESS_EVENT = 'app-updater-progress';

export type NativeUpdateProgressEvent =
  | DownloadEvent
  | { event: 'Completed'; data: { installId: number; version: string } }
  | {
      event: 'Failed';
      data: { installId: number; version: string; diagnostic: string };
    };

export type NativeUpdateProgressPayload = {
  handleId: number;
  event: NativeUpdateProgressEvent;
};

/** The native updater requires the same handle returned by `check()`. */
export type UpdateHandle = Pick<
  Update,
  'version' | 'body' | 'rawJson' | 'close'
> & {
  downloadAndInstall: (
    onEvent?: (event: DownloadEvent) => void
  ) => Promise<number | void>;
  alreadyInstalled?: boolean;
};

function parseRawManifest(rawJson: string): Record<string, unknown> {
  try {
    const parsed: unknown = JSON.parse(rawJson);
    return parsed && typeof parsed === 'object'
      ? (parsed as Record<string, unknown>)
      : {};
  } catch {
    return {};
  }
}

async function nativeCheckUpdate(): Promise<UpdateHandle | null> {
  const boot = await awaitMainWindowBootState();
  if (!boot) {
    // Never turn an unavailable boot state into `null` ("already up to date").
    throw new Error('Main window boot state is unavailable.');
  }
  const available = await commandClient.checkAppUpdate(
    currentWindowGeneration(),
    boot.documentId
  );
  if (!available) return null;
  const { handleId, version, body, rawJson, alreadyInstalled } = available;
  return {
    version,
    body: body ?? undefined,
    rawJson: parseRawManifest(rawJson),
    alreadyInstalled,
    downloadAndInstall: async (onEvent) => {
      if (alreadyInstalled || handleId === 0) {
        return;
      }
      const currentBoot = await awaitMainWindowBootState();
      if (!currentBoot) {
        throw new Error('main window is closing or stale');
      }
      let unlisten: (() => void) | undefined;
      try {
        unlisten = await listen<NativeUpdateProgressPayload>(
          UPDATER_PROGRESS_EVENT,
          ({ payload }) => {
            if (payload.handleId !== handleId) return;
            const event = payload.event;
            if (
              event.event === 'Started' ||
              event.event === 'Progress' ||
              event.event === 'Finished'
            ) {
              onEvent?.(event);
            }
          }
        );
      } catch {
        // Progress events are optional; the command response carries terminal outcome and installId.
      }
      try {
        const result = await commandClient.installAppUpdate(
          currentWindowGeneration(),
          currentBoot.documentId,
          handleId
        );
        if (result.outcome === 'failed') {
          const failure = new Error(result.diagnostic) as Error & {
            installId?: number;
          };
          failure.installId = result.installId;
          throw failure;
        }
        return result.outcome === 'installed' ? result.installId : undefined;
      } finally {
        unlisten?.();
      }
    },
    close: async () => {
      if (handleId > 0) {
        await commandClient.dismissAppUpdate(handleId);
      }
    }
  };
}

export type UpdateCheckResult =
  | { status: 'preview' }
  | { status: 'current' }
  | {
      status: 'available';
      version: string;
      notes: string;
      /** Mainland mirror page published for this host in its Platform Release Manifest. */
      mainlandDownloadUrl: string | null;
      update: UpdateHandle;
    };

export type UpdaterImpl = {
  check: () => Promise<UpdateHandle | null>;
  relaunch: () => Promise<void>;
  hasRuntime: () => boolean;
  isWindows: () => boolean;
  /** Monotonic milliseconds; spaces download progress publishes. */
  now: () => number;
  acquireKeepMounted?: () => Promise<(() => void) | null>;
  markStartupCheckSettled?: (installedVersion?: string) => void;
  acknowledgeNativeInstall?: (installId: number) => void;
  installedUpdateVersion?: () => string | null;
};

export const tauriUpdaterImpl: UpdaterImpl = {
  check: nativeCheckUpdate,
  relaunch: () => relaunch(),
  hasRuntime: hasTauriRuntime,
  isWindows: isWindowsPlatform,
  now: () => performance.now(),
  acquireKeepMounted: acquireMainWindowKeepMountedLease,
  markStartupCheckSettled: (installedVersion) => {
    if (!hasTauriRuntime()) return;
    void commandClient
      .markStartupUpdateCheckSettled(
        currentWindowGeneration(),
        installedVersion ?? null
      )
      .catch(() => undefined);
  },
  acknowledgeNativeInstall: (installId) => {
    if (!hasTauriRuntime()) return;
    void commandClient
      .acknowledgeUpdaterInstall(installId)
      .catch(() => undefined);
  },
  installedUpdateVersion: installedUpdateVersionOnBoot
};

/** Chunk events number in the thousands, so throttle them to avoid re-rendering the Shell. */
export const PROGRESS_PUBLISH_INTERVAL_MS = 100;

export async function runCheck(impl: UpdaterImpl): Promise<UpdateCheckResult> {
  if (!impl.hasRuntime()) {
    return { status: 'preview' };
  }

  const update = await impl.check();
  if (!update) return { status: 'current' };
  const platformKey =
    DOWNLOAD_PLATFORM_KEYS[impl.isWindows() ? 'windows' : 'mac'];
  return {
    status: 'available',
    version: update.version,
    notes: update.body ?? '',
    mainlandDownloadUrl: decodeMainlandDownloadUrl(update.rawJson, platformKey),
    update
  };
}

export type UpdateProgress = { downloaded: number; total: number | null };

type EmptyUpdaterSnapshot = {
  phase: 'idle' | 'checking' | 'current' | 'preview';
  version: null;
  notes: null;
  mainlandDownloadUrl: null;
  progress: null;
  problem: null;
};

type KnownUpdateFields = {
  version: string;
  notes: string;
  mainlandDownloadUrl: string | null;
  problem: null;
};

type KnownUpdateSnapshot = KnownUpdateFields &
  (
    | {
        phase: 'available' | 'installing' | 'ready-to-restart' | 'restarting';
        progress: null;
      }
    | {
        phase: 'downloading';
        progress: UpdateProgress | null;
      }
  );

type FailedUpdaterSnapshot = {
  phase: 'failed';
  version: string | null;
  notes: string | null;
  mainlandDownloadUrl: string | null;
  progress: null;
  problem: UpdaterProblem;
};

export type UpdaterSnapshot =
  | EmptyUpdaterSnapshot
  | KnownUpdateSnapshot
  | FailedUpdaterSnapshot;

export const initialUpdaterSnapshot: UpdaterSnapshot = {
  phase: 'idle',
  version: null,
  notes: null,
  mainlandDownloadUrl: null,
  progress: null,
  problem: null
};

type KnownUpdate = {
  version: string;
  notes: string;
  mainlandDownloadUrl: string | null;
};

export type UpdaterMachine = {
  getSnapshot: () => UpdaterSnapshot;
  checkNow: (options?: { silent?: boolean }) => Promise<void>;
  failCheck: (error: unknown) => void;
  install: () => Promise<void>;
  restart: () => Promise<void>;
  dismiss: () => void;
  adoptNativeInstallInProgress: (installId: number, version: string) => void;
  adoptNativeInstallSucceeded: (installId: number, version: string) => void;
  adoptNativeInstallFailed: (
    installId: number,
    version: string,
    diagnostic: string
  ) => void;
  onNativeInstallCompleted: (version: string) => void;
  onNativeInstallFailed: (version: string, diagnostic: string) => void;
};

export function createUpdaterMachine(
  impl: UpdaterImpl,
  onChange: (snapshot: UpdaterSnapshot) => void
): UpdaterMachine {
  let snapshot: UpdaterSnapshot = initialUpdaterSnapshot;
  let knownUpdate: KnownUpdate | null = null;
  let handle: UpdateHandle | null = null;
  let checkInFlight = false;
  let leaseAcquiring = false;
  let activeLeaseRelease: (() => void) | null = null;
  let installedVersionInSession: string | null = null;
  let activeNativeInstallId: number | null = null;

  const acknowledgeActiveNativeInstall = () => {
    const id = activeNativeInstallId;
    activeNativeInstallId = null;
    if (id !== null) {
      impl.acknowledgeNativeInstall?.(id);
    }
  };

  const currentInstalledVersion = () =>
    installedVersionInSession ?? impl.installedUpdateVersion?.() ?? null;

  const isAlreadyInstalledResult = (
    result: Extract<UpdateCheckResult, { status: 'available' }>
  ): boolean =>
    Boolean(result.update.alreadyInstalled) ||
    currentInstalledVersion() === result.version;

  const ensureKeepMounted = async (): Promise<boolean> => {
    if (activeLeaseRelease || !impl.acquireKeepMounted) return true;
    leaseAcquiring = true;
    try {
      const release = await impl.acquireKeepMounted();
      if (!release) return false;
      activeLeaseRelease = release;
      return true;
    } finally {
      leaseAcquiring = false;
    }
  };

  const releaseKeepMounted = () => {
    const release = activeLeaseRelease;
    activeLeaseRelease = null;
    release?.();
  };

  const publish = (next: UpdaterSnapshot) => {
    snapshot = next;
    onChange(snapshot);
  };

  const publishEmpty = (phase: EmptyUpdaterSnapshot['phase']) => {
    publish({
      phase,
      version: null,
      notes: null,
      mainlandDownloadUrl: null,
      progress: null,
      problem: null
    });
  };

  const publishKnown = (
    phase: Exclude<KnownUpdateSnapshot['phase'], 'downloading'>
  ) => {
    if (!knownUpdate) return;
    publish({
      phase,
      ...knownUpdate,
      progress: null,
      problem: null
    });
  };

  const publishDownloading = (progress: UpdateProgress | null = null) => {
    if (!knownUpdate) return;
    publish({
      phase: 'downloading',
      ...knownUpdate,
      progress,
      problem: null
    });
  };

  const publishFailure = (
    problem: UpdaterProblem,
    update: KnownUpdate | null = knownUpdate
  ) => {
    publish({
      phase: 'failed',
      version: update?.version ?? null,
      notes: update?.notes ?? null,
      mainlandDownloadUrl: update?.mainlandDownloadUrl ?? null,
      progress: null,
      problem
    });
  };

  const busy = () =>
    leaseAcquiring ||
    snapshot.phase === 'checking' ||
    snapshot.phase === 'downloading' ||
    snapshot.phase === 'installing' ||
    snapshot.phase === 'restarting';

  const replaceHandle = (next: UpdateHandle | null) => {
    const previous = handle;
    handle = next;
    if (previous && previous !== next) {
      void previous.close().catch(() => undefined);
    }
  };

  const canCheck = () =>
    snapshot.phase === 'idle' ||
    snapshot.phase === 'current' ||
    snapshot.phase === 'preview' ||
    (snapshot.phase === 'failed' &&
      snapshot.problem.code === 'updater_check_failed');

  const checkNow = async (options?: { silent?: boolean }) => {
    const silent = options?.silent ?? false;
    if (checkInFlight || busy() || !canCheck()) return;
    checkInFlight = true;
    if (!silent) publishEmpty('checking');
    try {
      const result = await runCheck(impl);
      if (result.status === 'available') {
        knownUpdate = {
          version: result.version,
          notes: result.notes,
          mainlandDownloadUrl: result.mainlandDownloadUrl
        };
        if (isAlreadyInstalledResult(result)) {
          installedVersionInSession = result.version;
          void result.update.close().catch(() => undefined);
          replaceHandle(null);
          if (silent) {
            impl.markStartupCheckSettled?.(result.version);
          } else {
            publishKnown('ready-to-restart');
          }
          return;
        }
        replaceHandle(result.update);
        publishKnown('available');
        return;
      }
      replaceHandle(null);
      knownUpdate = null;
      if (silent) {
        impl.markStartupCheckSettled?.();
      } else {
        publishEmpty(result.status);
      }
    } catch (error) {
      if (!silent) {
        knownUpdate = null;
        publishFailure(updaterProblemFromError(error, 'check'), null);
      }
    } finally {
      checkInFlight = false;
    }
  };

  const canInstall = () =>
    snapshot.phase === 'available' ||
    (snapshot.phase === 'failed' &&
      (snapshot.problem.code === 'updater_download_failed' ||
        snapshot.problem.code === 'updater_install_failed'));

  const install = async () => {
    if (checkInFlight || busy() || !canInstall() || !knownUpdate) return;
    if (!activeLeaseRelease && impl.acquireKeepMounted) {
      if (!(await ensureKeepMounted())) return;
    }
    acknowledgeActiveNativeInstall();
    publishDownloading();
    let operation: 'download' | 'install' = 'download';
    try {
      let update = handle;
      if (!update) {
        const result = await runCheck(impl);
        if (result.status !== 'available') {
          knownUpdate = null;
          releaseKeepMounted();
          publishEmpty(result.status);
          return;
        }
        knownUpdate = {
          version: result.version,
          notes: result.notes,
          mainlandDownloadUrl: result.mainlandDownloadUrl
        };
        if (isAlreadyInstalledResult(result)) {
          installedVersionInSession = result.version;
          void result.update.close().catch(() => undefined);
          replaceHandle(null);
          impl.markStartupCheckSettled?.(result.version);
          publishKnown('ready-to-restart');
          return;
        }
        replaceHandle(result.update);
        update = result.update;
        publishDownloading();
      } else if (
        update.alreadyInstalled ||
        currentInstalledVersion() === knownUpdate.version
      ) {
        installedVersionInSession = knownUpdate.version;
        replaceHandle(null);
        impl.markStartupCheckSettled?.(knownUpdate.version);
        publishKnown('ready-to-restart');
        return;
      }

      // The handle is consumed by downloadAndInstall either way. A retry must
      // fetch a new resource instead of reusing the consumed native handle.
      handle = null;
      let downloaded = 0;
      let total: number | null = null;
      let progressPublishedAt = Number.NEGATIVE_INFINITY;
      const nativeInstallId = await update.downloadAndInstall((event) => {
        if (event.event === 'Started') {
          downloaded = 0;
          total = event.data.contentLength ?? null;
          progressPublishedAt = Number.NEGATIVE_INFINITY;
          publishDownloading({ downloaded, total });
        } else if (event.event === 'Progress') {
          downloaded += event.data.chunkLength;
          const at = impl.now();
          if (at - progressPublishedAt < PROGRESS_PUBLISH_INTERVAL_MS) return;
          progressPublishedAt = at;
          publishDownloading({ downloaded, total });
        } else {
          operation = 'install';
          publishKnown('installing');
        }
      });

      if (typeof nativeInstallId === 'number') {
        activeNativeInstallId = nativeInstallId;
      }
      installedVersionInSession = knownUpdate.version;
      impl.markStartupCheckSettled?.(knownUpdate.version);

      if (impl.isWindows()) {
        publishKnown('restarting');
        try {
          await impl.relaunch();
        } catch (error) {
          publishFailure(
            updaterProblemFromError(error, 'restart', knownUpdate?.version)
          );
        }
        return;
      }
      publishKnown('ready-to-restart');
    } catch (error) {
      const failedId =
        error && typeof error === 'object' && 'installId' in error
          ? (error as { installId?: unknown }).installId
          : undefined;
      if (typeof failedId === 'number') {
        activeNativeInstallId = failedId;
      }
      publishFailure(
        updaterProblemFromError(error, operation, knownUpdate?.version)
      );
    }
  };

  const canRestart = () =>
    snapshot.phase === 'ready-to-restart' ||
    (snapshot.phase === 'failed' &&
      snapshot.problem.code === 'updater_restart_failed');

  const restart = async () => {
    if (busy() || !canRestart() || !knownUpdate) return;
    if (!activeLeaseRelease && impl.acquireKeepMounted) {
      if (!(await ensureKeepMounted())) return;
    }
    publishKnown('restarting');
    try {
      await impl.relaunch();
    } catch (error) {
      publishFailure(
        updaterProblemFromError(error, 'restart', knownUpdate.version)
      );
    }
  };

  const dismiss = () => {
    if (busy()) return;
    if (snapshot.phase === 'available') {
      impl.markStartupCheckSettled?.();
    } else if (
      snapshot.phase === 'ready-to-restart' ||
      (snapshot.phase === 'failed' &&
        snapshot.problem.code === 'updater_restart_failed')
    ) {
      impl.markStartupCheckSettled?.(
        installedVersionInSession ?? snapshot.version ?? undefined
      );
    }
    acknowledgeActiveNativeInstall();
    releaseKeepMounted();
    replaceHandle(null);
    knownUpdate = null;
    publish(initialUpdaterSnapshot);
  };

  const canAdoptNativeInstall = () =>
    snapshot.phase === 'idle' ||
    (snapshot.phase === 'failed' &&
      snapshot.problem.code === 'updater_check_failed');

  const failCheck = (error: unknown) => {
    if (checkInFlight || busy() || !canCheck()) return;
    knownUpdate = null;
    publishFailure(updaterProblemFromError(error, 'check'), null);
  };

  const adoptNativeInstallInProgress = (installId: number, version: string) => {
    if (!canAdoptNativeInstall()) return;
    activeNativeInstallId = installId;
    knownUpdate = {
      version,
      notes: '',
      mainlandDownloadUrl: null
    };
    replaceHandle(null);
    publishKnown('installing');
  };

  const adoptNativeInstallSucceeded = (installId: number, version: string) => {
    if (!canAdoptNativeInstall()) return;
    activeNativeInstallId = installId;
    installedVersionInSession = version;
    knownUpdate = {
      version,
      notes: '',
      mainlandDownloadUrl: null
    };
    replaceHandle(null);
    publishKnown('ready-to-restart');
  };

  const adoptNativeInstallFailed = (
    installId: number,
    version: string,
    diagnostic: string
  ) => {
    if (!canAdoptNativeInstall()) return;
    activeNativeInstallId = installId;
    knownUpdate = {
      version,
      notes: '',
      mainlandDownloadUrl: null
    };
    replaceHandle(null);
    publishFailure(updaterProblemFromError(diagnostic, 'install', version));
  };

  const onNativeInstallCompleted = (version: string) => {
    installedVersionInSession = version;
    if (snapshot.phase !== 'installing') return;
    knownUpdate = {
      version,
      notes: knownUpdate?.notes ?? '',
      mainlandDownloadUrl: knownUpdate?.mainlandDownloadUrl ?? null
    };
    publishKnown('ready-to-restart');
  };

  const onNativeInstallFailed = (version: string, diagnostic: string) => {
    if (snapshot.phase !== 'installing') return;
    knownUpdate = {
      version,
      notes: knownUpdate?.notes ?? '',
      mainlandDownloadUrl: knownUpdate?.mainlandDownloadUrl ?? null
    };
    publishFailure(updaterProblemFromError(diagnostic, 'install', version));
  };

  return {
    getSnapshot: () => snapshot,
    checkNow,
    failCheck,
    install,
    restart,
    dismiss,
    adoptNativeInstallInProgress,
    adoptNativeInstallSucceeded,
    adoptNativeInstallFailed,
    onNativeInstallCompleted,
    onNativeInstallFailed
  };
}

// React StrictMode double-mounts the provider, but startup should check only once per launch
// and skip re-checking when the main window is recreated from the tray.
let startupCheckClaimed = false;

export function claimStartupCheck(skipFromBoot = false): boolean {
  if (skipFromBoot) {
    startupCheckClaimed = true;
    return false;
  }
  if (startupCheckClaimed) return false;
  startupCheckClaimed = true;
  return true;
}

const NATIVE_INSTALL_RECOVERY_POLL_MS = 1_500;

export type FollowNativeInstallPorts = {
  machine: Pick<
    UpdaterMachine,
    | 'adoptNativeInstallInProgress'
    | 'onNativeInstallCompleted'
    | 'onNativeInstallFailed'
  >;
  targetInstallId: number;
  targetVersion: string;
  listenProgress: (
    handler: (payload: NativeUpdateProgressPayload) => void
  ) => Promise<() => void>;
  getStatus: () => Promise<UpdaterInstallSnapshot>;
  pollIntervalMs?: number;
};

/**
 * Re-attaches a reloaded document to an in-flight Rust update install by `installId`.
 * Event subscription failures, missed pre-subscribe events, and transient status-read
 * errors all recover via bounded low-frequency status polling until a terminal state arrives.
 */
export function followNativeUpdateInstall({
  machine,
  targetInstallId,
  targetVersion,
  listenProgress,
  getStatus,
  pollIntervalMs = NATIVE_INSTALL_RECOVERY_POLL_MS
}: FollowNativeInstallPorts): () => void {
  let active = true;
  let unlisten: (() => void) | undefined;
  let pollTimer: ReturnType<typeof globalThis.setInterval> | null = null;

  const stop = () => {
    if (!active) return;
    active = false;
    if (pollTimer !== null) {
      globalThis.clearInterval(pollTimer);
      pollTimer = null;
    }
    unlisten?.();
    unlisten = undefined;
  };

  const applySnapshot = (snapshot: UpdaterInstallSnapshot): boolean => {
    if (!active) return true;
    if (snapshot.kind === 'running' && snapshot.installId === targetInstallId) {
      return false;
    }
    if (
      snapshot.kind === 'succeeded' &&
      snapshot.installId === targetInstallId
    ) {
      stop();
      machine.onNativeInstallCompleted(snapshot.version);
      return true;
    }
    if (snapshot.kind === 'failed' && snapshot.installId === targetInstallId) {
      stop();
      machine.onNativeInstallFailed(snapshot.version, snapshot.diagnostic);
      return true;
    }
    stop();
    machine.onNativeInstallFailed(
      targetVersion,
      'Update installation ended before completion.'
    );
    return true;
  };

  const pollStatus = async () => {
    if (!active) return;
    try {
      const snapshot = await getStatus();
      applySnapshot(snapshot);
    } catch {
      // Transient status read failure leaves recovery polling active.
    }
  };

  machine.adoptNativeInstallInProgress(targetInstallId, targetVersion);

  void listenProgress((payload) => {
    if (!active) return;
    if (
      payload.event.event === 'Completed' &&
      payload.event.data.installId === targetInstallId
    ) {
      stop();
      machine.onNativeInstallCompleted(payload.event.data.version);
    } else if (
      payload.event.event === 'Failed' &&
      payload.event.data.installId === targetInstallId
    ) {
      stop();
      machine.onNativeInstallFailed(
        payload.event.data.version,
        payload.event.data.diagnostic
      );
    }
  })
    .then((disposeListener) => {
      if (!active) {
        disposeListener();
        return;
      }
      unlisten = disposeListener;
    })
    .catch(() => {
      // Listener registration failure falls back seamlessly to recovery polling.
    })
    .finally(() => {
      if (!active) return;
      void pollStatus();
      if (active && pollTimer === null) {
        pollTimer = globalThis.setInterval(() => {
          void pollStatus();
        }, pollIntervalMs);
      }
    });

  return stop;
}
