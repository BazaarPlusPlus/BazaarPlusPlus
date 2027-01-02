package com.bazaarplusplus.android.launch;

import com.bazaarplusplus.android.diag.AppLog;
import com.bazaarplusplus.android.game.InstalledGame;
import com.bazaarplusplus.android.io.AtomicFiles;
import com.bazaarplusplus.android.io.Sha256;
import com.bazaarplusplus.android.loader.LoaderDeployment;
import com.bazaarplusplus.android.loader.RuntimeFiles;
import com.bazaarplusplus.android.payload.ManagedPayloadIncremental;
import com.bazaarplusplus.android.payload.ManagedPayloadStaging;
import com.bazaarplusplus.android.release.CarriedPackage;
import com.bazaarplusplus.android.release.Download;
import com.bazaarplusplus.android.release.InteropStatement;
import com.bazaarplusplus.android.release.PlatformManifest;

import java.io.EOFException;
import java.io.File;
import java.io.IOException;
import java.util.List;
import java.util.function.LongConsumer;
import java.util.zip.ZipException;

final class BppLaunch {
    static final String TAG = LauncherActivity.TAG;

    interface Progress {
        void preparing();

        void downloading(boolean interop, long received, long total);

        void unpacking(int percent);
    }

    /** One bar for everything a launch unpacks, measured in bytes of compressed archive. */
    private static final class Unpacking {
        private final Progress progress;
        private final long total;
        private long finished;
        private int shown = -1;

        Unpacking(Progress progress, long total) {
            this.progress = progress;
            this.total = total;
        }

        /** Later calls continue after {@code size}, whether or not the archive was read to its end. */
        LongConsumer next(long size) {
            long start = finished;
            finished += size;
            return read -> {
                int percent = total <= 0 ? 0 : (int) (Math.min(start + Math.min(read, size), total) * 100 / total);
                if (percent <= shown) return;
                shown = percent;
                progress.unpacking(percent);
            };
        }
    }

    private final LaunchHost host;
    private final LaunchDirs dirs;

    BppLaunch(LaunchHost host, LaunchDirs dirs) {
        this.host = host;
        this.dirs = dirs;
    }

    void prepare(LaunchInputs in, Progress progress) throws Exception {
        // A refused decision can lack launch inputs, so the gate must run before any preparation.
        refuseUnlessAllowed(in.decision);
        if (!in.runtime) throw new IOException("This build carries no Android App Runtime");
        // One prepared game per process: a second launch would keep the first launch's interop
        // while the Launch Record names this one.
        if (host.gamePrepared()) {
            throw new IOException("The game already ran in this process. Close BazaarPlusPlus in recent apps, then open it again");
        }
        long appVersionCode = host.appVersionCode();
        File external = dirs.external;
        if (!external.isDirectory() && !external.mkdirs()) throw new IOException("Cannot create " + external);
        if (in.devInterop != null) {
            prepareDevelopment(in, appVersionCode, progress);
            return;
        }
        PlatformManifest manifest = in.manifest;
        PlatformManifest.Adaptation adaptation = in.adaptation;
        PlatformManifest.Interop interop = adaptation.interop;
        String purpose = InteropStatement.releasePurpose(manifest.version);

        if (!InteropStatement.verify(interop.file.sha256, in.hash, purpose, interop.signature, in.trusted)) {
            throw new IOException("The interop statement for " + interop.file.sha256 + " (" + purpose + ") does not verify");
        }
        String release = manifest.version;
        // Another game needs different interop. Older Updaters also reject history schema changes (ADR 0012).
        String game = adaptation.game.hash.toString();
        boolean switched = !game.equals(ManagedPayloadStaging.remembered(dirs.stagedGame));
        Long installedHistory = ManagedPayloadStaging.installedHistoryDatabaseUserVersion(external);
        boolean historySchemaChanged = installedHistory != null && installedHistory != manifest.historyDatabaseUserVersion;
        boolean replaceInstalled = switched || historySchemaChanged;
        boolean stagePayload = replaceInstalled
                || ManagedPayloadStaging.compareVersions(in.installedModsVersion, release) < 0;
        LaunchRecord.App app = host.app();
        if (stagePayload && app.nonManagedPayloadDigest != null && manifest.nonManagedPayloadDigest != null
                && !app.nonManagedPayloadDigest.equals(manifest.nonManagedPayloadDigest)) {
            throw new IOException("BazaarPlusPlus " + release
                    + " requires updating the BazaarPlusPlus app before installing plugins (runtime digest mismatch)");
        }
        PlatformManifest.Artifact payload = adaptation.managedPayload.file;

        CarriedPackage carriedInterop = host.carried(interop.file);
        CarriedPackage carriedPayload = stagePayload ? host.carried(payload) : null;
        long interopUnpackSize = carriedInterop == null || RuntimeFiles.hasInterop(dirs.noBackup, interop.file.sha256)
                ? 0 : carriedInterop.size;
        long payloadUnpackSize = carriedPayload == null ? 0 : carriedPayload.size;
        long runtimeUnpackSize = host.runtimeUnpackSize();
        Unpacking unpacking = new Unpacking(progress, interopUnpackSize + payloadUnpackSize + runtimeUnpackSize);

        File interopDir;
        if (carriedInterop != null) {
            interopDir = RuntimeFiles.interopDir(dirs.noBackup, carriedInterop, interop.file.sha256,
                    unpacking.next(interopUnpackSize));
            keepOnly(dirs.interopCache, null);
        } else {
            interopDir = downloadInterop(interop.file, progress);
        }

        File updates = dirs.updates;
        String staged = null;
        if (stagePayload) {
            File payloadDir = dirs.managedPayloadCache;
            File cachedPayloadZip = new File(payloadDir, payload.sha256 + ".zip");
            List<String> removed = List.of();
            boolean stagedIncrementally = false;
            if (adaptation.managedPayload.chunkIndex != null
                    && !Download.matches(cachedPayloadZip, payload.size, payload.sha256)
                    && carriedPayload == null) {
                ManagedPayloadIncremental.Outcome incremental = ManagedPayloadIncremental.tryStage(
                        adaptation.managedPayload, release, external, updates, replaceInstalled, host::urlSource,
                        (received, total) -> progress.downloading(false, received, total));
                if (incremental.staged) {
                    keepOnly(payloadDir, null);
                    progress.preparing();
                    removed = incremental.removedInstalled;
                    stagedIncrementally = true;
                    staged = release;
                    ManagedPayloadStaging.remember(dirs.stagedGame, game);
                    AppLog.i(TAG, "staged the " + adaptation.source + " Managed Payload " + release
                            + " incrementally (" + incremental.downloadedBytes + " bytes) over installed "
                            + in.installedModsVersion);
                } else {
                    AppLog.i(TAG, "incremental Managed Payload staging fell back to full zip ("
                            + incremental.fallbackReason + ")");
                    progress.preparing();
                }
            }
            if (!stagedIncrementally) {
                if (carriedPayload != null) {
                    ManagedPayloadStaging.stage(carriedPayload, updates, release, unpacking.next(payloadUnpackSize));
                    keepOnly(payloadDir, null);
                } else {
                    File payloadZip = Download.cachedOrFetch(host.source(payload), payload.size, payload.sha256,
                            cachedPayloadZip, (received, total) -> progress.downloading(false, received, total));
                    keepOnly(payloadDir, payloadZip.getName());
                    progress.preparing();
                    ManagedPayloadStaging.stage(payloadZip, updates, release);
                }
                if (replaceInstalled) removed = ManagedPayloadStaging.removeInstalled(external);
                staged = release;
                ManagedPayloadStaging.remember(dirs.stagedGame, game);
                AppLog.i(TAG, "staged the " + adaptation.source + " Managed Payload " + release + " over installed "
                        + in.installedModsVersion);
            }
            if (replaceInstalled) {
                AppLog.i(TAG, "removed installed Mods (game switched=" + switched + ", history schema changed="
                        + historySchemaChanged + "): " + removed);
            }
        }
        ManagedPayloadStaging.remember(dirs.stagedVersion, staged);
        List<String> pruned = ManagedPayloadStaging.prune(updates, staged);
        if (!pruned.isEmpty()) AppLog.i(TAG, "deleted Updates/ entries this launch did not stage: " + pruned);

        startGame(appVersionCode, interopDir, interop.file.sha256, unpacking.next(runtimeUnpackSize));
        LaunchRecord record = new LaunchRecord(host.processId(), app, release,
                new LaunchRecord.Game(InstalledGame.PACKAGE, in.gameVersionName, in.gameVersionCode,
                        in.hash.il2cppSha256, in.hash.metadataSha256),
                new LaunchRecord.Interop(interop.file.sha256, interop.snapshotSha256));
        File written = record.write(external);
        AppLog.i(TAG, "wrote " + written + ": release " + release + " interop " + interop.file.sha256);
    }

    private File downloadInterop(PlatformManifest.Artifact interop, Progress progress) throws IOException {
        File zip = Download.cachedOrFetch(host.source(interop), interop.size, interop.sha256,
                new File(dirs.interopCache, interop.sha256 + ".zip"),
                (received, total) -> progress.downloading(true, received, total));
        progress.preparing();
        File interopDir;
        try {
            interopDir = RuntimeFiles.interopDir(dirs.noBackup, zip, interop.sha256);
        } catch (ZipException | EOFException e) {
            zip.setWritable(true);
            zip.delete();
            throw e;
        }
        keepOnly(dirs.interopCache, zip.getName());
        return interopDir;
    }

    static void refuseUnlessAllowed(LaunchGate.Decision decision) throws IOException {
        if (!decision.bppLaunch()) {
            throw new IOException("No BPP launch in the launch tier " + decision.tier
                    + (decision.developmentInterop ? " with a Development interop" : ""));
        }
    }

    /** Clear a stale Launch Record so the Updater treats this as a development deployment (ADR 0012). */
    private void prepareDevelopment(LaunchInputs inputs, long appVersionCode, Progress progress) throws Exception {
        String sha256 = Sha256.of(inputs.devInterop);
        File interopDir = RuntimeFiles.interopDir(dirs.noBackup, inputs.devInterop, sha256);
        long runtimeUnpackSize = host.runtimeUnpackSize();
        startGame(appVersionCode, interopDir, sha256,
                new Unpacking(progress, runtimeUnpackSize).next(runtimeUnpackSize));
        File record = new File(dirs.external, LaunchRecord.PATH);
        if (record.exists() && !record.delete()) throw new IOException("Cannot delete " + record);
        AppLog.i(TAG, "Development interop " + sha256 + ": no Launch Record");
    }

    private void startGame(long appVersionCode, File interopDir, String interopSha256, LongConsumer runtimeRead)
            throws Exception {
        AppLog.i(TAG, "loader deployment reset: " + LoaderDeployment.apply(dirs.loaderDeployment,
                new File(dirs.external, "MelonLoader"), new LoaderDeployment.Identity(appVersionCode, interopSha256)));
        host.prepareGame(interopDir, runtimeRead);
    }

    private static void keepOnly(File dir, String keep) {
        File[] files = dir.listFiles();
        if (files == null) return;
        for (File file : files) {
            if (file.getName().equals(keep)) continue;
            file.setWritable(true);
            AtomicFiles.deleteTree(file);
        }
    }
}
