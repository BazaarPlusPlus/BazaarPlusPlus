package com.bazaarplusplus.android.release;

import com.bazaarplusplus.android.io.AtomicFiles;
import com.bazaarplusplus.android.payload.ManagedPayloadStaging;

import java.io.File;
import java.io.IOException;
import java.util.Objects;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.function.Function;
import java.util.function.Predicate;
import java.util.function.Supplier;

public final class ReleaseCache {
    private static final ConcurrentHashMap<String, FutureTask<ManifestState>> REFRESHES = new ConcurrentHashMap<>();
    static final int MAX_DOCUMENT = 1 << 20;

    public static final class ManifestState {
        public final PlatformManifest manifest;
        public final boolean fromCache;
        public final String networkError;

        ManifestState(PlatformManifest manifest, boolean fromCache, String networkError) {
            this.manifest = manifest;
            this.fromCache = fromCache;
            this.networkError = networkError;
        }

        @Override
        public String toString() {
            if (manifest == null) return "unavailable (" + networkError + ")";
            return manifest.version + (fromCache ? " from cache (" + networkError + ")" : "");
        }
    }

    private final File dir;
    private final ReleaseOrigin origin;
    private final Function<String, Download.Source> network;
    private final Supplier<PlatformManifest> carried;

    public ReleaseCache(File dir, ReleaseOrigin origin, Function<String, Download.Source> network,
            Supplier<PlatformManifest> carried) {
        this.dir = dir;
        this.origin = origin;
        this.network = network;
        this.carried = carried;
    }

    public ManifestState launchManifest(Predicate<PlatformManifest> admitsInstalled) throws IOException {
        return launchManifest(2500, admitsInstalled);
    }

    ManifestState launchManifest(long budgetMs, Predicate<PlatformManifest> admitsInstalled) throws IOException {
        Objects.requireNonNull(admitsInstalled, "admitsInstalled");
        String key = new File(dir, "manifest.json").getAbsolutePath() + '\0' + origin.base;
        FutureTask<ManifestState> candidate = new FutureTask<>(this::manifest);
        FutureTask<ManifestState> refresh = REFRESHES.putIfAbsent(key, candidate);
        if (refresh == null) {
            refresh = candidate;
            Thread worker = new Thread(() -> {
                try {
                    candidate.run();
                } finally {
                    REFRESHES.remove(key, candidate);
                }
            }, "bpp-manifest");
            worker.setDaemon(true);
            worker.start();
        }
        ManifestState local = null;
        try {
            try {
                return refresh.get(budgetMs, TimeUnit.MILLISECONDS);
            } catch (TimeoutException e) {
                local = fallback("refresh in progress");
                // After a game update only the in-flight refresh may have the matching adaptation.
                if (local.manifest != null && admitsInstalled.test(local.manifest)) return local;
                return refresh.get();
            }
        } catch (InterruptedException e) {
            try {
                // Read the disk fallback before restoring the flag so NIO can open the cache.
                return refreshFailed(local, e);
            } finally {
                Thread.currentThread().interrupt();
            }
        } catch (ExecutionException e) {
            return refreshFailed(local, e.getCause());
        }
    }

    private ManifestState refreshFailed(ManifestState local, Throwable cause) throws IOException {
        if (local == null) local = fallback(cause.toString());
        if (local.manifest != null) {
            return new ManifestState(local.manifest, true, cause.toString());
        }
        throw new IOException(cause);
    }

    public ManifestState manifest() {
        File cache = new File(dir, "manifest.json");
        try {
            String text = Download.text(network.apply(origin.manifestUrl()), MAX_DOCUMENT);
            PlatformManifest manifest = PlatformManifest.decode(text, origin);
            AtomicFiles.writeUtf8(cache, text);
            return new ManifestState(manifest, false, null);
        } catch (IOException | MalformedReleaseException e) {
            return fallback(e.getMessage());
        }
    }

    private ManifestState fallback(String error) {
        File cache = new File(dir, "manifest.json");
        PlatformManifest last = null;
        String cached = AtomicFiles.readUtf8(cache);
        if (cached != null) {
            try {
                last = PlatformManifest.decode(cached, origin);
            } catch (MalformedReleaseException e) {
            }
        }
        PlatformManifest carriedRelease = carried.get();
        // An APK updated offline can carry a newer release than the cache.
        PlatformManifest best = last == null ? carriedRelease
                : carriedRelease == null || ManagedPayloadStaging.compareVersions(last.version, carriedRelease.version) >= 0
                        ? last : carriedRelease;
        return best != null ? new ManifestState(best, true, error) : new ManifestState(null, false, error);
    }
}
