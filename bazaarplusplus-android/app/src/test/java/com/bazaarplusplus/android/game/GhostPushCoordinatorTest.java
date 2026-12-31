package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import org.json.JSONObject;
import org.junit.Before;
import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Deque;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;

public final class GhostPushCoordinatorTest {
    private static final String TOKEN_1 = "bppp1.1111111111111111111111111111111111111111111";
    private static final String TOKEN_2 = "bppp1.2222222222222222222222222222222222222222222";
    private static final String GEN_1 = "gen1111111111111111111";
    private static final String GEN_2 = "gen2222222222222222222";
    private static final String CUR_0 = "p1.0.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static final String CUR_5 = "p1.5.BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private static final String CUR_9 = "p1.9.CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
    private static final String LOC_A = "locAAAAAAAAAAAAAAAAAAA";
    private static final long NOW = 1_785_628_800_000L;
    private static final long THIRTY_DAYS_MS = 30L * 24L * 60L * 60L * 1000L;

    @Rule
    public final TemporaryFolder tmp = new TemporaryFolder();

    private GhostPushStoreTest.TestSecretBox box;
    private GhostPushStore store;
    private FakeHost host;
    private GhostPushCoordinator coord;

    static final class RecordedRequest {
        final String method;
        final String url;
        final String body;

        RecordedRequest(String method, String url, String body) {
            this.method = method;
            this.url = url;
            this.body = body;
        }
    }

    static class FakeHost implements GhostPushCoordinator.Host {
        long nowMs = NOW;
        boolean foreground = true;
        int permission = GhostPushBridge.PERM_UNKNOWN;
        boolean permissionRequested;
        boolean canPost = true;
        boolean postNotificationSucceeds = true;
        boolean postNotificationThrows;
        boolean jobScheduled;
        int scheduledInterval;
        int cancelNotificationCount;
        final List<String> postedTaps = new ArrayList<>();
        final List<RecordedRequest> requests = new ArrayList<>();
        final Deque<Runnable> pendingNetwork = new ArrayDeque<>();
        final Deque<Runnable> pendingDelayed = new ArrayDeque<>();
        boolean manualNetworkQueue;
        GhostPollEngine.Transport handler = (m, u, b, body, s) ->
                new GhostPollEngine.HttpResponse(500, "");

        @Override
        public long currentTimeMillis() {
            return nowMs;
        }

        @Override
        public boolean isGameForeground() {
            return foreground;
        }

        @Override
        public int permissionState() {
            return permission;
        }

        @Override
        public boolean requestPermission() {
            permissionRequested = true;
            return true;
        }

        @Override
        public boolean canPostNotifications() {
            return canPost && permission == GhostPushBridge.PERM_AUTHORIZED;
        }

        @Override
        public boolean schedulePeriodicJob(int intervalSeconds) {
            jobScheduled = true;
            scheduledInterval = intervalSeconds;
            return true;
        }

        @Override
        public void cancelScheduledJob() {
            jobScheduled = false;
        }

        @Override
        public void cancelActiveNotification() {
            cancelNotificationCount++;
        }

        @Override
        public boolean postNotification(String tapId) {
            if (postNotificationThrows) throw new RuntimeException("simulated notify failure");
            if (!postNotificationSucceeds) return false;
            postedTaps.add(tapId);
            return true;
        }

        @Override
        public String pollOrigin() {
            return "https://mod-api-v6.bazaarplusplus.com";
        }

        @Override
        public GhostPollEngine.Transport createTransport() {
            return (method, url, bearerToken, jsonBody, stopped) -> {
                requests.add(new RecordedRequest(method, url, jsonBody));
                return handler.request(method, url, bearerToken, jsonBody, stopped);
            };
        }

        @Override
        public void runNetwork(Runnable task) {
            if (manualNetworkQueue) {
                pendingNetwork.add(task);
            } else {
                task.run();
                drainImmediateWriterTasks();
            }
        }

        @Override
        public void scheduleWriterDelayed(Runnable task, long delayMs) {
            if (delayMs <= 0L && !manualNetworkQueue) {
                task.run();
            } else {
                pendingDelayed.add(task);
            }
        }

        void drainAllQueues() {
            int guard = 0;
            while ((!pendingNetwork.isEmpty() || !pendingDelayed.isEmpty()) && guard++ < 50) {
                while (!pendingNetwork.isEmpty()) {
                    pendingNetwork.removeFirst().run();
                }
                while (!pendingDelayed.isEmpty()) {
                    pendingDelayed.removeFirst().run();
                }
            }
        }

        private void drainImmediateWriterTasks() {
            int guard = 0;
            while (!pendingDelayed.isEmpty() && guard++ < 20) {
                pendingDelayed.removeFirst().run();
            }
        }
    }

    @Before
    public void setUp() throws Exception {
        box = new GhostPushStoreTest.TestSecretBox();
        store = new GhostPushStore(tmp.newFolder("coord-store"), box);
        host = new FakeHost();
        coord = new GhostPushCoordinator(store, host);
        coord.ensureLoadedOnWriter(NOW);
    }

    private static GhostPollEngine.HttpResponse okRegisterResponse(String token, String gen, int ver, long exp, String cursor) {
        return new GhostPollEngine.HttpResponse(
                200,
                "{\"poll_token\":\"" + token + "\",\"generation\":\"" + gen
                        + "\",\"registration_version\":" + ver + ",\"expires_at_ms\":" + exp
                        + ",\"poll_interval_seconds\":900,\"initial_cursor\":\"" + cursor + "\"}");
    }

    @Test
    public void singleTapEnablePromptsPermissionAndAutoRegistersOnGrant() throws Exception {
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1001", "tok-1001", "sdk", null, null, NOW);
        assertEquals(GhostPushCoordinator.UI_DISABLED,
                coord.computeUiState("1001", host.permission, NOW));

        host.handler = (m, u, b, body, s) ->
                okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);

        // Player taps toggle once -> prompts OS permission, shows Enabling, zero HTTP before grant.
        coord.setEnabledOnWriter(true, false, NOW);
        assertTrue(host.permissionRequested);
        assertEquals(0, host.requests.size());
        assertEquals(GhostPushCoordinator.UI_ENABLING,
                coord.computeUiState("1001", host.permission, NOW));

        // Player taps Allow on OS dialog -> Java automatically completes POST /push/poll/register!
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        coord.onPermissionResultOnWriter(NOW + 1500L);

        assertEquals(1, host.requests.size());
        assertEquals("POST", host.requests.get(0).method);
        assertTrue(host.jobScheduled);
        assertEquals(GhostPushCoordinator.UI_ENABLED,
                coord.computeUiState("1001", host.permission, NOW + 1500L));
    }

    @Test
    public void inFlightAccountSwitchOrDisableDeterministicDeviceRevokeWithoutVersionGuessing() throws Exception {
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        host.manualNetworkQueue = true;

        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "acctA", "tokA", "sdk", null, null, NOW);
        host.handler = (m, u, b, body, s) -> {
            if ("POST".equals(m)) {
                return okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
            }
            assertEquals("DELETE", m);
            try {
                JSONObject del = new JSONObject(body);
                assertEquals(GEN_1, del.getString("generation"));
                assertTrue(del.getString("revoke_secret").length() >= 32);
            } catch (Exception e) {
                throw new AssertionError(e);
            }
            return new GhostPollEngine.HttpResponse(204, "");
        };

        // Start enabling on acctA; network POST is now in flight.
        coord.setEnabledOnWriter(true, false, NOW);
        assertEquals(1, host.pendingNetwork.size());

        // Before POST finishes, user switches to acctB!
        // Use manualNetworkQueue without cancelling the mock response so we simulate server having
        // already processed POST 200 right as user switched accounts.
        host.handler = (m, u, b, body, s) -> {
            // Even if stopped flag was set, test server response arriving at writer.
            if ("POST".equals(m)) {
                return okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
            }
            return new GhostPollEngine.HttpResponse(204, "");
        };
        // Simulate POST completing right after session switched:
        Runnable postTask = host.pendingNetwork.removeFirst();
        // Reset stopped inside coordinator test by switching account AFTER network returns to writer queue:
        postTask.run(); // POST 200 landed in pendingDelayed writer callback!
        assertEquals(1, host.pendingDelayed.size());

        // Account switches to acctB BEFORE writer processes the POST 200 callback!
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "acctB", "tokB", "sdk", null, null, NOW + 100L);

        // Now drain writer + network: writer sees stale opEpoch/account, NEVER schedules job for acctA,
        // and immediately dispatches DELETE /push/poll/register with the exact revoke_secret!
        host.drainAllQueues();

        assertFalse(host.jobScheduled);
        assertEquals(2, host.requests.size());
        assertEquals("POST", host.requests.get(0).method);
        assertEquals("DELETE", host.requests.get(1).method);
        assertEquals(GhostPushCoordinator.UI_DISABLED,
                coord.computeUiState("acctB", host.permission, NOW + 200L));
        assertTrue(store.loadState().state.isCompletelyEmpty());
    }

    @Test
    public void conflictFlowTransitionsToConflictUiAndAutoReplacesOnNextEnable() throws Exception {
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1002", "tok-1002", "sdk", null, null, NOW);

        host.handler = (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(
                409,
                "{\"error\":{\"code\":\"push_device_conflict\",\"details\":{\"reason\":\"other_device_active\"}}}");
        coord.setEnabledOnWriter(true, false, NOW);
        assertEquals(GhostPushCoordinator.UI_CONFLICT_OTHER_DEVICE,
                coord.computeUiState("1002", host.permission, NOW));

        // Toggling ON again sends replace:true and activates cleanly.
        host.handler = (m, u, b, body, s) -> {
            try {
                assertTrue(new JSONObject(body).getBoolean("replace"));
            } catch (Exception e) {
                throw new AssertionError(e);
            }
            return okRegisterResponse(TOKEN_2, GEN_2, 2, NOW + THIRTY_DAYS_MS, CUR_0);
        };
        coord.setEnabledOnWriter(true, false, NOW + 1000L);
        assertEquals(GhostPushCoordinator.UI_ENABLED,
                coord.computeUiState("1002", host.permission, NOW + 1000L));
        assertTrue(host.jobScheduled);
    }

    @Test
    public void renewalPreservesValidCursorAndStaleRenewalInvalidatesGrant() throws Exception {
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1003", "tok-1003", "sdk", null, null, NOW);
        host.handler = (m, u, b, body, s) ->
                okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
        coord.setEnabledOnWriter(true, false, NOW);

        // Advance cursor via background poll to CUR_5.
        host.foreground = false;
        GhostPushStore.StoredState snap = coord.readPollableSnapshotOnWriter(NOW + 1000L);
        assertNotNull(snap);
        GhostPollEngine.PollRunResult pollOk = new GhostPollEngine.PollRunResult(
                GhostPollEngine.OutcomeKind.OK,
                CUR_5,
                new GhostPollEngine.CandidateItem(LOC_A, 5L, NOW + 500L, NOW + 600_000L),
                false,
                1,
                200);
        assertFalse(coord.commitPollResultOnWriter(snap, pollOk, NOW + 1000L, new AtomicBoolean(false)));
        assertEquals(CUR_5, store.loadState().state.cursor);
        assertEquals(1, host.postedTaps.size());

        // Advance clock into 7-day renewal window (25 days later): syncSession triggers renewal with expected_generation
        // and preserves CUR_5 instead of overwriting with CUR_9!
        long renewAt = NOW + 25L * 24L * 60L * 60L * 1000L;
        host.nowMs = renewAt;
        host.handler = (m, u, b, body, s) -> {
            try {
                assertEquals(GEN_1, new JSONObject(body).getString("expected_generation"));
            } catch (Exception e) {
                throw new AssertionError(e);
            }
            return okRegisterResponse(TOKEN_2, GEN_1, 2, renewAt + THIRTY_DAYS_MS, CUR_9);
        };
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1003", "tok-1003-fresh", "sdk", null, null, renewAt);
        GhostPushStore.StoredState renewed = store.loadState().state;
        assertEquals(TOKEN_2, renewed.pollToken);
        assertEquals(CUR_5, renewed.cursor);

        // Another 25 days later, server returns 409 stale_renewal (e.g. web unlinked) -> invalidates locally!
        long staleAt = renewAt + 25L * 24L * 60L * 60L * 1000L;
        host.nowMs = staleAt;
        host.handler = (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(
                409,
                "{\"error\":{\"code\":\"push_device_conflict\",\"details\":{\"reason\":\"stale_renewal\"}}}");
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1003", "tok-1003-fresh2", "sdk", null, null, staleAt);
        assertFalse(host.jobScheduled);
        assertEquals(GhostPushCoordinator.UI_DISABLED,
                coord.computeUiState("1003", host.permission, staleAt));
    }

    @Test
    public void failedPostNotificationNeverChargesDailyQuotaOrBurnsCursor() throws Exception {
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1004", "tok-1004", "sdk", null, null, NOW);
        host.handler = (m, u, b, body, s) ->
                okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
        coord.setEnabledOnWriter(true, false, NOW);

        host.foreground = false;
        host.postNotificationSucceeds = false;
        GhostPushStore.StoredState snap = coord.readPollableSnapshotOnWriter(NOW + 2000L);
        GhostPollEngine.PollRunResult poll = new GhostPollEngine.PollRunResult(
                GhostPollEngine.OutcomeKind.OK,
                CUR_5,
                new GhostPollEngine.CandidateItem(LOC_A, 5L, NOW + 1000L, NOW + 600_000L),
                false,
                1,
                200);
        assertFalse(coord.commitPollResultOnWriter(snap, poll, NOW + 2000L, new AtomicBoolean(false)));

        GhostPushStore.StoredState afterFail = store.loadState().state;
        assertEquals("Quota must not be charged when postNotification fails", 0, afterFail.quotaCount);
        assertEquals("Cursor must not advance past un-notified candidate on post failure", CUR_0, afterFail.cursor);
        assertNull(store.loadTap());

        // Once postNotification succeeds, quota increments to 1, cursor advances, and tap handoff works end-to-end.
        host.postNotificationSucceeds = true;
        GhostPushStore.StoredState snap2 = coord.readPollableSnapshotOnWriter(NOW + 3000L);
        assertFalse(coord.commitPollResultOnWriter(snap2, poll, NOW + 3000L, new AtomicBoolean(false)));

        GhostPushStore.StoredState afterOk = store.loadState().state;
        assertEquals(1, afterOk.quotaCount);
        assertEquals(CUR_5, afterOk.cursor);
        assertEquals(1, host.postedTaps.size());

        String tapId = host.postedTaps.get(0);
        assertNull(coord.peekTapJson(NOW + 3100L));
        assertTrue(coord.handleNotificationTapOnWriter(tapId, NOW + 3500L, true));
        assertFalse("Duplicate tap must be rejected",
                coord.handleNotificationTapOnWriter(tapId, NOW + 3600L, true));
        assertTrue(coord.consumePendingAutoLaunchOnWriter(NOW + 3700L));
        assertFalse("Cold auto-launch must consume only once",
                coord.consumePendingAutoLaunchOnWriter(NOW + 3800L));

        String peek = coord.peekTapJson(NOW + 3900L);
        assertNotNull(peek);
        assertEquals(LOC_A, new JSONObject(peek).getString("id"));

        // beginAckTap hides immediately before disk delete finishes.
        assertTrue(coord.beginAckTap(tapId));
        assertNull(coord.peekTapJson(NOW + 3950L));
        assertTrue(coord.ackTapOnWriter(tapId));
        assertNull(store.loadTap());
    }

    @Test
    public void cancelledInFlightInitialAndRenewalPostRevokePreStagedSecretWithoutResponse() throws Exception {
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        host.manualNetworkQueue = true;

        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "acct1", "tok1", "sdk", null, null, NOW);
        coord.setEnabledOnWriter(true, false, NOW);
        assertEquals(1, host.pendingNetwork.size());

        // Pre-staged secret must already be durably stored BEFORE network POST executes.
        GhostPushStore.StoredState stagedInitial = store.loadState().state;
        assertNotNull(stagedInitial.stagedRegisterRevoke);
        assertNull(stagedInitial.stagedRegisterRevoke.generation);

        // User switches account WHILE network POST is literally on the wire after server committed:
        // cancelInFlightIntent sets stopped=true mid-request, turning POST into STOPPED without parsing response!
        host.handler = (m, u, b, body, stopped) -> {
            if ("POST".equals(m)) {
                assertFalse(stopped.get());
                coord.syncSessionOnWriter(
                        GhostPushCoordinator.SessionKind.SIGNED_IN, "acct2", "tok2", "sdk", null, null, NOW + 50L);
                assertTrue(stopped.get());
                throw new java.io.IOException("interrupted mid-flight after server committed");
            }
            assertEquals("DELETE", m);
            try {
                JSONObject del = new JSONObject(body);
                assertFalse("Interrupted initial POST revoke must omit unknown generation",
                        del.has("generation"));
                assertEquals(stagedInitial.stagedRegisterRevoke.revokeSecret,
                        del.getString("revoke_secret"));
            } catch (Exception e) {
                throw new AssertionError(e);
            }
            return new GhostPollEngine.HttpResponse(204, "");
        };

        host.drainAllQueues();

        assertEquals(2, host.requests.size());
        assertEquals("POST", host.requests.get(0).method);
        assertEquals("DELETE", host.requests.get(1).method);
        assertTrue(store.loadState().state.isCompletelyEmpty());

        // Now test interrupted 7-day RENEWAL: both old secret AND newly staged renewal secret must be revoked!
        host.manualNetworkQueue = false;
        host.requests.clear();
        host.handler = (m, u, b, body, s) ->
                okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
        coord.setEnabledOnWriter(true, false, NOW + 100L);
        String oldSecret = store.loadState().state.revokeSecret;
        assertNotNull(oldSecret);

        long renewAt = NOW + 25L * 24L * 60L * 60L * 1000L;
        host.nowMs = renewAt;
        host.manualNetworkQueue = true;
        host.requests.clear();
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "acct2", "tok2-renew", "sdk", null, null, renewAt);
        assertEquals(1, host.pendingNetwork.size());
        String newStagedSecret = store.loadState().state.stagedRegisterRevoke.revokeSecret;
        assertNotNull(newStagedSecret);
        assertFalse(oldSecret.equals(newStagedSecret));

        List<String> revokedSecrets = new ArrayList<>();
        host.handler = (m, u, b, body, stopped) -> {
            if ("POST".equals(m)) {
                return new GhostPollEngine.HttpResponse(200, "{}");
            }
            try {
                revokedSecrets.add(new JSONObject(body).getString("revoke_secret"));
            } catch (Exception e) {
                throw new AssertionError(e);
            }
            return new GhostPollEngine.HttpResponse(204, "");
        };

        // Disable while renewal POST is still in flight!
        coord.setEnabledOnWriter(false, false, renewAt + 10L);
        host.drainAllQueues();

        assertEquals(2, revokedSecrets.size());
        assertTrue(revokedSecrets.contains(oldSecret));
        assertTrue(revokedSecrets.contains(newStagedSecret));
        assertTrue(store.loadState().state.pendingRevokes.isEmpty());
    }

    @Test
    public void disableRetriesTransientSaveFailureAndSignOutWhileUnloadedDeactivatesOnRecovery() {
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "acctPersist", "tokP", "sdk", null, null, NOW);
        host.handler = (m, u, b, body, s) -> {
            if ("POST".equals(m)) {
                return okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
            }
            return new GhostPollEngine.HttpResponse(503, "");
        };
        coord.setEnabledOnWriter(true, false, NOW);
        assertTrue(host.jobScheduled);

        // 1. Simulate transient Keystore write failure + offline network when disabling:
        box.throwTransientIo = true;
        coord.setEnabledOnWriter(false, false, NOW + 500L);
        assertFalse(host.jobScheduled);
        assertEquals(GhostPushCoordinator.UI_DISABLING,
                coord.computeUiState("acctPersist", host.permission, NOW + 500L));

        // Once Keystore write recovers and network comes back, reconcile persists deactivation & drains DELETE!
        box.throwTransientIo = false;
        host.handler = (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(204, "");
        host.nowMs = NOW + 10_000L;
        coord.reconcileOnWriter(NOW + 10_000L);
        assertEquals(GhostPushCoordinator.UI_DISABLED,
                coord.computeUiState("acctPersist", host.permission, NOW + 10_000L));
        assertEquals(GhostPushStore.STATUS_NONE, store.loadState().state.status);
        assertTrue(store.loadState().state.pendingRevokes.isEmpty());

        // 2. Re-enable, then simulate cold boot with transient Keystore read failure + SIGNED_OUT arriving before load:
        host.handler = (m, u, b, body, s) ->
                okRegisterResponse(TOKEN_2, GEN_2, 2, NOW + THIRTY_DAYS_MS, CUR_0);
        coord.setEnabledOnWriter(true, false, NOW + 11_000L);
        assertEquals(GhostPushStore.STATUS_ACTIVE, store.loadState().state.status);

        FakeHost bootHost = new FakeHost();
        bootHost.permission = GhostPushBridge.PERM_AUTHORIZED;
        List<String> bootDeletes = new ArrayList<>();
        bootHost.handler = (m, u, b, body, s) -> {
            if ("DELETE".equals(m)) bootDeletes.add(body);
            return new GhostPollEngine.HttpResponse(204, "");
        };
        box.throwTransientIo = true;
        GhostPushCoordinator bootCoord = new GhostPushCoordinator(store, bootHost);
        bootCoord.ensureLoadedOnWriter(NOW + 12_000L);
        assertFalse(bootCoord.snapshot().loaded);

        // User signs out while Keystore is still temporarily unreadable!
        bootCoord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_OUT, null, null, "sdk", null, null, NOW + 12_500L);
        assertFalse(bootHost.jobScheduled);

        // Keystore recovers: coordinator MUST replay the sign-out deactivation instead of scheduling polling!
        box.throwTransientIo = false;
        bootCoord.reconcileOnWriter(NOW + 18_000L);
        assertFalse("Signed-out boot recovery must never schedule background polling", bootHost.jobScheduled);
        assertEquals(1, bootDeletes.size());
        assertEquals(GhostPushStore.STATUS_NONE, store.loadState().state.status);
    }

    @Test
    public void backgroundPrecheckFalseAndPostExceptionPreserveCursorAndDisableKeepsSameAccountQuota() {
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "acctQ", "tokQ", "sdk", null, null, NOW);
        host.handler = (m, u, b, body, s) -> {
            if ("POST".equals(m)) {
                return okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
            }
            return new GhostPollEngine.HttpResponse(204, "");
        };
        coord.setEnabledOnWriter(true, false, NOW);

        host.foreground = false;
        GhostPollEngine.PollRunResult poll = new GhostPollEngine.PollRunResult(
                GhostPollEngine.OutcomeKind.OK,
                CUR_5,
                new GhostPollEngine.CandidateItem(LOC_A, 5L, NOW + 1000L, NOW + 600_000L),
                false,
                1,
                200);

        // 1. canPostNotifications() == false in background MUST NOT advance cursor past live candidate!
        host.canPost = false;
        GhostPushStore.StoredState snap1 = coord.readPollableSnapshotOnWriter(NOW + 1000L);
        assertFalse(coord.commitPollResultOnWriter(snap1, poll, NOW + 1000L, new AtomicBoolean(false)));
        assertEquals(CUR_0, store.loadState().state.cursor);
        assertEquals(0, store.loadState().state.quotaCount);

        // 2. postNotification throwing RuntimeException rolls back tap.json and preserves cursor!
        host.canPost = true;
        host.postNotificationThrows = true;
        GhostPushStore.StoredState snap2 = coord.readPollableSnapshotOnWriter(NOW + 2000L);
        assertFalse(coord.commitPollResultOnWriter(snap2, poll, NOW + 2000L, new AtomicBoolean(false)));
        assertEquals(CUR_0, store.loadState().state.cursor);
        assertNull("Thrown notification exception must roll back staged tap.json", store.loadTap());

        // 3. Normal delivery charges quota = 1; disabling and re-enabling on same account preserves quota = 1!
        host.postNotificationThrows = false;
        GhostPushStore.StoredState snap3 = coord.readPollableSnapshotOnWriter(NOW + 3000L);
        assertFalse(coord.commitPollResultOnWriter(snap3, poll, NOW + 3000L, new AtomicBoolean(false)));
        assertEquals(1, store.loadState().state.quotaCount);
        assertEquals(NOW + 3000L, store.loadState().state.lastNotifiedAtMs);

        coord.setEnabledOnWriter(false, false, NOW + 4000L);
        coord.setEnabledOnWriter(true, false, NOW + 5000L);
        GhostPushStore.StoredState reEnabled = store.loadState().state;
        assertEquals("Same-account disable/re-enable must preserve daily quota", 1, reEnabled.quotaCount);
        assertEquals(NOW + 3000L, reEnabled.lastNotifiedAtMs);
    }

    @Test
    public void retry401NeverDropsInDoubtSecretAndPollRenewalMutexAndCrossProcessDisablePending() throws Exception {
        host.permission = GhostPushBridge.PERM_AUTHORIZED;
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "acctR2", "tokR2", "sdk", null, null, NOW);

        // 1. P1 #2: First POST times out (in-doubt 503 after server committed secret1); retry POST gets 401!
        //    Client MUST revoke secret1 first (never overwriting or losing secret1 on retry 401!).
        List<String> postHashes = new ArrayList<>();
        List<String> deletedSecrets = new ArrayList<>();
        host.handler = (m, u, b, body, s) -> {
            try {
                JSONObject obj = new JSONObject(body);
                if ("POST".equals(m)) {
                    postHashes.add(obj.getString("revoke_hash"));
                    if (postHashes.size() == 1) {
                        return new GhostPollEngine.HttpResponse(503, "");
                    }
                    return new GhostPollEngine.HttpResponse(401, "{\"error\":{\"code\":\"invalid_game_token\"}}");
                }
                if ("DELETE".equals(m)) {
                    deletedSecrets.add(obj.getString("revoke_secret"));
                    return new GhostPollEngine.HttpResponse(204, "");
                }
            } catch (Exception e) {
                throw new AssertionError(e);
            }
            return new GhostPollEngine.HttpResponse(500, "");
        };
        coord.setEnabledOnWriter(true, false, NOW);
        // First POST returned 503; advance past backoff so reconcile drains DELETE(secret1) then retries POST #2 (401)!
        host.nowMs = NOW + 5_000L;
        coord.reconcileOnWriter(NOW + 5_000L);
        assertEquals("In-doubt first POST secret must be revoked before retry 401 clears second secret",
                1, deletedSecrets.size());
        assertEquals(postHashes.get(0), GhostPollEngine.sha256LowerHex(deletedSecrets.get(0)));
        assertEquals(2, postHashes.size());
        assertFalse("Retry POST must use a fresh secret rather than reusing in-doubt secret1",
                postHashes.get(0).equals(postHashes.get(1)));
        assertNull(store.loadState().state.stagedRegisterRevoke);
        assertTrue(store.loadState().state.pendingRevokes.isEmpty());

        // 2. P1 #3: Mutual exclusion between background poll and 7-day renewal:
        host.handler = (m, u, b, body, s) ->
                okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
        coord.setEnabledOnWriter(true, false, NOW + 6_000L);

        long renewAt = NOW + 25L * 24L * 60L * 60L * 1000L;
        host.nowMs = renewAt;
        AtomicBoolean pollStop = new AtomicBoolean(false);
        GhostPushStore.StoredState pollSnap = coord.beginPollSnapshotOnWriter(renewAt, pollStop);
        assertNotNull(pollSnap);
        // While poll is in flight, syncSession inside renewal window MUST wait rather than rotating token mid-poll!
        host.requests.clear();
        host.handler = (m, u, b, body, s) ->
                okRegisterResponse(TOKEN_2, GEN_1, 2, renewAt + THIRTY_DAYS_MS, CUR_0);
        coord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "acctR2", "tokR2-renew", "sdk", null, null, renewAt);
        assertEquals("Renewal POST must wait while background poll is in flight", 0, host.requests.size());

        // Once poll finishes and commits, renewal runs cleanly and rotates to TOKEN_2 without self-revoking!
        GhostPollEngine.PollRunResult emptyPoll = new GhostPollEngine.PollRunResult(
                GhostPollEngine.OutcomeKind.OK, CUR_0, null, false, 1, 200);
        coord.commitPollResultOnWriter(pollSnap, emptyPoll, renewAt + 100L, pollStop);
        assertEquals(1, host.requests.size());
        assertEquals("POST", host.requests.get(0).method);
        assertEquals(TOKEN_2, store.loadState().state.pollToken);
        assertEquals(GhostPushStore.STATUS_ACTIVE, store.loadState().state.status);

        // 3. P1 #6: If postNotification fails and foreground flips to true mid-call, cursor MUST NOT advance!
        host.foreground = false;
        host.handler = (m, u, b, body, s) -> new GhostPollEngine.HttpResponse(204, "");
        GhostPushCoordinator fgRaceCoord = new GhostPushCoordinator(store, new FakeHost() {
            {
                permission = GhostPushBridge.PERM_AUTHORIZED;
                foreground = false;
            }
            @Override
            public boolean postNotification(String tapId) {
                // Simulate user foregrounding app right as notification post fails!
                this.foreground = true;
                return false;
            }
        });
        GhostPushStore.StoredState raceSnap = fgRaceCoord.readPollableSnapshotOnWriter(renewAt + 500L);
        GhostPollEngine.PollRunResult candPoll = new GhostPollEngine.PollRunResult(
                GhostPollEngine.OutcomeKind.OK,
                CUR_5,
                new GhostPollEngine.CandidateItem(LOC_A, 5L, renewAt + 200L, renewAt + 600_000L),
                false,
                1,
                200);
        fgRaceCoord.commitPollResultOnWriter(raceSnap, candPoll, renewAt + 500L, new AtomicBoolean(false));
        assertEquals("Failed postNotification must never advance cursor even if foreground flips mid-call",
                CUR_0, store.loadState().state.cursor);

        // 4. P1 #4: Disable write failure (Keystore transient error) followed by IMMEDIATE PROCESS KILL
        //    must still deactivate and revoke on a brand-new cold-booted GhostPushCoordinator instance!
        box.throwTransientIo = true;
        coord.setEnabledOnWriter(false, false, renewAt + 1_000L);
        assertTrue("Durable disable.pending marker must exist even when Keystore encrypt fails",
                store.isDisablePending());

        // Simulate process exit & cold JobScheduler boot (sessionKind == UNAVAILABLE) once Keystore recovers:
        box.throwTransientIo = false;
        FakeHost coldBootHost = new FakeHost();
        coldBootHost.permission = GhostPushBridge.PERM_AUTHORIZED;
        List<String> coldBootRevokes = new ArrayList<>();
        coldBootHost.handler = (m, u, b, body, s) -> {
            if ("DELETE".equals(m)) coldBootRevokes.add(body);
            return new GhostPollEngine.HttpResponse(204, "");
        };
        GhostPushCoordinator coldBootCoord = new GhostPushCoordinator(store, coldBootHost);
        coldBootCoord.ensureLoadedOnWriter(renewAt + 2_000L);
        assertFalse("Cold boot after failed disable save must never reschedule job", coldBootHost.jobScheduled);
        assertEquals("Cold boot must drain revocation for deactivated grant", 1, coldBootRevokes.size());
        assertEquals(GhostPushStore.STATUS_NONE, store.loadState().state.status);
        assertFalse(store.isDisablePending());
    }

    @Test
    public void timedOutPollSnapshotNeverLeaksLockAndRepeatedDisableKeepsMarkerAndDelete404RetriesAndOldAckNeverDeletesNewTap() throws Exception {
        java.io.File customDir = java.nio.file.Files.createTempDirectory("bpp-r3-coord").toFile();
        try {
            GhostPushStoreTest.TestSecretBox r3Box = new GhostPushStoreTest.TestSecretBox();
            final boolean[] failDeleteTap = {false};
            GhostPushStore r3Store = new GhostPushStore(customDir, r3Box) {
                @Override
                boolean deleteTap() {
                    if (failDeleteTap[0]) return false;
                    return super.deleteTap();
                }
            };
            FakeHost r3Host = new FakeHost();
            r3Host.permission = GhostPushBridge.PERM_AUTHORIZED;
            GhostPushCoordinator r3Coord = new GhostPushCoordinator(r3Store, r3Host);

            r3Coord.syncSessionOnWriter(
                    GhostPushCoordinator.SessionKind.SIGNED_IN, "acctR3", "tokR3", "sdk", null, null, NOW);
            r3Host.handler = (m, u, b, body, s) ->
                    okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
            r3Coord.setEnabledOnWriter(true, false, NOW);

            // 1. R3 P1 #1: Caller times out waiting for beginPollSnapshotOnWriter (sets stopped=true and
            //    queues endPollOnWriter), then delayed beginPollSnapshotOnWriter runs on WRITER:
            //    must NOT wedge pollOpInFlight! Subsequent poll & renewal/revoke must still run!
            AtomicBoolean timedOutStop = new AtomicBoolean(true);
            assertNull("Stopped poll token must not acquire pollOpInFlight when delayed task runs",
                    r3Coord.beginPollSnapshotOnWriter(NOW + 100L, timedOutStop));
            r3Coord.endPollOnWriter(timedOutStop, NOW + 101L);

            // Also test case where beginPollSnapshotOnWriter ran just before caller timed out (stopped flips true after begin):
            AtomicBoolean lateTimeoutStop = new AtomicBoolean(false);
            assertNotNull(r3Coord.beginPollSnapshotOnWriter(NOW + 200L, lateTimeoutStop));
            lateTimeoutStop.set(true);
            // Even before endPollOnWriter runs, a new poll or reconcile sees activePollStopped.get()==true and self-heals!
            AtomicBoolean freshStop = new AtomicBoolean(false);
            GhostPushStore.StoredState freshSnap = r3Coord.beginPollSnapshotOnWriter(NOW + 300L, freshStop);
            assertNotNull("Next poll must not be wedged after prior poll timed out", freshSnap);
            r3Coord.endPollOnWriter(freshStop, NOW + 301L);

            // 2. R3 P2 #1: Old tap A deleteTap() fails, then new tap B posts -> retry of A must NEVER delete tap B!
            r3Host.foreground = false;
            GhostPollEngine.PollRunResult pollA = new GhostPollEngine.PollRunResult(
                    GhostPollEngine.OutcomeKind.OK,
                    CUR_5,
                    new GhostPollEngine.CandidateItem(LOC_A, 5L, NOW + 350L, NOW + 600_000L),
                    false,
                    1,
                    200);
            GhostPushStore.StoredState sA = r3Coord.readPollableSnapshotOnWriter(NOW + 400L);
            r3Coord.commitPollResultOnWriter(sA, pollA, NOW + 400L, new AtomicBoolean(false));
            String tapA = r3Host.postedTaps.get(0);
            r3Coord.handleNotificationTapOnWriter(tapA, NOW + 450L, false);

            failDeleteTap[0] = true;
            assertTrue(r3Coord.beginAckTap(tapA));
            assertFalse("Failed deleteTap must return false while keeping tapA hidden", r3Coord.ackTapOnWriter(tapA));
            assertNull(r3Coord.peekTapJson(NOW + 460L));

            // 16 minutes later (past cooldown), new notification tap B arrives and overwrites tap.json on disk!
            long later = NOW + 16L * 60L * 1000L;
            r3Host.nowMs = later;
            GhostPollEngine.PollRunResult pollB = new GhostPollEngine.PollRunResult(
                    GhostPollEngine.OutcomeKind.OK,
                    CUR_9,
                    new GhostPollEngine.CandidateItem("locBBBBBBBBBBBBBBBBBBB", 9L, later - 100L, later + 600_000L),
                    false,
                    1,
                    200);
            GhostPushStore.StoredState sB = r3Coord.readPollableSnapshotOnWriter(later);
            r3Coord.commitPollResultOnWriter(sB, pollB, later, new AtomicBoolean(false));
            String tapB = r3Host.postedTaps.get(1);

            // Now disk delete recovers and reconcile runs: it MUST NOT delete tapB's tap.json!
            failDeleteTap[0] = false;
            r3Coord.reconcileOnWriter(later + 5_000L);
            assertNotNull("Superseded pendingTapDeleteId must never delete newer tapB from disk",
                    r3Store.loadTap());
            assertEquals(tapB, r3Store.loadTap().tapId);

            // 3. R3 P1 #2 + P1 #3: Repeated disable + SIGNED_OUT while Keystore write keeps failing
            //    must NEVER clear disable.pending! And on cold boot, DELETE returning 400/404 must stay
            //    in pendingRevokes until server returns 204!
            r3Box.throwTransientIo = true;
            assertTrue(r3Coord.markDisableIntentSynchronously());
            r3Coord.setEnabledOnWriter(false, false, later + 6_000L);
            assertTrue(r3Store.isDisablePending());
            // Second deactivation signal (SIGNED_OUT) arrives while stateSavePending is still true!
            r3Coord.syncSessionOnWriter(
                    GhostPushCoordinator.SessionKind.SIGNED_OUT, null, null, "sdk", null, null, later + 6_500L);
            assertTrue("Repeated disable/sign-out while save fails must preserve disable.pending",
                    r3Store.isDisablePending());

            // Simulate abrupt process exit & cold boot once Keystore recovers, while DELETE initially fails with 404 then 400 then 204:
            r3Box.throwTransientIo = false;
            FakeHost bootHost = new FakeHost();
            bootHost.permission = GhostPushBridge.PERM_AUTHORIZED;
            final int[] delCalls = {0};
            bootHost.handler = (m, u, b, body, s) -> {
                if ("DELETE".equals(m)) {
                    delCalls[0]++;
                    if (delCalls[0] == 1) return new GhostPollEngine.HttpResponse(404, "");
                    if (delCalls[0] == 2) return new GhostPollEngine.HttpResponse(400, "");
                    return new GhostPollEngine.HttpResponse(204, "");
                }
                return new GhostPollEngine.HttpResponse(500, "");
            };
            GhostPushCoordinator bootCoord = new GhostPushCoordinator(r3Store, bootHost);
            bootCoord.ensureLoadedOnWriter(later + 7_000L);
            assertFalse("Cold boot after repeated failed disable saves must never schedule job", bootHost.jobScheduled);
            assertEquals("DELETE 404 must NOT dequeue pending revoke", 1, r3Store.loadState().state.pendingRevokes.size());

            bootHost.nowMs = later + 15_000L;
            bootCoord.reconcileOnWriter(later + 15_000L);
            assertEquals("DELETE 400 must NOT dequeue pending revoke", 1, r3Store.loadState().state.pendingRevokes.size());

            bootHost.nowMs = later + 30_000L;
            bootCoord.reconcileOnWriter(later + 30_000L);
            assertEquals(3, delCalls[0]);
            assertTrue("DELETE 204 must dequeue pending revoke", r3Store.loadState().state.pendingRevokes.isEmpty());
            assertFalse(r3Store.isDisablePending());
        } finally {
            java.io.File[] files = customDir.listFiles();
            if (files != null) {
                for (java.io.File f : files) {
                    //noinspection ResultOfMethodCallIgnored
                    f.delete();
                }
            }
            //noinspection ResultOfMethodCallIgnored
            customDir.delete();
        }
    }

    @Test
    public void concurrentDisableDuringActiveSavePreservesDisablePendingOnCrashAndRestoreTapRespectsConcurrentAck() throws Exception {
        java.io.File customDir = java.nio.file.Files.createTempDirectory("bpp-r4-coord").toFile();
        try {
            GhostPushStoreTest.TestSecretBox r4Box = new GhostPushStoreTest.TestSecretBox();
            final GhostPushCoordinator[] coordRef = new GhostPushCoordinator[1];
            final boolean[] triggerDisableMidActiveSave = {false};
            final boolean[] simulateCrashOnPostActiveDeactivateSave = {false};
            final String[] ackDuringRestoreTapId = {null};

            GhostPushStore r4Store = new GhostPushStore(customDir, r4Box) {
                @Override
                boolean saveState(StoredState state) {
                    if (triggerDisableMidActiveSave[0]
                            && GhostPushStore.STATUS_ACTIVE.equals(state.status)) {
                        triggerDisableMidActiveSave[0] = false;
                        boolean ok = super.saveState(state);
                        // Simulate JNI setEnabled(false) / SIGNED_OUT calling markDisableIntentSynchronously()
                        // RIGHT WHILE WRITER is persisting STATUS_ACTIVE, followed by abrupt crash before
                        // STATUS_NONE can overwrite STATUS_ACTIVE on disk!
                        assertTrue(coordRef[0].markDisableIntentSynchronously());
                        simulateCrashOnPostActiveDeactivateSave[0] = true;
                        return ok;
                    }
                    if (simulateCrashOnPostActiveDeactivateSave[0]
                            && GhostPushStore.STATUS_NONE.equals(state.status)) {
                        return false;
                    }
                    return super.saveState(state);
                }

                @Override
                boolean saveTap(TapRecord record) {
                    boolean ok = super.saveTap(record);
                    if (ackDuringRestoreTapId[0] != null
                            && ackDuringRestoreTapId[0].equals(record.tapId)) {
                        String id = ackDuringRestoreTapId[0];
                        ackDuringRestoreTapId[0] = null;
                        // Simulate JNI beginAckTap racing right while restoreTapOnWriter re-saves previousTap!
                        assertTrue(coordRef[0].beginAckTap(id));
                    }
                    return ok;
                }
            };

            FakeHost r4Host = new FakeHost();
            r4Host.permission = GhostPushBridge.PERM_AUTHORIZED;
            GhostPushCoordinator r4Coord = new GhostPushCoordinator(r4Store, r4Host);
            coordRef[0] = r4Coord;

            // 1. R4 P1 #2: JNI markDisableIntentSynchronously() races DURING saveState(STATUS_ACTIVE),
            //    and process exits before STATUS_NONE can be written: disable.pending MUST NOT be cleared!
            r4Coord.syncSessionOnWriter(
                    GhostPushCoordinator.SessionKind.SIGNED_IN, "acctR4", "tokR4", "sdk", null, null, NOW);
            r4Host.handler = (m, u, b, body, s) ->
                    okRegisterResponse(TOKEN_1, GEN_1, 1, NOW + THIRTY_DAYS_MS, CUR_0);
            triggerDisableMidActiveSave[0] = true;
            r4Coord.setEnabledOnWriter(true, false, NOW);

            assertFalse("Raced disable during ACTIVE save must never leave periodic job scheduled",
                    r4Host.jobScheduled);
            assertTrue("disable.pending must remain intact on disk when disable raced during ACTIVE save",
                    r4Store.isDisablePending());

            // Cold boot a brand-new coordinator (simulating JobScheduler wake after process death):
            // it MUST see disable.pending, deactivate STATUS_ACTIVE, and send DELETE!
            simulateCrashOnPostActiveDeactivateSave[0] = false;
            FakeHost coldHost = new FakeHost();
            coldHost.permission = GhostPushBridge.PERM_AUTHORIZED;
            List<String> coldDeletes = new ArrayList<>();
            coldHost.handler = (m, u, b, body, s) -> {
                if ("DELETE".equals(m)) coldDeletes.add(body);
                return new GhostPollEngine.HttpResponse(204, "");
            };
            GhostPushCoordinator coldCoord = new GhostPushCoordinator(r4Store, coldHost);
            coordRef[0] = coldCoord;
            coldCoord.ensureLoadedOnWriter(NOW + 1_000L);
            assertFalse("Cold boot after raced disable must never schedule polling", coldHost.jobScheduled);
            assertEquals("Cold boot must revoke the raced ACTIVE grant", 1, coldDeletes.size());
            assertEquals(GhostPushStore.STATUS_NONE, r4Store.loadState().state.status);
            assertFalse(r4Store.isDisablePending());

            // 2. R4 P2 #2: Re-enable, tap notification A, then a later failed notification post calls
            //    restoreTapOnWriter(tapA) right as JNI calls beginAckTap(tapA): peekTapJson must stay null!
            coldHost.handler = (m, u, b, body, s) ->
                    okRegisterResponse(TOKEN_2, GEN_2, 2, NOW + THIRTY_DAYS_MS, CUR_0);
            coldCoord.syncSessionOnWriter(
                    GhostPushCoordinator.SessionKind.SIGNED_IN, "acctR4", "tokR4", "sdk", null, null, NOW + 2_000L);
            coldCoord.setEnabledOnWriter(true, false, NOW + 2_000L);

            coldHost.foreground = false;
            GhostPushStore.StoredState snapA = coldCoord.readPollableSnapshotOnWriter(NOW + 3_000L);
            GhostPollEngine.PollRunResult pollA = new GhostPollEngine.PollRunResult(
                    GhostPollEngine.OutcomeKind.OK,
                    CUR_5,
                    new GhostPollEngine.CandidateItem(LOC_A, 5L, NOW + 2_500L, NOW + 30L * 60L * 1000L),
                    false,
                    1,
                    200);
            coldCoord.commitPollResultOnWriter(snapA, pollA, NOW + 3_000L, new AtomicBoolean(false));
            String tapA = coldHost.postedTaps.get(0);
            long tapAt = NOW + 10L * 60L * 1000L;
            assertTrue(coldCoord.handleNotificationTapOnWriter(tapA, tapAt, false));
            assertNotNull(coldCoord.peekTapJson(tapAt + 100L));

            // 16 minutes after initial poll (still well within 30m item expiry and 15m TAP_TTL_MS from tapAt),
            // another poll tries to post notification B and fails, triggering restoreTapOnWriter(tapA)
            // while JNI concurrently calls beginAckTap(tapA) inside saveTap(tapA)!
            long later = NOW + 16L * 60L * 1000L;
            assertNotNull("tapA must still be live right before restoreTapOnWriter races with beginAckTap",
                    coldCoord.peekTapJson(later - 10L));
            coldHost.nowMs = later;
            coldHost.postNotificationSucceeds = false;
            ackDuringRestoreTapId[0] = tapA;
            GhostPushStore.StoredState snapB = coldCoord.readPollableSnapshotOnWriter(later);
            GhostPollEngine.PollRunResult pollB = new GhostPollEngine.PollRunResult(
                    GhostPollEngine.OutcomeKind.OK,
                    CUR_9,
                    new GhostPollEngine.CandidateItem("locBBBBBBBBBBBBBBBBBBB", 9L, later - 100L, later + 600_000L),
                    false,
                    1,
                    200);
            coldCoord.commitPollResultOnWriter(snapB, pollB, later, new AtomicBoolean(false));

            assertNull("restoreTapOnWriter must never un-hide a concurrently acknowledged tap",
                    coldCoord.peekTapJson(later + 10L));
            assertNull("Concurrently acknowledged tap must be deleted from disk", r4Store.loadTap());
        } finally {
            java.io.File[] files = customDir.listFiles();
            if (files != null) {
                for (java.io.File f : files) {
                    //noinspection ResultOfMethodCallIgnored
                    f.delete();
                }
            }
            //noinspection ResultOfMethodCallIgnored
            customDir.delete();
        }
    }

    @Test
    public void noReplaceSentAfterDisableDuringPreflightAndNoRenewalSentAfterSignOut() throws Exception {
        // 1. Disable marked while preflight saveState is in progress must send 0 POST requests
        //    (preventing replace=true from evicting another active device after user disabled/signed out).
        java.util.concurrent.CountDownLatch saved = new java.util.concurrent.CountDownLatch(1);
        java.util.concurrent.CountDownLatch proceed = new java.util.concurrent.CountDownLatch(1);
        GhostPushStore preflightStore = new GhostPushStore(
                tmp.newFolder("r5-preflight"), new GhostPushStoreTest.TestSecretBox()) {
            @Override
            boolean saveState(StoredState value) {
                boolean ok = super.saveState(value);
                if (value.stagedRegisterRevoke != null && saved.getCount() != 0) {
                    assertTrue(ok);
                    saved.countDown();
                    try {
                        assertTrue(proceed.await(5, java.util.concurrent.TimeUnit.SECONDS));
                    } catch (InterruptedException e) {
                        throw new AssertionError(e);
                    }
                }
                return ok;
            }
        };
        FakeHost preflightHost = new FakeHost();
        preflightHost.permission = GhostPushBridge.PERM_AUTHORIZED;
        preflightHost.manualNetworkQueue = true;
        preflightHost.handler = (m, u, b, body, s) -> {
            if ("DELETE".equals(m)) return new GhostPollEngine.HttpResponse(204, "");
            return okRegisterResponse(TOKEN_1, GEN_1, 1, preflightHost.nowMs + THIRTY_DAYS_MS, CUR_0);
        };
        GhostPushCoordinator preflightCoord = new GhostPushCoordinator(preflightStore, preflightHost);
        preflightCoord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1001", "fixture", "sdk", null, null, NOW);

        java.util.concurrent.ExecutorService writer = java.util.concurrent.Executors.newSingleThreadExecutor();
        try {
            java.util.concurrent.Future<?> enabling = writer.submit(
                    () -> preflightCoord.setEnabledOnWriter(true, true, NOW));
            assertTrue(saved.await(5, java.util.concurrent.TimeUnit.SECONDS));
            assertTrue(preflightCoord.markDisableIntentSynchronously());
            assertTrue(preflightStore.isDisablePending());

            java.util.concurrent.CountDownLatch releaseLogout = new java.util.concurrent.CountDownLatch(1);
            java.util.concurrent.Future<?> logout = writer.submit(() -> {
                try {
                    assertTrue(releaseLogout.await(5, java.util.concurrent.TimeUnit.SECONDS));
                } catch (InterruptedException e) {
                    throw new AssertionError(e);
                } finally {
                    preflightCoord.syncSessionOnWriter(
                            GhostPushCoordinator.SessionKind.SIGNED_OUT, null, null, null, null, null, NOW + 1L);
                }
            });
            proceed.countDown();
            enabling.get(5, java.util.concurrent.TimeUnit.SECONDS);
            try {
                if (!preflightHost.pendingNetwork.isEmpty()) {
                    preflightHost.pendingNetwork.removeFirst().run();
                }
            } finally {
                releaseLogout.countDown();
            }
            logout.get(5, java.util.concurrent.TimeUnit.SECONDS);
            long postCount = preflightHost.requests.stream()
                    .filter(q -> "POST".equals(q.method))
                    .count();
            assertEquals("Disable during preflight must never send replace=true POST", 0L, postCount);
            assertEquals(GhostPushStore.STATUS_NONE, preflightStore.loadState().state.status);
            assertFalse(preflightStore.isDisablePending());
        } finally {
            proceed.countDown();
            writer.shutdownNow();
        }

        // 2. Queued 7-day renewal POST must be cancelled on SIGNED_OUT (sending 0 POST requests)
        //    while preserving revocation DELETE drain!
        GhostPushStore renewStore = new GhostPushStore(
                tmp.newFolder("r5-renew-logout"), new GhostPushStoreTest.TestSecretBox());
        FakeHost renewHost = new FakeHost();
        renewHost.permission = GhostPushBridge.PERM_AUTHORIZED;
        renewHost.handler = (m, u, b, body, s) -> {
            if ("DELETE".equals(m)) return new GhostPollEngine.HttpResponse(204, "");
            return okRegisterResponse(TOKEN_1, GEN_1, 1, renewHost.nowMs + THIRTY_DAYS_MS, CUR_0);
        };
        GhostPushCoordinator renewCoord = new GhostPushCoordinator(renewStore, renewHost);
        renewCoord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1001", "fixture", "sdk", null, null, NOW);
        renewCoord.setEnabledOnWriter(true, false, NOW);
        assertTrue(renewHost.jobScheduled);

        renewHost.requests.clear();
        renewHost.manualNetworkQueue = true;
        renewHost.nowMs += 25L * 24L * 60L * 60L * 1000L;
        renewCoord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_IN, "1001", "fixture", "sdk", null, null, renewHost.nowMs);
        assertEquals(1, renewHost.pendingNetwork.size());

        assertTrue(renewCoord.markDisableIntentSynchronously());
        renewCoord.syncSessionOnWriter(
                GhostPushCoordinator.SessionKind.SIGNED_OUT, null, null, null, null, null, renewHost.nowMs + 1L);
        assertFalse(renewHost.jobScheduled);
        assertEquals(GhostPushStore.STATUS_NONE, renewStore.loadState().state.status);
        assertTrue(renewHost.requests.isEmpty());

        renewHost.drainAllQueues();
        long renewPosts = renewHost.requests.stream()
                .filter(q -> "POST".equals(q.method))
                .count();
        assertEquals("Completed sign-out must prevent queued renewal POST from firing", 0L, renewPosts);
        assertTrue(renewStore.loadState().state.pendingRevokes.isEmpty());
    }

    @Test
    public void urlConnectionTransportCancellationDuringOpenConnectionSendsZeroPostAndPreservesDelete()
            throws Exception {
        for (String scenario : new String[] { "disable", "logout", "switch", "delete" }) {
            final boolean isDeleteScenario = "delete".equals(scenario);
            final boolean isRenewalScenario = !"disable".equals(scenario) && !isDeleteScenario;
            java.net.ServerSocket server = new java.net.ServerSocket(
                    0, 8, java.net.InetAddress.getByName("127.0.0.1"));
            java.util.concurrent.CountDownLatch opening = new java.util.concurrent.CountDownLatch(1);
            java.util.concurrent.CountDownLatch resume = new java.util.concurrent.CountDownLatch(1);
            java.util.concurrent.CountDownLatch receivedDelete = new java.util.concurrent.CountDownLatch(1);
            AtomicBoolean cancelledPhase = new AtomicBoolean(false);
            java.util.concurrent.atomic.AtomicInteger postsAfterCancel =
                    new java.util.concurrent.atomic.AtomicInteger();
            java.util.concurrent.atomic.AtomicInteger deletesReceived =
                    new java.util.concurrent.atomic.AtomicInteger();
            java.util.concurrent.ExecutorService pool =
                    java.util.concurrent.Executors.newCachedThreadPool();
            final String origin = "http://127.0.0.1:" + server.getLocalPort();
            pool.execute(() -> {
                while (!server.isClosed()) {
                    try (java.net.Socket sock = server.accept()) {
                        sock.setSoTimeout(2_000);
                        java.io.BufferedReader reader = new java.io.BufferedReader(
                                new java.io.InputStreamReader(
                                        sock.getInputStream(),
                                        java.nio.charset.StandardCharsets.UTF_8));
                        String reqLine = reader.readLine();
                        if (reqLine == null) {
                            continue;
                        }
                        int contentLen = 0;
                        String header;
                        while ((header = reader.readLine()) != null && !header.isEmpty()) {
                            String lower = header.toLowerCase(java.util.Locale.ROOT);
                            if (lower.startsWith("content-length:")) {
                                contentLen = Integer.parseInt(header.substring(15).trim());
                            }
                        }
                        char[] bodyBuf = new char[Math.max(0, contentLen)];
                        int readTotal = 0;
                        while (readTotal < contentLen) {
                            int n = reader.read(bodyBuf, readTotal, contentLen - readTotal);
                            if (n < 0) break;
                            readTotal += n;
                        }
                        if (reqLine.startsWith("POST ") && cancelledPhase.get()) {
                            postsAfterCancel.incrementAndGet();
                        } else if (reqLine.startsWith("DELETE ")) {
                            assertTrue(readTotal > 0);
                            deletesReceived.incrementAndGet();
                            receivedDelete.countDown();
                        }
                        sock.getOutputStream().write(
                                "HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                                        .getBytes(java.nio.charset.StandardCharsets.UTF_8));
                        sock.getOutputStream().flush();
                    } catch (java.io.IOException ignored) {
                    }
                }
            });
            try {
                FakeHost wireHost = new FakeHost() {
                    boolean initial = true;

                    @Override
                    public String pollOrigin() {
                        return origin;
                    }

                    @Override
                    public GhostPollEngine.Transport createTransport() {
                        if (initial && (isDeleteScenario || isRenewalScenario)) {
                            initial = false;
                            return (m, u, b, body, stop) ->
                                    okRegisterResponse(TOKEN_1, GEN_1, 1, nowMs + THIRTY_DAYS_MS, CUR_0);
                        }
                        return new GhostPollEngine.UrlConnectionTransport(url -> {
                            java.net.HttpURLConnection real = (java.net.HttpURLConnection)
                                    new java.net.URL(url).openConnection(java.net.Proxy.NO_PROXY);
                            if (opening.getCount() > 0L) {
                                opening.countDown();
                                try {
                                    assertTrue(resume.await(5, java.util.concurrent.TimeUnit.SECONDS));
                                } catch (InterruptedException e) {
                                    Thread.currentThread().interrupt();
                                    throw new java.io.IOException(e);
                                }
                            }
                            return real;
                        });
                    }
                };
                wireHost.manualNetworkQueue = !(isDeleteScenario || isRenewalScenario);
                wireHost.permission = GhostPushBridge.PERM_AUTHORIZED;
                GhostPushStore wireStore = new GhostPushStore(
                        tmp.newFolder("r6-wire-" + scenario), new GhostPushStoreTest.TestSecretBox());
                GhostPushCoordinator wireCoord = new GhostPushCoordinator(wireStore, wireHost);
                wireCoord.syncSessionOnWriter(
                        GhostPushCoordinator.SessionKind.SIGNED_IN,
                        "1001",
                        "fixture",
                        "sdk",
                        null,
                        null,
                        wireHost.nowMs);
                wireCoord.setEnabledOnWriter(true, !(isDeleteScenario || isRenewalScenario), wireHost.nowMs);
                if (isDeleteScenario || isRenewalScenario) {
                    assertTrue(wireHost.jobScheduled);
                    wireHost.manualNetworkQueue = true;
                    wireHost.nowMs += 25L * 24L * 60L * 60L * 1000L;
                    if (isDeleteScenario) {
                        wireCoord.setEnabledOnWriter(false, false, wireHost.nowMs);
                    } else {
                        wireCoord.syncSessionOnWriter(
                                GhostPushCoordinator.SessionKind.SIGNED_IN,
                                "1001",
                                "fixture",
                                "sdk",
                                null,
                                null,
                                wireHost.nowMs);
                    }
                }

                java.util.concurrent.Future<?> wire = pool.submit(wireHost.pendingNetwork.removeFirst());
                assertTrue("Timed out waiting for openConnection in " + scenario,
                        opening.await(5, java.util.concurrent.TimeUnit.SECONDS));
                if (!"switch".equals(scenario)) {
                    assertTrue(wireCoord.markDisableIntentSynchronously());
                }
                if ("switch".equals(scenario)) {
                    wireCoord.syncSessionOnWriter(
                            GhostPushCoordinator.SessionKind.SIGNED_IN,
                            "1002",
                            "other",
                            "sdk",
                            null,
                            null,
                            wireHost.nowMs + 1L);
                } else if ("logout".equals(scenario)) {
                    wireCoord.syncSessionOnWriter(
                            GhostPushCoordinator.SessionKind.SIGNED_OUT,
                            null,
                            null,
                            null,
                            null,
                            null,
                            wireHost.nowMs + 1L);
                } else {
                    wireCoord.setEnabledOnWriter(false, false, wireHost.nowMs + 1L);
                }
                assertEquals(GhostPushStore.STATUS_NONE, wireStore.loadState().state.status);
                assertFalse(wireHost.jobScheduled);
                cancelledPhase.set(true);

                resume.countDown();
                wire.get(5, java.util.concurrent.TimeUnit.SECONDS);
                wireHost.drainAllQueues();

                assertEquals("Must send 0 POST after completed cancellation in " + scenario,
                        0, postsAfterCancel.get());
                if (isDeleteScenario) {
                    assertTrue("In-flight DELETE must survive repeated disable",
                            receivedDelete.await(2, java.util.concurrent.TimeUnit.SECONDS));
                    assertTrue(deletesReceived.get() >= 1);
                }
                assertTrue("Pending revokes must drain cleanly in " + scenario,
                        wireStore.loadState().state.pendingRevokes.isEmpty());
            } finally {
                resume.countDown();
                try {
                    server.close();
                } catch (java.io.IOException ignored) {
                }
                pool.shutdownNow();
            }
        }
    }
}
