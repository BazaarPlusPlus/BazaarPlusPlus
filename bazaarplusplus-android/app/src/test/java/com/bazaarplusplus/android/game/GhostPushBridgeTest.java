package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import android.app.Activity;
import android.app.Application;
import android.content.Context;

import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;

public final class GhostPushBridgeTest {
    @Rule
    public final TemporaryFolder tmp = new TemporaryFolder();
    @Test
    public void onGameResumedCancelsNotificationUsingHostApplicationContext() {
        List<String> hostLookups = new ArrayList<>();
        Application host = new Application() {
            @Override
            public Object getSystemService(String name) {
                hostLookups.add(name);
                return null;
            }
        };
        Application.ActivityLifecycleCallbacks callbacks = GhostPushBridge.lifecycleCallbacks();
        Activity game = new GameActivity();
        Activity other = new Activity();

        GhostPushBridge.setAppContextForTest(host);
        try {
            callbacks.onActivityResumed(other);
            assertFalse(GhostPushBridge.isGameForegroundForTest());
            assertTrue(hostLookups.isEmpty());

            callbacks.onActivityResumed(game);
            assertTrue(GhostPushBridge.isGameForegroundForTest());
            assertEquals(1, hostLookups.size());
            assertEquals(Context.NOTIFICATION_SERVICE, hostLookups.get(0));

            callbacks.onActivityPaused(other);
            assertTrue(GhostPushBridge.isGameForegroundForTest());

            callbacks.onActivityPaused(game);
            assertFalse(GhostPushBridge.isGameForegroundForTest());

            callbacks.onActivityResumed(game);
            assertTrue(GhostPushBridge.isGameForegroundForTest());
            assertEquals(2, hostLookups.size());

            callbacks.onActivityStopped(game);
            assertFalse(GhostPushBridge.isGameForegroundForTest());
        } finally {
            callbacks.onActivityDestroyed(game);
            GhostPushBridge.setAppContextForTest(null);
        }
    }

    @Test
    public void onGameResumedSwallowsNotificationServiceSecurityException() {
        Application host = new Application() {
            @Override
            public Object getSystemService(String name) {
                throw new SecurityException(
                        "Caller com.bazaarplusplus.android.dev cannot post for pkg com.tempogames.thebazaar");
            }
        };
        Application.ActivityLifecycleCallbacks callbacks = GhostPushBridge.lifecycleCallbacks();
        Activity game = new GameActivity();

        GhostPushBridge.setAppContextForTest(host);
        try {
            callbacks.onActivityResumed(game);
            assertTrue(GhostPushBridge.isGameForegroundForTest());
        } finally {
            callbacks.onActivityDestroyed(game);
            GhostPushBridge.setAppContextForTest(null);
        }
    }

    @Test
    public void onGameResumedHandlesNullHostContextWithoutThrowing() {
        Application.ActivityLifecycleCallbacks callbacks = GhostPushBridge.lifecycleCallbacks();
        Activity game = new GameActivity();

        GhostPushBridge.setAppContextForTest(null);
        try {
            callbacks.onActivityResumed(game);
            assertTrue(GhostPushBridge.isGameForegroundForTest());
        } finally {
            callbacks.onActivityDestroyed(game);
            GhostPushBridge.setAppContextForTest(null);
        }
    }

    @Test
    public void runScheduledPollNeverMutatesCallerOsStopFlagAndReleasesPollMutex() throws Exception {
        final String token = "bppp1.1111111111111111111111111111111111111111111";
        final String gen = "gen1111111111111111111";
        final String cur0 = "p1.0.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        final String cur5 = "p1.5.BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

        GhostPushStoreTest.TestSecretBox box = new GhostPushStoreTest.TestSecretBox();
        GhostPushStore store = new GhostPushStore(tmp.newFolder("bridge-poll-store"), box);
        GhostPushCoordinatorTest.FakeHost host = new GhostPushCoordinatorTest.FakeHost();
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        host.foreground = false;
        long now = System.currentTimeMillis();
        host.nowMs = now;
        host.handler = (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(
                200,
                "{\"poll_token\":\"" + token + "\",\"generation\":\"" + gen
                        + "\",\"registration_version\":1,\"expires_at_ms\":" + (now + 86_400_000L)
                        + ",\"poll_interval_seconds\":900,\"initial_cursor\":\"" + cur0 + "\"}");

        GhostPushCoordinator coord = new GhostPushCoordinator(store, host);
        coord.ensureLoadedOnWriter(now);
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "9001", "tok-9001", "sdk", null, null, now);
        coord.setEnabledOnWriter(true, false, now);

        GhostPushBridge.setCoordinatorForTest(coord);
        try {
            // 1. Normal 200 completion: reschedule == false AND caller's osStopped remains false
            //    so GhostInboxPollJobService invokes jobFinished(params, false).
            AtomicBoolean osStopped1 = new AtomicBoolean(false);
            boolean reschedule1 = GhostPushBridge.runScheduledPoll(
                    null,
                    (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(
                            200,
                            "{\"latest\":null,\"next_cursor\":\"" + cur5 + "\",\"has_more\":false}"),
                    osStopped1);
            GhostPushBridge.flushWriterForTest();
            assertFalse(reschedule1);
            assertFalse("runScheduledPoll must never mutate caller osStopped on normal completion",
                    osStopped1.get());
            assertEquals(cur5, store.loadState().state.cursor);

            // 2. Retryable 503 completion: reschedule == true AND caller's osStopped remains false
            //    so GhostInboxPollJobService invokes jobFinished(params, true).
            AtomicBoolean osStopped2 = new AtomicBoolean(false);
            boolean reschedule2 = GhostPushBridge.runScheduledPoll(
                    null,
                    (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(503, ""),
                    osStopped2);
            GhostPushBridge.flushWriterForTest();
            assertTrue(reschedule2);
            assertFalse("runScheduledPoll must never mutate caller osStopped on retryable error",
                    osStopped2.get());

            // 3. True OS onStopJob (osStopped flips to true mid-request): aborts without committing
            //    cursor/notification, leaves osStopped == true, and releases pollOpInFlight on WRITER.
            AtomicBoolean osStopped3 = new AtomicBoolean(false);
            GhostPushBridge.runScheduledPoll(
                    null,
                    (m, u, b, body, s) -> {
                        osStopped3.set(true);
                        return new GhostPollEngine.HttpResponse(
                                200,
                                "{\"latest\":{\"id\":\"locAAAAAAAAAAAAAAAAAAA\",\"seq\":9,\"created_at_ms\":"
                                        + now + ",\"expires_at_ms\":" + (now + 600_000L)
                                        + "},\"next_cursor\":\"p1.9.CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC\",\"has_more\":false}");
                    },
                    osStopped3);
            GhostPushBridge.flushWriterForTest();
            assertTrue(osStopped3.get());
            assertEquals("OS-stopped poll must not advance cursor", cur5, store.loadState().state.cursor);
            assertTrue("OS-stopped poll must not post notification", host.postedTaps.isEmpty());

            // 4. Disabled state (snapshot == null): reschedule == false AND osStopped remains false.
            host.handler = (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(204, "");
            coord.setEnabledOnWriter(false, false, now + 1000L);
            AtomicBoolean osStopped4 = new AtomicBoolean(false);
            boolean reschedule4 = GhostPushBridge.runScheduledPoll(
                    null,
                    (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(200, "{}"),
                    osStopped4);
            GhostPushBridge.flushWriterForTest();
            assertFalse(reschedule4);
            assertFalse("runScheduledPoll must never mutate caller osStopped when grant is inactive",
                    osStopped4.get());
        } finally {
            GhostPushBridge.setCoordinatorForTest(null);
        }
    }
}
