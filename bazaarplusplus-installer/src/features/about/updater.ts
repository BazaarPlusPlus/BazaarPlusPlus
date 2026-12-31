import { listen } from '@tauri-apps/api/event';
import type { DownloadEvent, Update } from '@tauri-apps/plugin-updater';
import { relaunch } from '@tauri-apps/plugin-process';
import {
  DOWNLOAD_PLATFORM_KEYS,
  decodeMainlandDownloadUrl
} from '../../../../release/downloads';
import { commandClient } from '../../api/commandClient';
import { hasTauriRuntime } from '../../api/runtime';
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

const UPDATER_PROGRESS_EVENT = 'app-updater-progress';

type NativeUpdateProgressPayload = {
  handleId: number;
  event: DownloadEvent;
};

/** The native updater requires the same handle returned by `check()`. */
export type UpdateHandle = Pick<
  Update,
  'version' | 'body' | 'rawJson' | 'downloadAndInstall' | 'close'
> & {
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
  const available = await commandClient.checkAppUpdate();
  if (!available) return null;
  const { handleId, version, body, rawJson, alreadyInstalled } = available;
  return {
    version,
    body: body ?? undefined,
    rawJson: parseRawManifest(rawJson),
    alreadyInstalled,
    downloadAndInstall: async (onEvent) => {
      const boot = await awaitMainWindowBootState();
      if (!boot) {
        throw new Error('main window is closing or stale');
      }
      let unlisten: (() => void) | undefined;
      if (onEvent) {
        unlisten = await listen<NativeUpdateProgressPayload>(
          UPDATER_PROGRESS_EVENT,
          ({ payload }) => {
            if (payload.handleId === handleId) {
              onEvent(payload.event);
            }
          }
        );
      }
      try {
        await commandClient.installAppUpdate(
          currentWindowGeneration(),
          boot.documentId,
          handleId
        );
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
  install: () => Promise<void>;
  restart: () => Promise<void>;
  dismiss: () => void;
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

  const currentInstalledVersion = () =>
    installedVersionInSession ?? impl.installedUpdateVersion?.() ?? null;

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
        if (
          result.update.alreadyInstalled ||
          currentInstalledVersion() === result.version
        ) {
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
        replaceHandle(result.update);
        update = result.update;
        publishDownloading();
      }

      // The handle is consumed by downloadAndInstall either way. A retry must
      // fetch a new resource instead of reusing the consumed native handle.
      handle = null;
      let downloaded = 0;
      let total: number | null = null;
      let progressPublishedAt = Number.NEGATIVE_INFINITY;
      await update.downloadAndInstall((event) => {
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
    releaseKeepMounted();
    replaceHandle(null);
    knownUpdate = null;
    publish(initialUpdaterSnapshot);
  };

  return {
    getSnapshot: () => snapshot,
    checkNow,
    install,
    restart,
    dismiss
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
