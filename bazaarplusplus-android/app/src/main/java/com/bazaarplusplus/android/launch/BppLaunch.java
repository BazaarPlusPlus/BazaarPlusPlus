package com.bazaarplusplus.android.launch;

import com.bazaarplusplus.android.diag.AppLog;
import com.bazaarplusplus.android.game.InstalledGame;
import com.bazaarplusplus.android.io.AtomicFiles;
import com.bazaarplusplus.android.io.Sha256;
import com.bazaarplusplus.android.loader.LoaderDeployment;
import com.bazaarplusplus.android.payload.ManagedPayloadIncremental;
import com.bazaarplusplus.android.payload.ManagedPayloadStaging;
import com.bazaarplusplus.android.release.Download;
import com.bazaarplusplus.android.release.InteropPackage;
import com.bazaarplusplus.android.release.InteropStatement;
import com.bazaarplusplus.android.release.PlatformManifest;

import java.io.File;
import java.io.IOException;
import java.util.List;

final class BppLaunch {
    static final String TAG = LauncherActivity.TAG;

    interface Progress {
        void preparing();

        void downloading(boolean interop, long received, long total);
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
            prepareDevelopment(in, appVersionCode);
            return;
        }
        PlatformManifest manifest = in.manifest;
        PlatformManifest.Adaptation adaptation = in.adaptation;
        PlatformManifest.Interop interop = adaptation.interop;
        String purpose = InteropStatement.releasePurpose(manifest.version);

        if (!InteropStatement.verify(interop.file.sha256, in.hash, purpose, interop.signature, in.trusted)) {
            throw new IOException("The interop statement for " + interop.file.sha256 + " (" + purpose + ") does not verify");
        }
        File interopDir = dirs.interopCache;
        File zip = Download.cachedOrFetch(host.source(interop.file), interop.file.size, interop.file.sha256,
                new File(interopDir, interop.file.sha256 + ".zip"),
                (received, total) -> progress.downloading(true, received, total));
        String stray = InteropPackage.strayEntry(zip);
        if (stray != null) {
            zip.setWritable(true);
            zip.delete();
            throw new IOException("The Interop Package holds " + stray);
        }
        keepOnly(interopDir, zip.getName());
        progress.preparing();

        String release = manifest.version;
        File updates = dirs.updates;
        String staged = null;
        // Mods built for another game's interop can crash it. The Updater compares versions only (ADR 0012).
        String game = adaptation.game.hash.toString();
        boolean switched = !game.equals(ManagedPayloadStaging.remembered(dirs.stagedGame));
        if (switched || ManagedPayloadStaging.compareVersions(in.installedModsVersion, release) < 0) {
            File payloadDir = dirs.managedPayloadCache;
            PlatformManifest.Artifact payload = adaptation.managedPayload.file;
            File cachedPayloadZip = new File(payloadDir, payload.sha256 + ".zip");
            boolean stagedIncrementally = false;
            if (adaptation.managedPayload.chunkIndex != null
                    && !Download.matches(cachedPayloadZip, payload.size, payload.sha256)
                    && !host.hasCarried(payload)) {
                ManagedPayloadIncremental.Outcome incremental = ManagedPayloadIncremental.tryStage(
                        adaptation.managedPayload, release, external, updates, switched, host::urlSource,
                        (received, total) -> progress.downloading(false, received, total));
                if (incremental.staged) {
                    keepOnly(payloadDir, null);
                    progress.preparing();
                    if (switched) {
                        AppLog.i(TAG, "the installed Mods are not staged for game " + game + ": deleted "
                                + incremental.removedInstalled);
                    }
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
                File payloadZip = Download.cachedOrFetch(host.source(payload), payload.size, payload.sha256,
                        cachedPayloadZip, (received, total) -> progress.downloading(false, received, total));
                keepOnly(payloadDir, payloadZip.getName());
                progress.preparing();
                if (switched) {
                    List<String> removed = ManagedPayloadStaging.removeInstalled(external);
                    AppLog.i(TAG, "the installed Mods are not staged for game " + game + ": deleted " + removed);
                }
                ManagedPayloadStaging.stage(payloadZip, updates, release);
                staged = release;
                ManagedPayloadStaging.remember(dirs.stagedGame, game);
                AppLog.i(TAG, "staged the " + adaptation.source + " Managed Payload " + release + " over installed "
                        + in.installedModsVersion);
            }
        }
        ManagedPayloadStaging.remember(dirs.stagedVersion, staged);
        List<String> pruned = ManagedPayloadStaging.prune(updates, staged);
        if (!pruned.isEmpty()) AppLog.i(TAG, "deleted Updates/ entries this launch did not stage: " + pruned);

        startGame(appVersionCode, zip, interop.file.sha256);
        LaunchRecord record = new LaunchRecord(host.processId(), host.app(), release,
                new LaunchRecord.Game(InstalledGame.PACKAGE, in.gameVersionName, in.gameVersionCode,
                        in.hash.il2cppSha256, in.hash.metadataSha256),
                new LaunchRecord.Interop(interop.file.sha256, interop.snapshotSha256));
        File written = record.write(external);
        AppLog.i(TAG, "wrote " + written + ": release " + release + " interop " + interop.file.sha256);
    }

    static void refuseUnlessAllowed(LaunchGate.Decision decision) throws IOException {
        if (!decision.bppLaunch()) {
            throw new IOException("No BPP launch in the launch tier " + decision.tier
                    + (decision.developmentInterop ? " with a Development interop" : ""));
        }
    }

    /** Clear a stale Launch Record so the Updater treats this as a development deployment (ADR 0012). */
    private void prepareDevelopment(LaunchInputs inputs, long appVersionCode) throws Exception {
        File interop = readOnlyCopy(inputs.devInterop, new File(dirs.interopCache, "development.zip"));
        String sha256 = Sha256.of(interop);
        startGame(appVersionCode, interop, sha256);
        File record = new File(dirs.external, LaunchRecord.PATH);
        if (record.exists() && !record.delete()) throw new IOException("Cannot delete " + record);
        AppLog.i(TAG, "Development interop " + sha256 + ": no Launch Record");
    }

    private void startGame(long appVersionCode, File interop, String interopSha256) throws Exception {
        AppLog.i(TAG, "loader deployment reset: " + LoaderDeployment.apply(dirs.loaderDeployment,
                new File(dirs.external, "MelonLoader"), new LoaderDeployment.Identity(appVersionCode, interopSha256)));
        host.prepareGame(interop, interopSha256);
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

    /** Loaders require a stable, read-only copy of the developer's interop. */
    static File readOnlyCopy(File source, File target) throws IOException {
        if (target.isFile() && target.length() == source.length() && target.lastModified() >= source.lastModified()) {
            return target;
        }
        File parent = target.getParentFile();
        if (parent != null && !parent.isDirectory() && !parent.mkdirs()) throw new IOException("Cannot create " + parent);
        File tmp = new File(target.getPath() + ".tmp");
        java.nio.file.Files.copy(source.toPath(), tmp.toPath(), java.nio.file.StandardCopyOption.REPLACE_EXISTING);
        target.setWritable(true);
        target.delete();
        if (!tmp.renameTo(target) || !target.setWritable(false, false)) throw new IOException("Cannot install " + target);
        return target;
    }
}
