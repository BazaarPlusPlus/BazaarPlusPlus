package com.bazaarplusplus.android.release;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import org.json.JSONObject;
import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.Function;

public class ReleaseCacheTest {
    @Rule public TemporaryFolder tmp = new TemporaryFolder();

    final Map<String, String> served = new HashMap<>();
    final Function<String, Download.Source> network = url -> () -> {
        String body = served.get(url);
        if (body == null) throw new IOException("HTTP 404 for " + url);
        return new ByteArrayInputStream(body.getBytes(StandardCharsets.UTF_8));
    };

    PlatformManifest carried;

    ReleaseCache cache() {
        return new ReleaseCache(tmp.getRoot(), ReleaseOrigin.PUBLIC, network, () -> carried);
    }

    static PlatformManifest carriedFixture() throws Exception {
        return PlatformManifest.decodeCarried(new String(java.nio.file.Files.readAllBytes(
                new java.io.File("../../release/fixtures/android-carried-release.json").toPath()), StandardCharsets.UTF_8),
                ReleaseOrigin.PUBLIC);
    }

    @Test
    public void aNewInstallWithNoNetworkUsesTheCarriedRelease() throws Exception {
        carried = carriedFixture();
        ReleaseCache.ManifestState state = cache().manifest();
        assertEquals("3.1.2", state.manifest.version);
        assertNull("a carried release cannot name its own APK", state.manifest.app);
        assertTrue(state.fromCache);
    }

    @Test
    public void theNewerOfTheCacheAndTheCarriedReleaseWinsOffline() throws Exception {
        String fixture = PlatformManifestTest.fixture();
        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), fixture);
        cache().manifest();
        served.clear();
        carried = carriedFixture();
        assertNotNull("the same version keeps the read manifest, which names the APK", cache().manifest().manifest.app);
    }

    @Test
    public void aFetchedManifestWinsOverTheCarriedRelease() throws Exception {
        carried = carriedFixture();
        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), PlatformManifestTest.fixture());
        ReleaseCache.ManifestState state = cache().manifest();
        assertFalse(state.fromCache);
        assertNotNull(state.manifest.app);
    }

    @Test
    public void aDecodedManifestIsCachedForOfflineUse() throws Exception {
        String fixture = PlatformManifestTest.fixture();
        String version = new JSONObject(fixture).getString("version");
        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), fixture);
        ReleaseCache.ManifestState online = cache().manifest();
        assertEquals(version, online.manifest.version);
        assertFalse(online.fromCache);

        served.clear();
        ReleaseCache.ManifestState offline = cache().manifest();
        assertEquals(version, offline.manifest.version);
        assertTrue(offline.fromCache);

        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), "{\"version\": \"broken\"}");
        ReleaseCache.ManifestState malformed = cache().manifest();
        assertTrue("a malformed manifest does not replace the last verified one", malformed.fromCache);
        assertEquals(version, malformed.manifest.version);
    }

    @Test
    public void aCacheWithoutAdaptationsGivesWayToTheCarriedRelease() throws Exception {
        JSONObject older = new JSONObject(PlatformManifestTest.fixture());
        PlatformManifestTest.record(older).remove("adaptations");
        com.bazaarplusplus.android.io.AtomicFiles.writeUtf8(new java.io.File(tmp.getRoot(), "manifest.json"),
                older.toString());
        assertNull("no carried release, nothing", cache().manifest().manifest);

        carried = carriedFixture();
        ReleaseCache.ManifestState state = cache().manifest();
        assertTrue(state.fromCache);
        assertNull("the carried release, which names no APK", state.manifest.app);
        assertEquals(2, state.manifest.adaptations.size());
    }

    @Test(timeout = 5000)
    public void slowRefreshReturnsCarriedThenFillsCache() throws Exception {
        carried = carriedFixture();
        String fixture = PlatformManifestTest.fixture();
        CountDownLatch release = new CountDownLatch(1);
        ReleaseCache slow = new ReleaseCache(tmp.getRoot(), ReleaseOrigin.PUBLIC, url -> () -> {
            try {
                release.await();
            } catch (InterruptedException e) {
                throw new IOException(e);
            }
            return new ByteArrayInputStream(fixture.getBytes(StandardCharsets.UTF_8));
        }, () -> carried);
        try {
            assertNull(slow.launchManifest(10, manifest -> true).manifest.app);
        } finally {
            release.countDown();
        }
        while (!new java.io.File(tmp.getRoot(), "manifest.json").exists()) Thread.sleep(5);
        assertNotNull(cache().manifest().manifest.app);
    }

    @Test(timeout = 5000)
    public void interruptBeforeTimeoutReadsDiskCacheAndRestoresInterrupt() throws Exception {
        assertInterruptedFallback(true);
    }

    @Test(timeout = 5000)
    public void interruptAfterTimeoutKeepsStaleCacheAndRestoresInterrupt() throws Exception {
        assertInterruptedFallback(false);
    }

    private void assertInterruptedFallback(boolean beforeTimeout) throws Exception {
        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), PlatformManifestTest.fixture());
        assertFalse(cache().manifest().fromCache);
        Thread caller = Thread.currentThread();
        CountDownLatch release = new CountDownLatch(1);
        ReleaseCache slow = new ReleaseCache(tmp.getRoot(), ReleaseOrigin.PUBLIC, url -> () -> {
            if (beforeTimeout) caller.interrupt();
            try {
                release.await();
            } catch (InterruptedException e) {
                throw new IOException(e);
            }
            throw new IOException("offline");
        }, () -> {
            assertFalse("fallback reads must run before interrupt restoration", Thread.currentThread().isInterrupted());
            return null;
        });
        try {
            ReleaseCache.ManifestState result = slow.launchManifest(beforeTimeout ? 2500 : 0, manifest -> {
                assertFalse(beforeTimeout);
                caller.interrupt();
                return false;
            });
            assertTrue(Thread.interrupted());
            assertTrue(result.fromCache);
            assertNotNull(result.manifest.app);
        } finally {
            Thread.interrupted();
            release.countDown();
        }
    }

    private ReleaseCache.ManifestState launchWithStaleCache(Download.Source response) throws Exception {
        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), PlatformManifestTest.fixture());
        assertFalse(cache().manifest().fromCache);
        CountDownLatch timedOut = new CountDownLatch(1);
        ReleaseCache slow = new ReleaseCache(tmp.getRoot(), ReleaseOrigin.PUBLIC, url -> () -> {
            try {
                timedOut.await();
            } catch (InterruptedException e) {
                throw new IOException(e);
            }
            return response.open();
        }, () -> null);
        try {
            return slow.launchManifest(10, manifest -> {
                timedOut.countDown();
                return false;
            });
        } finally {
            timedOut.countDown();
        }
    }

    @Test(timeout = 5000)
    public void staleCacheWaitsForTheRefreshBeyondTheBudget() throws Exception {
        ReleaseCache.ManifestState result = launchWithStaleCache(network.apply(ReleaseOrigin.PUBLIC.manifestUrl()));
        assertFalse(result.fromCache);
        assertNotNull(result.manifest);
    }

    @Test(timeout = 5000)
    public void staleCacheStillExplainsTheBlockedLaunchWhenOffline() throws Exception {
        ReleaseCache.ManifestState result = launchWithStaleCache(() -> { throw new IOException("offline"); });
        assertTrue(result.fromCache);
        assertNotNull(result.manifest);
        assertEquals("offline", result.networkError);
    }

    @Test(timeout = 5000)
    public void exceptionalRefreshRetainsTheStaleCacheForDiagnostics() throws Exception {
        ReleaseCache.ManifestState result = launchWithStaleCache(() -> { throw new IllegalStateException("failed"); });
        assertTrue(result.fromCache);
        assertNotNull(result.manifest);
        assertTrue(result.networkError.contains("failed"));
    }

    @Test
    public void manifestWriteLeavesAnotherWritersTemporaryFileUntouched() throws Exception {
        java.io.File other = tmp.newFile("manifest.json.tmp");
        java.nio.file.Files.write(other.toPath(), "another writer".getBytes(StandardCharsets.UTF_8));
        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), PlatformManifestTest.fixture());
        assertFalse(cache().manifest().fromCache);
        assertEquals("another writer", new String(java.nio.file.Files.readAllBytes(other.toPath()), StandardCharsets.UTF_8));
    }

    @Test(timeout = 5000)
    public void overlappingLaunchesShareOneDaemonFetchAcrossCacheInstances() throws Exception {
        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), PlatformManifestTest.fixture());
        assertFalse(cache().manifest().fromCache);
        CountDownLatch started = new CountDownLatch(1);
        CountDownLatch release = new CountDownLatch(1);
        AtomicInteger requests = new AtomicInteger();
        Function<String, Download.Source> slow = url -> () -> {
            requests.incrementAndGet();
            assertTrue(Thread.currentThread().isDaemon());
            started.countDown();
            try {
                release.await();
            } catch (InterruptedException e) {
                throw new IOException(e);
            }
            throw new IOException("offline");
        };
        ReleaseCache first = new ReleaseCache(tmp.getRoot(), ReleaseOrigin.PUBLIC, slow, () -> carried);
        ReleaseCache retry = new ReleaseCache(tmp.getRoot(), new ReleaseOrigin(ReleaseOrigin.PUBLIC.base), slow,
                () -> carried);
        try {
            ReleaseCache.ManifestState local = first.launchManifest(10, manifest -> true);
            assertTrue(local.fromCache);
            assertEquals("refresh in progress", local.networkError);
            started.await();
            assertTrue(retry.launchManifest(100, manifest -> true).fromCache);
            assertEquals(1, requests.get());
        } finally {
            release.countDown();
        }
    }

    @Test(timeout = 5000)
    public void timeoutWithoutValidFallbackStillUsesTheOriginalRequest() throws Exception {
        com.bazaarplusplus.android.io.AtomicFiles.writeUtf8(new java.io.File(tmp.getRoot(), "manifest.json"), "{}");
        served.put(ReleaseOrigin.PUBLIC.manifestUrl(), PlatformManifestTest.fixture());
        CountDownLatch fallbackRead = new CountDownLatch(1);
        ReleaseCache cache = new ReleaseCache(tmp.getRoot(), ReleaseOrigin.PUBLIC, url -> () -> {
            try {
                fallbackRead.await();
            } catch (InterruptedException e) {
                throw new IOException(e);
            }
            return network.apply(url).open();
        }, () -> {
            fallbackRead.countDown();
            return null;
        });
        ReleaseCache.ManifestState result;
        try {
            result = cache.launchManifest(0, manifest -> true);
        } finally {
            fallbackRead.countDown();
        }
        assertFalse(result.fromCache);
        assertNotNull(result.manifest.app);
    }

    @Test
    public void noNetworkAndNoCacheIsUnavailable() {
        ReleaseCache.ManifestState state = cache().manifest();
        assertNull(state.manifest);
    }
}
