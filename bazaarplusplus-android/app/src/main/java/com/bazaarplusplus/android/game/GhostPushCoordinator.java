package com.bazaarplusplus.android.game;

import com.bazaarplusplus.android.DevOverrides;

import org.json.JSONException;
import org.json.JSONObject;

import java.security.SecureRandom;
import java.util.Base64;
import java.util.Collections;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Pure-JVM single-writer state machine owning the entire Android Ghost Battle poll lifecycle:
 * registration, 7-day renewal, 409 conflict state, device-secret revocation queue, background
 * poll commits (charging quota strictly after notification delivery succeeds), and non-blocking
 * one-time notification tap handoff.
 */
final class GhostPushCoordinator {
    static final long TAP_TTL_MS = 15L * 60L * 1000L;
    static final long ENABLE_WINDOW_MS = 60_000L;
    static final int MIN_POLL_INTERVAL_SECONDS = 900;
    private static final long[] BACKOFF_MS = { 5_000L, 15_000L, 60_000L };
    private static final SecureRandom RNG = new SecureRandom();

    static final int UI_UNAVAILABLE = 0;
    static final int UI_SIGN_IN_REQUIRED = 1;
    static final int UI_ENABLING = 2;
    static final int UI_DISABLING = 3;
    static final int UI_CONFLICT_OTHER_DEVICE = 4;
    static final int UI_PERMISSION_DENIED = 5;
    static final int UI_ENABLED = 6;
    static final int UI_DISABLED = 7;

    enum SessionKind {
        UNAVAILABLE,
        SIGNED_OUT,
        SIGNED_IN
    }

    interface Host {
        boolean isGameForeground();

        int permissionState();

        boolean requestPermission();

        boolean canPostNotifications();

        boolean schedulePeriodicJob(int intervalSeconds);

        void cancelScheduledJob();

        void cancelActiveNotification();

        boolean postNotification(String tapId);

        String pollOrigin();

        GhostPollEngine.Transport createTransport();

        void runNetwork(Runnable task);

        void scheduleWriterDelayed(Runnable task, long delayMs);

        default long currentTimeMillis() {
            return System.currentTimeMillis();
        }
    }

    static final class PublishedSnapshot {
        final boolean loaded;
        final boolean jobEnsurePending;
        final String status;
        final String accountId;
        final String generation;
        final int registrationVersion;
        final long expiresAtMs;
        final boolean cursorInvalid;
        final boolean enabling;
        final long enableDeadlineMs;
        final String enablingAccountId;
        final boolean disabling;
        final String conflictAccountId;
        final String lastError;

        PublishedSnapshot(
                boolean loaded,
                boolean jobEnsurePending,
                String status,
                String accountId,
                String generation,
                int registrationVersion,
                long expiresAtMs,
                boolean cursorInvalid,
                boolean enabling,
                long enableDeadlineMs,
                String enablingAccountId,
                boolean disabling,
                String conflictAccountId,
                String lastError) {
            this.loaded = loaded;
            this.jobEnsurePending = jobEnsurePending;
            this.status = status;
            this.accountId = accountId;
            this.generation = generation;
            this.registrationVersion = registrationVersion;
            this.expiresAtMs = expiresAtMs;
            this.cursorInvalid = cursorInvalid;
            this.enabling = enabling;
            this.enableDeadlineMs = enableDeadlineMs;
            this.enablingAccountId = enablingAccountId;
            this.disabling = disabling;
            this.conflictAccountId = conflictAccountId;
            this.lastError = lastError;
        }
    }

    private final GhostPushStore store;
    private final Host host;
    private final Object readLock = new Object();
    private final Object disableMarkerLock = new Object();
    private final AtomicLong disableSignalSeq = new AtomicLong(0L);
    private long handledDisableSignalSeq;

    private boolean loaded;
    private boolean jobEnsurePending;
    private GhostPushStore.StoredState currentState =
            GhostPushStore.StoredState.errorState(GhostPushStore.STATUS_TEMPORARILY_UNAVAILABLE, 0L);
    private GhostPushStore.TapRecord currentTap;
    private String ackingTapId;

    private SessionKind sessionKind = SessionKind.UNAVAILABLE;
    private String sessionAccountId;
    private String sessionGameToken;
    private String sessionAuthProvider = "sdk";
    private String sessionPlatform;
    private String sessionFlavor;

    private boolean desiredEnable;
    private boolean desiredReplace;
    private long enableDeadlineMs;
    private String desiredEnableAccountId;
    private String conflictAccountId;
    private String lastError;
    private boolean pendingDisableWhenLoaded;
    private boolean stateSavePending;
    private String pendingTapDeleteId;

    private long intentEpoch;
    private boolean networkOpInFlight;
    private volatile boolean registerOpInFlight;
    private volatile AtomicBoolean activeNetworkStopped;
    private volatile GhostPollEngine.Transport activeNetworkTransport;
    private boolean pollOpInFlight;
    private AtomicBoolean activePollStopped;
    private int backoffFailures;
    private long nextNetworkRetryAtMs;

    private volatile PublishedSnapshot published = new PublishedSnapshot(
            false,
            false,
            GhostPushStore.STATUS_TEMPORARILY_UNAVAILABLE,
            null,
            null,
            0,
            0L,
            false,
            false,
            0L,
            null,
            false,
            null,
            null);

    GhostPushCoordinator(GhostPushStore store, Host host) {
        this.store = store;
        this.host = host;
    }

    boolean markDisableIntentSynchronously() {
        GhostPollEngine.Transport regTransportToCancel = null;
        boolean marked;
        synchronized (disableMarkerLock) {
            disableSignalSeq.incrementAndGet();
            if (registerOpInFlight) {
                AtomicBoolean regStopped = activeNetworkStopped;
                if (regStopped != null) {
                    regStopped.set(true);
                }
                regTransportToCancel = activeNetworkTransport;
            }
            marked = store.markDisablePending();
        }
        if (regTransportToCancel != null) {
            regTransportToCancel.cancel();
        }
        return marked;
    }

    private void clearDisablePendingIfNoNewerSignal(long observedSeq) {
        synchronized (disableMarkerLock) {
            if (disableSignalSeq.get() == observedSeq) {
                handledDisableSignalSeq = observedSeq;
                store.clearDisablePending();
            }
        }
    }

    PublishedSnapshot snapshot() {
        return published;
    }

    boolean shouldStartPollJob() {
        PublishedSnapshot snap = published;
        if (!snap.loaded) return true;
        return GhostPushStore.STATUS_ACTIVE.equals(snap.status)
                || GhostPushStore.STATUS_TEMPORARILY_UNAVAILABLE.equals(snap.status);
    }

    int computeUiState(String liveAccountId, int livePerm, long nowMs) {
        String acct = liveAccountId == null ? "" : liveAccountId.trim();
        PublishedSnapshot snap = published;
        if (snap.enabling && nowMs < snap.enableDeadlineMs) {
            if (livePerm == GhostPushBridge.PERM_DENIED) {
                return acct.isEmpty() ? UI_SIGN_IN_REQUIRED : UI_PERMISSION_DENIED;
            }
            if (acct.isEmpty()
                    || snap.enablingAccountId == null
                    || snap.enablingAccountId.isEmpty()
                    || acct.equals(snap.enablingAccountId)) {
                return UI_ENABLING;
            }
        }
        if (snap.disabling) {
            return UI_DISABLING;
        }
        if (acct.isEmpty()) {
            return UI_SIGN_IN_REQUIRED;
        }
        if (acct.equals(snap.conflictAccountId)) {
            return UI_CONFLICT_OTHER_DEVICE;
        }
        if (GhostPushStore.STATUS_ACTIVE.equals(snap.status)
                && acct.equals(snap.accountId)
                && snap.expiresAtMs > nowMs) {
            return UI_ENABLED;
        }
        return livePerm == GhostPushBridge.PERM_DENIED ? UI_PERMISSION_DENIED : UI_DISABLED;
    }

    String diagnosticStateJson(int livePerm, long nowMs) {
        PublishedSnapshot snap = published;
        int ui = computeUiState(snap.accountId != null ? snap.accountId : "", livePerm, nowMs);
        JSONObject obj = new JSONObject();
        try {
            obj.put("loaded", snap.loaded);
            obj.put("status", snap.status);
            obj.put("ui_state_code", ui);
            if (snap.accountId != null) obj.put("account_id", snap.accountId);
            if (snap.generation != null) obj.put("generation", snap.generation);
            obj.put("registration_version", snap.registrationVersion);
            obj.put("expires_at_ms", snap.expiresAtMs);
            obj.put("cursor_invalid", snap.cursorInvalid);
            obj.put("enabling", snap.enabling && nowMs < snap.enableDeadlineMs);
            obj.put("disabling", snap.disabling);
            if (snap.conflictAccountId != null) obj.put("conflict_account_id", snap.conflictAccountId);
            if (snap.lastError != null) obj.put("last_error", snap.lastError);
        } catch (JSONException ignored) {
        }
        return obj.toString();
    }

    void ensureLoadedOnWriter(long nowMs) {
        if (!loaded) {
            GhostPushStore.LoadOutcome outcome = store.loadState();
            if (outcome.transientError) {
                synchronized (readLock) {
                    currentState = outcome.state;
                }
                publish(outcome.state, false, false);
                return;
            }
            GhostPushStore.StoredState initial = outcome.state;
            GhostPushStore.TapRecord tap = store.loadTap();
            if (outcome.permanentCorruption) {
                long observedSeq = disableSignalSeq.get();
                pendingDisableWhenLoaded = false;
                stateSavePending = false;
                clearDisablePendingIfNoNewerSignal(observedSeq);
                host.cancelScheduledJob();
                clearActiveNotificationAndTapOnWriter();
                tap = null;
                jobEnsurePending = false;
            } else {
                long observedSeq;
                boolean diskDisablePending;
                boolean liveDisablePending;
                synchronized (disableMarkerLock) {
                    observedSeq = disableSignalSeq.get();
                    diskDisablePending = store.isDisablePending();
                    liveDisablePending = observedSeq > handledDisableSignalSeq;
                }
                boolean mustDeactivateOnLoad = pendingDisableWhenLoaded
                        || diskDisablePending
                        || liveDisablePending
                        || sessionKind == SessionKind.SIGNED_OUT
                        || (sessionKind == SessionKind.SIGNED_IN
                        && sessionAccountId != null
                        && initial.accountId != null
                        && !sessionAccountId.equals(initial.accountId))
                        || (initial.stagedRegisterRevoke != null
                        && !GhostPushStore.STATUS_ACTIVE.equals(initial.status));
                pendingDisableWhenLoaded = false;
                if (mustDeactivateOnLoad) {
                    host.cancelScheduledJob();
                    clearActiveNotificationAndTapOnWriter();
                    tap = null;
                    jobEnsurePending = false;
                    if (initial.hasActiveRevokeMaterial()
                            || initial.stagedRegisterRevoke != null
                            || GhostPushStore.STATUS_ACTIVE.equals(initial.status)
                            || GhostPushStore.STATUS_INVALIDATED.equals(initial.status)) {
                        initial = initial.withDeactivatedToRevokeQueue(initial.localRevision + 1L);
                        if (!store.saveState(initial)) {
                            stateSavePending = true;
                            lastError = "state_save_failed";
                            synchronized (disableMarkerLock) {
                                store.markDisablePending();
                            }
                        } else {
                            clearDisablePendingIfNoNewerSignal(observedSeq);
                        }
                    } else {
                        clearDisablePendingIfNoNewerSignal(observedSeq);
                    }
                } else {
                    if (initial.stagedRegisterRevoke != null) {
                        initial = initial.withPromotedStagedRevoke(initial.localRevision + 1L);
                        if (!store.saveState(initial)) {
                            stateSavePending = true;
                            lastError = "state_save_failed";
                        }
                    }
                    if (tap != null && !tapMatchesGrant(tap, initial, nowMs)) {
                        store.deleteTap();
                        tap = null;
                    }
                    if (initial.canPoll() && initial.expiresAtMs > nowMs) {
                        jobEnsurePending = !tryScheduleJob(initial.pollIntervalSeconds);
                    } else {
                        jobEnsurePending = false;
                    }
                }
            }
            synchronized (readLock) {
                currentTap = tap;
                ackingTapId = null;
            }
            loaded = true;
            publish(initial, true, jobEnsurePending);
            if (stateSavePending || !initial.pendingRevokes.isEmpty()) {
                reconcileOnWriter(nowMs);
            }
            return;
        }
        if (jobEnsurePending && currentState != null && currentState.canPoll() && currentState.expiresAtMs > nowMs) {
            if (tryScheduleJob(currentState.pollIntervalSeconds)) {
                jobEnsurePending = false;
                publish(currentState, true, false);
            }
        }
    }

    void syncSessionOnWriter(
            SessionKind kind,
            String accountId,
            String gameToken,
            String authProvider,
            String platform,
            String flavor,
            long nowMs) {
        ensureLoadedOnWriter(nowMs);
        String normalizedAccount = normalizeNullable(accountId);
        String normalizedToken = normalizeNullable(gameToken);

        if (kind == SessionKind.SIGNED_IN && normalizedAccount != null) {
            boolean switchedSessionAccount = sessionAccountId != null
                    && !sessionAccountId.equals(normalizedAccount);
            sessionKind = SessionKind.SIGNED_IN;
            sessionAccountId = normalizedAccount;
            sessionGameToken = normalizedToken;
            sessionAuthProvider = "legacy".equals(authProvider) ? "legacy" : "sdk";
            sessionPlatform = normalizeNullable(platform);
            sessionFlavor = normalizeNullable(flavor);

            if (conflictAccountId != null && !conflictAccountId.equals(normalizedAccount)) {
                conflictAccountId = null;
            }
            if (desiredEnable && desiredEnableAccountId != null
                    && !desiredEnableAccountId.equals(normalizedAccount)) {
                cancelInFlightRegisterOnWriter();
                desiredEnable = false;
                desiredReplace = false;
                enableDeadlineMs = 0L;
                desiredEnableAccountId = null;
            } else if (desiredEnable && desiredEnableAccountId == null) {
                desiredEnableAccountId = normalizedAccount;
            }
            if (switchedSessionAccount) {
                resetBackoff();
            }

            if (loaded && currentState != null
                    && ((currentState.accountId != null && !currentState.accountId.equals(normalizedAccount))
                    || (switchedSessionAccount
                    && (currentState.stagedRegisterRevoke != null || registerOpInFlight)))) {
                deactivateStoredGrantForRevokeOnWriter();
            }
        } else if (kind == SessionKind.SIGNED_OUT) {
            sessionKind = SessionKind.SIGNED_OUT;
            sessionAccountId = null;
            sessionGameToken = null;
            conflictAccountId = null;
            desiredEnable = false;
            desiredReplace = false;
            enableDeadlineMs = 0L;
            desiredEnableAccountId = null;
            deactivateStoredGrantForRevokeOnWriter();
        } else {
            sessionKind = SessionKind.UNAVAILABLE;
        }

        publish(currentState, loaded, jobEnsurePending);
        reconcileOnWriter(nowMs);
    }

    void setEnabledOnWriter(boolean enable, boolean replace, long nowMs) {
        ensureLoadedOnWriter(nowMs);
        cancelInFlightRegisterOnWriter();
        resetBackoff();
        lastError = null;

        if (enable) {
            pendingDisableWhenLoaded = false;
            boolean effectiveReplace = replace
                    || (sessionKind == SessionKind.SIGNED_IN
                    && sessionAccountId != null
                    && sessionAccountId.equals(conflictAccountId));
            desiredEnable = true;
            desiredReplace = effectiveReplace;
            enableDeadlineMs = nowMs + ENABLE_WINDOW_MS;
            desiredEnableAccountId = sessionKind == SessionKind.SIGNED_IN ? sessionAccountId : null;
            if (effectiveReplace) {
                conflictAccountId = null;
            }
            if (host.permissionState() == GhostPushBridge.PERM_UNKNOWN) {
                host.requestPermission();
            }
            publish(currentState, loaded, jobEnsurePending);
            reconcileOnWriter(nowMs);
            return;
        }

        desiredEnable = false;
        desiredReplace = false;
        enableDeadlineMs = 0L;
        desiredEnableAccountId = null;
        conflictAccountId = null;
        deactivateStoredGrantForRevokeOnWriter();
        publish(currentState, loaded, jobEnsurePending);
        reconcileOnWriter(nowMs);
    }

    void onPermissionResultOnWriter(long nowMs) {
        ensureLoadedOnWriter(nowMs);
        if (desiredEnable && host.permissionState() == GhostPushBridge.PERM_DENIED) {
            desiredEnable = false;
            desiredReplace = false;
            enableDeadlineMs = 0L;
            desiredEnableAccountId = null;
            lastError = "permission_denied";
        }
        publish(currentState, loaded, jobEnsurePending);
        reconcileOnWriter(nowMs);
    }

    void reconcileOnWriter(long nowMs) {
        ensureLoadedOnWriter(nowMs);
        if (!loaded) {
            scheduleReconcileAfter(5_000L);
            return;
        }

        if (pendingTapDeleteId != null) {
            String targetTapId = pendingTapDeleteId;
            boolean supersededByNewerTap;
            synchronized (readLock) {
                supersededByNewerTap = currentTap != null && !targetTapId.equals(currentTap.tapId);
            }
            if (supersededByNewerTap) {
                pendingTapDeleteId = null;
            } else if (store.deleteTap()) {
                synchronized (readLock) {
                    if (currentTap != null && targetTapId.equals(currentTap.tapId)) {
                        currentTap = null;
                    }
                    if (targetTapId.equals(ackingTapId)) {
                        ackingTapId = null;
                    }
                }
                pendingTapDeleteId = null;
            } else {
                scheduleReconcileAfter(BACKOFF_MS[0]);
            }
        }

        if (stateSavePending) {
            long observedSeq = disableSignalSeq.get();
            if (!store.saveState(currentState)) {
                if (!GhostPushStore.STATUS_ACTIVE.equals(currentState.status)) {
                    synchronized (disableMarkerLock) {
                        store.markDisablePending();
                    }
                }
                lastError = "state_save_failed";
                if (nowMs >= nextNetworkRetryAtMs) {
                    scheduleBackoffOnWriter(0, nowMs);
                }
                publish(currentState, true, jobEnsurePending);
                return;
            }
            stateSavePending = false;
            if (!GhostPushStore.STATUS_ACTIVE.equals(currentState.status)) {
                clearDisablePendingIfNoNewerSignal(observedSeq);
            }
            if ("state_save_failed".equals(lastError)) {
                lastError = null;
            }
            resetBackoff();
            publish(currentState, true, jobEnsurePending);
        }

        if (desiredEnable && nowMs >= enableDeadlineMs) {
            desiredEnable = false;
            desiredReplace = false;
            enableDeadlineMs = 0L;
            desiredEnableAccountId = null;
            publish(currentState, true, jobEnsurePending);
        }
        if (desiredEnable && host.permissionState() == GhostPushBridge.PERM_DENIED) {
            desiredEnable = false;
            desiredReplace = false;
            enableDeadlineMs = 0L;
            desiredEnableAccountId = null;
            lastError = "permission_denied";
            publish(currentState, true, jobEnsurePending);
        }

        if (pollOpInFlight && activePollStopped != null && activePollStopped.get()) {
            pollOpInFlight = false;
            activePollStopped = null;
        }

        if (networkOpInFlight || pollOpInFlight || nowMs < nextNetworkRetryAtMs) {
            return;
        }

        // Any stagedRegisterRevoke still present when no network POST is in flight came from an
        // in-doubt attempt (timeout, transport abort, 5xx, cancellation, or crash). Always promote
        // it to pendingRevokes and drain DELETE first before starting any fresh registration.
        if (currentState.stagedRegisterRevoke != null) {
            GhostPushStore.StoredState promoted =
                    currentState.withPromotedStagedRevoke(currentState.localRevision + 1L);
            currentState = promoted;
            if (!store.saveState(promoted)) {
                stateSavePending = true;
                lastError = "state_save_failed";
                scheduleBackoffOnWriter(0, nowMs);
                publish(promoted, true, jobEnsurePending);
                return;
            }
            publish(promoted, true, jobEnsurePending);
        }

        // Priority 1: Always drain any pending device-secret revocations first (even before sign-in).
        if (!currentState.pendingRevokes.isEmpty()) {
            GhostPushStore.RevokeItem target = currentState.pendingRevokes.get(0);
            startRevokeNetworkOpOnWriter(target);
            return;
        }

        // Priority 2: User-initiated enable OR 7-day background renewal / cursor recovery.
        boolean unhandledDisableSignal;
        synchronized (disableMarkerLock) {
            unhandledDisableSignal = disableSignalSeq.get() > handledDisableSignalSeq;
        }
        if (unhandledDisableSignal
                || sessionKind != SessionKind.SIGNED_IN
                || sessionAccountId == null
                || sessionGameToken == null) {
            return;
        }
        int perm = host.permissionState();
        if (perm != GhostPushBridge.PERM_AUTHORIZED) {
            return;
        }

        boolean isActiveForSession = GhostPushStore.STATUS_ACTIVE.equals(currentState.status)
                && sessionAccountId.equals(currentState.accountId)
                && currentState.expiresAtMs > nowMs;

        if (desiredEnable && isActiveForSession && !desiredReplace && !currentState.cursorInvalid) {
            desiredEnable = false;
            desiredReplace = false;
            enableDeadlineMs = 0L;
            desiredEnableAccountId = null;
            conflictAccountId = null;
            resetBackoff();
            jobEnsurePending = !tryScheduleJob(currentState.pollIntervalSeconds);
            publish(currentState, true, jobEnsurePending);
            return;
        }

        boolean wantInitialOrReplace = desiredEnable
                && (!isActiveForSession || desiredReplace);
        boolean wantRenewal = !wantInitialOrReplace
                && isActiveForSession
                && (currentState.cursorInvalid
                || currentState.expiresAtMs <= nowMs + GhostPollEngine.RENEWAL_WINDOW_MS);

        if (!wantInitialOrReplace && !wantRenewal) {
            return;
        }

        String installId = (isActiveForSession && GhostPollEngine.isValidInstallationId(currentState.installationId))
                ? currentState.installationId
                : store.getOrCreateInstallationId();
        if (!GhostPollEngine.isValidInstallationId(installId)) {
            lastError = "installation_id_unavailable";
            scheduleBackoffOnWriter(0, nowMs);
            publish(currentState, true, jobEnsurePending);
            return;
        }

        long regDisableSeq;
        synchronized (disableMarkerLock) {
            regDisableSeq = disableSignalSeq.get();
            if (regDisableSeq > handledDisableSignalSeq) {
                return;
            }
        }
        String revokeSecret = GhostPollEngine.generateRevokeSecret();
        String revokeHash = GhostPollEngine.sha256LowerHex(revokeSecret);
        String expectedGeneration = wantRenewal ? currentState.generation : null;
        boolean replace = wantInitialOrReplace && desiredReplace;
        GhostPushStore.RevokeItem staged = new GhostPushStore.RevokeItem(installId, null, revokeSecret);
        GhostPushStore.StoredState preflight =
                currentState.withStagedRegister(staged, currentState.localRevision + 1L);
        if (!store.saveState(preflight)) {
            lastError = "credential_save_failed";
            scheduleBackoffOnWriter(0, nowMs);
            publish(currentState, true, jobEnsurePending);
            return;
        }
        boolean racedDisableDuringPreflight;
        synchronized (disableMarkerLock) {
            racedDisableDuringPreflight = (disableSignalSeq.get() != regDisableSeq)
                    || (regDisableSeq != handledDisableSignalSeq);
            if (racedDisableDuringPreflight) {
                store.markDisablePending();
            }
        }
        if (racedDisableDuringPreflight) {
            currentState = preflight.withStagedRegister(null, preflight.localRevision + 1L);
            stateSavePending = true;
            desiredEnable = false;
            desiredReplace = false;
            enableDeadlineMs = 0L;
            desiredEnableAccountId = null;
            conflictAccountId = null;
            deactivateStoredGrantForRevokeOnWriter();
            publish(currentState, true, false);
            return;
        }
        publish(preflight, true, jobEnsurePending);

        GhostPollEngine.RegisterRequest req = new GhostPollEngine.RegisterRequest(
                sessionAccountId,
                sessionGameToken,
                sessionAuthProvider,
                sessionPlatform,
                sessionFlavor,
                installId,
                revokeHash,
                replace,
                expectedGeneration);

        startRegisterNetworkOpOnWriter(
                req, revokeSecret, wantInitialOrReplace, expectedGeneration, intentEpoch, regDisableSeq);
    }

    private void startRevokeNetworkOpOnWriter(GhostPushStore.RevokeItem target) {
        AtomicBoolean stopped = new AtomicBoolean(false);
        GhostPollEngine.Transport transport = host.createTransport();
        String origin = host.pollOrigin();
        networkOpInFlight = true;
        registerOpInFlight = false;
        activeNetworkStopped = stopped;
        activeNetworkTransport = transport;

        host.runNetwork(() -> {
            GhostPollEngine.RevokeResult res = GhostPollEngine.revokeByDeviceSecret(
                    transport, origin, target.installationId, target.generation, target.revokeSecret, stopped);
            host.scheduleWriterDelayed(() -> onRevokeFinishedOnWriter(target, res, stopped), 0L);
        });
    }

    private void onRevokeFinishedOnWriter(
            GhostPushStore.RevokeItem target,
            GhostPollEngine.RevokeResult res,
            AtomicBoolean stopped) {
        if (activeNetworkStopped == stopped) {
            networkOpInFlight = false;
            registerOpInFlight = false;
            activeNetworkStopped = null;
            activeNetworkTransport = null;
        }
        long nowMs = host.currentTimeMillis();
        if (res.kind == GhostPollEngine.RevokeKind.REVOKED) {
            GhostPushStore.StoredState next =
                    currentState.withoutPendingRevoke(target, currentState.localRevision + 1L);
            if (store.saveState(next)) {
                stateSavePending = false;
                resetBackoff();
                publish(next, true, jobEnsurePending);
            } else {
                stateSavePending = true;
                lastError = "state_save_failed";
                publish(next, true, jobEnsurePending);
                scheduleBackoffOnWriter(0, nowMs);
                return;
            }
        } else if (res.kind == GhostPollEngine.RevokeKind.RETRYABLE_ERROR) {
            lastError = "revoke_failed";
            scheduleBackoffOnWriter(res.retryAfterSeconds, nowMs);
            publish(currentState, true, jobEnsurePending);
            return;
        }
        reconcileOnWriter(nowMs);
    }

    private void startRegisterNetworkOpOnWriter(
            GhostPollEngine.RegisterRequest req,
            String revokeSecret,
            boolean wantInitialOrReplace,
            String expectedGeneration,
            long opEpoch,
            long regDisableSeq) {
        AtomicBoolean stopped = new AtomicBoolean(false);
        GhostPollEngine.Transport transport = host.createTransport();
        String origin = host.pollOrigin();
        networkOpInFlight = true;
        registerOpInFlight = true;
        activeNetworkStopped = stopped;
        activeNetworkTransport = transport;

        host.runNetwork(() -> {
            boolean abortedBeforeWire;
            synchronized (disableMarkerLock) {
                abortedBeforeWire = stopped.get()
                        || (disableSignalSeq.get() != regDisableSeq)
                        || (regDisableSeq != handledDisableSignalSeq);
            }
            if (abortedBeforeWire) {
                stopped.set(true);
            }
            GhostPollEngine.RegisterResult res =
                    GhostPollEngine.registerGrant(transport, origin, req, stopped);
            host.scheduleWriterDelayed(() -> onRegisterFinishedOnWriter(
                    req,
                    revokeSecret,
                    wantInitialOrReplace,
                    expectedGeneration,
                    opEpoch,
                    regDisableSeq,
                    res,
                    stopped), 0L);
        });
    }

    private void onRegisterFinishedOnWriter(
            GhostPollEngine.RegisterRequest req,
            String revokeSecret,
            boolean wantInitialOrReplace,
            String expectedGeneration,
            long opEpoch,
            long regDisableSeq,
            GhostPollEngine.RegisterResult res,
            AtomicBoolean stopped) {
        if (activeNetworkStopped == stopped) {
            networkOpInFlight = false;
            registerOpInFlight = false;
            activeNetworkStopped = null;
            activeNetworkTransport = null;
        }
        long nowMs = host.currentTimeMillis();

        if (res.kind == GhostPollEngine.RegisterKind.REGISTERED) {
            boolean noConcurrentDisable;
            synchronized (disableMarkerLock) {
                noConcurrentDisable = (disableSignalSeq.get() == regDisableSeq)
                        && (regDisableSeq == handledDisableSignalSeq);
            }
            boolean stillWanted;
            if (wantInitialOrReplace) {
                stillWanted = noConcurrentDisable
                        && (opEpoch == intentEpoch)
                        && desiredEnable
                        && nowMs < enableDeadlineMs
                        && sessionKind == SessionKind.SIGNED_IN
                        && req.gameAccountId.equals(sessionAccountId);
            } else {
                stillWanted = noConcurrentDisable
                        && (opEpoch == intentEpoch)
                        && sessionKind == SessionKind.SIGNED_IN
                        && req.gameAccountId.equals(sessionAccountId)
                        && GhostPushStore.STATUS_ACTIVE.equals(currentState.status)
                        && req.gameAccountId.equals(currentState.accountId)
                        && equalsNullable(expectedGeneration, currentState.generation);
            }

            if (!stillWanted) {
                // User disabled, signed out, or switched accounts while POST was in flight:
                // queue deterministic device-secret revocation immediately without guessing versions.
                GhostPushStore.RevokeItem orphan = new GhostPushStore.RevokeItem(
                        req.installationId, res.generation, revokeSecret);
                GhostPushStore.StoredState queued = currentState
                        .withStagedRegister(null, currentState.localRevision + 1L)
                        .withAddedPendingRevoke(orphan, currentState.localRevision + 2L);
                if (!store.saveState(queued)) {
                    stateSavePending = true;
                    lastError = "state_save_failed";
                }
                resetBackoff();
                publish(queued, true, jobEnsurePending);
                reconcileOnWriter(nowMs);
                return;
            }

            boolean preserveExistingCursor = !wantInitialOrReplace
                    && !currentState.cursorInvalid
                    && res.generation.equals(currentState.generation)
                    && GhostPollEngine.isValidCursor(currentState.cursor);
            String effectiveCursor = preserveExistingCursor ? currentState.cursor : res.initialCursor;
            boolean sameQuotaAccount = req.gameAccountId.equals(currentState.quotaAccountId)
                    || req.gameAccountId.equals(currentState.accountId);
            long lastNotified = sameQuotaAccount ? currentState.lastNotifiedAtMs : 0L;
            String quotaDay = sameQuotaAccount ? currentState.quotaUtcDay : "";
            int quotaCount = sameQuotaAccount ? currentState.quotaCount : 0;

            GhostPushStore.StoredState next = new GhostPushStore.StoredState(
                    GhostPushStore.STATUS_ACTIVE,
                    req.gameAccountId,
                    req.installationId,
                    res.generation,
                    res.registrationVersion,
                    res.expiresAtMs,
                    Math.max(MIN_POLL_INTERVAL_SECONDS, res.pollIntervalSeconds),
                    res.pollToken,
                    revokeSecret,
                    effectiveCursor,
                    req.gameAccountId,
                    lastNotified,
                    quotaDay,
                    quotaCount,
                    currentState.localRevision + 1L,
                    false,
                    currentState.pendingRevokes,
                    null);

            if (!store.saveState(next)) {
                // Encrypted save failed: immediately queue device-secret revocation so no active server
                // grant is orphaned.
                lastError = "credential_save_failed";
                GhostPushStore.RevokeItem rollbackItem = new GhostPushStore.RevokeItem(
                        req.installationId, res.generation, revokeSecret);
                GhostPushStore.StoredState rollbackState = currentState
                        .withStagedRegister(null, currentState.localRevision + 1L)
                        .withAddedPendingRevoke(rollbackItem, currentState.localRevision + 2L);
                if (!store.saveState(rollbackState)) {
                    stateSavePending = true;
                }
                resetBackoff();
                publish(rollbackState, true, jobEnsurePending);
                reconcileOnWriter(nowMs);
                return;
            }

            boolean racedDisableDuringSave;
            synchronized (disableMarkerLock) {
                if (disableSignalSeq.get() == regDisableSeq
                        && regDisableSeq == handledDisableSignalSeq) {
                    store.clearDisablePending();
                    racedDisableDuringSave = false;
                } else {
                    store.markDisablePending();
                    racedDisableDuringSave = true;
                }
            }
            if (racedDisableDuringSave) {
                currentState = next;
                stateSavePending = false;
                desiredEnable = false;
                desiredReplace = false;
                enableDeadlineMs = 0L;
                desiredEnableAccountId = null;
                conflictAccountId = null;
                deactivateStoredGrantForRevokeOnWriter();
                publish(currentState, true, false);
                reconcileOnWriter(nowMs);
                return;
            }

            stateSavePending = false;
            desiredEnable = false;
            desiredReplace = false;
            enableDeadlineMs = 0L;
            desiredEnableAccountId = null;
            conflictAccountId = null;
            lastError = null;
            resetBackoff();
            jobEnsurePending = !tryScheduleJob(next.pollIntervalSeconds);
            publish(next, true, jobEnsurePending);
            return;
        }

        if (opEpoch != intentEpoch) {
            reconcileOnWriter(nowMs);
            return;
        }

        if (res.kind == GhostPollEngine.RegisterKind.STALE_RENEWAL) {
            clearStagedRegisterAfterDefiniteRejectionOnWriter(revokeSecret);
            if (GhostPushStore.STATUS_ACTIVE.equals(currentState.status)
                    && equalsNullable(expectedGeneration, currentState.generation)) {
                GhostPushStore.StoredState invalidated =
                        currentState.withInvalidated(currentState.localRevision + 1L);
                if (!store.saveState(invalidated)) {
                    stateSavePending = true;
                }
                host.cancelScheduledJob();
                clearActiveNotificationAndTapOnWriter();
                jobEnsurePending = false;
                resetBackoff();
                publish(invalidated, true, false);
                if (stateSavePending) {
                    reconcileOnWriter(nowMs);
                }
            }
            return;
        }

        if (res.kind == GhostPollEngine.RegisterKind.CONFLICT_OTHER_DEVICE && wantInitialOrReplace && !req.replace) {
            clearStagedRegisterAfterDefiniteRejectionOnWriter(revokeSecret);
            desiredEnable = false;
            desiredReplace = false;
            enableDeadlineMs = 0L;
            desiredEnableAccountId = null;
            conflictAccountId = req.gameAccountId;
            lastError = res.errorCode;
            resetBackoff();
            publish(currentState, true, jobEnsurePending);
            return;
        }

        if (res.kind == GhostPollEngine.RegisterKind.REJECTED_NON_RETRYABLE) {
            clearStagedRegisterAfterDefiniteRejectionOnWriter(revokeSecret);
            lastError = res.errorCode;
            if (wantInitialOrReplace) {
                desiredEnable = false;
                desiredReplace = false;
                enableDeadlineMs = 0L;
                desiredEnableAccountId = null;
                resetBackoff();
            } else {
                scheduleBackoffOnWriter(60, nowMs);
            }
            publish(currentState, true, jobEnsurePending);
            return;
        }

        if (res.kind == GhostPollEngine.RegisterKind.RETRYABLE_CONFLICT
                || res.kind == GhostPollEngine.RegisterKind.RETRYABLE_ERROR) {
            lastError = res.errorCode;
            scheduleBackoffOnWriter(res.retryAfterSeconds, nowMs);
            publish(currentState, true, jobEnsurePending);
            return;
        }

        reconcileOnWriter(nowMs);
    }

    private void clearStagedRegisterAfterDefiniteRejectionOnWriter(String rejectedSecret) {
        if (currentState != null
                && currentState.stagedRegisterRevoke != null
                && equalsNullable(rejectedSecret, currentState.stagedRegisterRevoke.revokeSecret)) {
            GhostPushStore.StoredState cleaned =
                    currentState.withStagedRegister(null, currentState.localRevision + 1L);
            currentState = cleaned;
            if (!store.saveState(cleaned)) {
                stateSavePending = true;
            }
        }
    }

    private void deactivateStoredGrantForRevokeOnWriter() {
        long observedSeq = disableSignalSeq.get();
        cancelInFlightRegisterOnWriter();
        host.cancelScheduledJob();
        clearActiveNotificationAndTapOnWriter();
        jobEnsurePending = false;
        if (!loaded) {
            pendingDisableWhenLoaded = true;
            synchronized (disableMarkerLock) {
                if (!store.markDisablePending()) {
                    lastError = "state_save_failed";
                }
            }
            return;
        }
        if (currentState == null) {
            if (!stateSavePending) {
                clearDisablePendingIfNoNewerSignal(observedSeq);
            }
            return;
        }
        if (currentState.hasActiveRevokeMaterial()
                || currentState.stagedRegisterRevoke != null
                || !currentState.pendingRevokes.isEmpty()
                || stateSavePending
                || GhostPushStore.STATUS_ACTIVE.equals(currentState.status)
                || GhostPushStore.STATUS_INVALIDATED.equals(currentState.status)) {
            synchronized (disableMarkerLock) {
                store.markDisablePending();
            }
            GhostPushStore.StoredState deactivated =
                    currentState.withDeactivatedToRevokeQueue(currentState.localRevision + 1L);
            currentState = deactivated;
            if (!store.saveState(deactivated)) {
                stateSavePending = true;
                lastError = "state_save_failed";
            } else {
                stateSavePending = false;
                clearDisablePendingIfNoNewerSignal(observedSeq);
            }
        } else {
            clearDisablePendingIfNoNewerSignal(observedSeq);
        }
    }

    private void cancelInFlightRegisterOnWriter() {
        intentEpoch++;
        AtomicBoolean pollStopped = activePollStopped;
        if (pollStopped != null) {
            pollStopped.set(true);
        }
        if (registerOpInFlight) {
            AtomicBoolean stopped = activeNetworkStopped;
            GhostPollEngine.Transport transport = activeNetworkTransport;
            if (stopped != null) {
                stopped.set(true);
            }
            if (transport != null) {
                transport.cancel();
            }
        }
    }

    private void resetBackoff() {
        backoffFailures = 0;
        nextNetworkRetryAtMs = 0L;
    }

    private void scheduleBackoffOnWriter(int retryAfterSeconds, long nowMs) {
        int idx = Math.min(backoffFailures, BACKOFF_MS.length - 1);
        backoffFailures++;
        long retryAfterMs = Math.max(0L, retryAfterSeconds) * 1000L;
        long delayMs = Math.max(BACKOFF_MS[idx], retryAfterMs);
        nextNetworkRetryAtMs = nowMs + delayMs;
        scheduleReconcileAfter(delayMs);
    }

    private void scheduleReconcileAfter(long delayMs) {
        host.scheduleWriterDelayed(() -> reconcileOnWriter(host.currentTimeMillis()), delayMs);
    }

    GhostPushStore.StoredState readPollableSnapshotOnWriter(long nowMs) {
        return beginPollSnapshotOnWriter(nowMs, null);
    }

    GhostPushStore.StoredState beginPollSnapshotOnWriter(long nowMs, AtomicBoolean pollStopped) {
        if (pollStopped != null && pollStopped.get()) {
            return null;
        }
        ensureLoadedOnWriter(nowMs);
        if (!loaded) return null;
        if (pollOpInFlight && activePollStopped != null && activePollStopped.get()) {
            pollOpInFlight = false;
            activePollStopped = null;
        }
        if (networkOpInFlight || pollOpInFlight) {
            return null;
        }
        GhostPushStore.StoredState state = currentState;
        if (state == null || state.stagedRegisterRevoke != null || !state.pendingRevokes.isEmpty()) {
            return null;
        }
        if (!state.canPoll() || state.expiresAtMs <= nowMs) {
            if (!GhostPushStore.STATUS_TEMPORARILY_UNAVAILABLE.equals(state.status)) {
                host.cancelScheduledJob();
                jobEnsurePending = false;
            }
            return null;
        }
        if (pollStopped != null) {
            if (pollStopped.get()) {
                return null;
            }
            pollOpInFlight = true;
            activePollStopped = pollStopped;
        }
        return state;
    }

    void endPollOnWriter(AtomicBoolean pollStopped, long nowMs) {
        if (pollStopped != null && activePollStopped == pollStopped) {
            pollOpInFlight = false;
            activePollStopped = null;
            if (loaded) {
                reconcileOnWriter(nowMs);
            }
        }
    }

    boolean commitPollResultOnWriter(
            GhostPushStore.StoredState snapshot,
            GhostPollEngine.PollRunResult result,
            long nowMs,
            AtomicBoolean stopped) {
        boolean releasePoll = stopped != null && activePollStopped == stopped;
        if (releasePoll) {
            pollOpInFlight = false;
            activePollStopped = null;
        }
        try {
            if (result == null || (stopped != null && stopped.get())) {
                return true;
            }
            ensureLoadedOnWriter(nowMs);
            if (!loaded || !sameGrantSnapshot(currentState, snapshot)) {
                return false;
            }
            if (networkOpInFlight || currentState.stagedRegisterRevoke != null) {
                return true;
            }

            if (result.kind == GhostPollEngine.OutcomeKind.STOPPED) {
                return true;
            }
            if (result.kind == GhostPollEngine.OutcomeKind.RETRYABLE_ERROR) {
                return true;
            }
            if (result.kind == GhostPollEngine.OutcomeKind.UNAUTHORIZED) {
                GhostPushStore.StoredState invalidated =
                        currentState.withInvalidated(currentState.localRevision + 1L);
                if (!store.saveState(invalidated)) {
                    stateSavePending = true;
                }
                host.cancelScheduledJob();
                clearActiveNotificationAndTapOnWriter();
                jobEnsurePending = false;
                publish(invalidated, true, false);
                if (stateSavePending || !invalidated.pendingRevokes.isEmpty()) {
                    reconcileOnWriter(nowMs);
                }
                return false;
            }
            if (result.kind == GhostPollEngine.OutcomeKind.CURSOR_INVALID) {
                GhostPushStore.StoredState invalidCursorState =
                        currentState.withCursorInvalid(currentState.localRevision + 1L);
                if (!store.saveState(invalidCursorState)) {
                    return true;
                }
                host.cancelScheduledJob();
                jobEnsurePending = false;
                publish(invalidCursorState, true, false);
                reconcileOnWriter(nowMs);
                return false;
            }

            GhostPushStore.StoredState latest = currentState;
            if (latest.expiresAtMs <= nowMs) {
                GhostPushStore.StoredState expired =
                        latest.withInvalidated(latest.localRevision + 1L);
                store.saveState(expired);
                host.cancelScheduledJob();
                clearActiveNotificationAndTapOnWriter();
                jobEnsurePending = false;
                publish(expired, true, false);
                return false;
            }

            String nextCursor = GhostPollEngine.isValidCursor(result.nextCursor)
                    ? result.nextCursor
                    : latest.cursor;

            boolean hasCandidate = result.newestCandidate != null
                    && result.newestCandidate.expiresAtMs > nowMs;
            boolean quotaAllowed = GhostPollEngine.canPostNotification(
                    latest.lastNotifiedAtMs, latest.quotaUtcDay, latest.quotaCount, nowMs);
            boolean wasForeground = host.isGameForeground();

            if (hasCandidate && !wasForeground && quotaAllowed) {
                boolean canPost;
                try {
                    canPost = host.canPostNotifications();
                } catch (Throwable t) {
                    canPost = false;
                }
                if (!canPost) {
                    return false;
                }
                String tapId = generateTapId();
                GhostPushStore.TapRecord previousTap;
                synchronized (readLock) {
                    previousTap = currentTap;
                }
                GhostPushStore.TapRecord record = new GhostPushStore.TapRecord(
                        tapId,
                        result.newestCandidate.locator,
                        latest.accountId,
                        latest.generation,
                        result.newestCandidate.expiresAtMs,
                        nowMs,
                        0L,
                        false,
                        false);
                if (!store.saveTap(record)) {
                    return true;
                }
                boolean posted = false;
                if (!host.isGameForeground()) {
                    try {
                        posted = host.postNotification(tapId);
                    } catch (Throwable t) {
                        posted = false;
                    }
                } else {
                    // Game entered foreground before notification posted: roll back tap and advance
                    // cursor silently without burning daily notification quota.
                    restoreTapOnWriter(previousTap);
                    if (!nextCursor.equals(latest.cursor)) {
                        GhostPushStore.StoredState fgUpdated = latest.withCursorAndQuota(
                                nextCursor,
                                latest.lastNotifiedAtMs,
                                latest.quotaUtcDay,
                                latest.quotaCount,
                                latest.localRevision + 1L);
                        if (!store.saveState(fgUpdated)) {
                            return true;
                        }
                        publish(fgUpdated, true, jobEnsurePending);
                    }
                    return false;
                }
                if (posted) {
                    GhostPushStore.StoredState updated = latest.withCursorAndQuota(
                            nextCursor,
                            nowMs,
                            GhostPollEngine.utcDay(nowMs),
                            GhostPollEngine.nextQuotaCount(latest.quotaUtcDay, latest.quotaCount, nowMs),
                            latest.localRevision + 1L);
                    if (!store.saveState(updated)) {
                        host.cancelActiveNotification();
                        restoreTapOnWriter(previousTap);
                        return true;
                    }
                    if (pendingTapDeleteId != null && !tapId.equals(pendingTapDeleteId)) {
                        pendingTapDeleteId = null;
                    }
                    synchronized (readLock) {
                        currentTap = record;
                        ackingTapId = null;
                    }
                    publish(updated, true, jobEnsurePending);
                    return false;
                }

                // postNotification was attempted and failed/threw: roll back staged tap and NEVER
                // advance cursor or charge quota, even if foreground changed concurrently!
                restoreTapOnWriter(previousTap);
                return false;
            }

            if (!nextCursor.equals(latest.cursor)) {
                GhostPushStore.StoredState updated = latest.withCursorAndQuota(
                        nextCursor,
                        latest.lastNotifiedAtMs,
                        latest.quotaUtcDay,
                        latest.quotaCount,
                        latest.localRevision + 1L);
                if (!store.saveState(updated)) {
                    return true;
                }
                publish(updated, true, jobEnsurePending);
            }
            return false;
        } finally {
            if (releasePoll && loaded) {
                reconcileOnWriter(nowMs);
            }
        }
    }

    boolean postDebugNotificationOnWriter(String locator, long nowMs) {
        if (!DevOverrides.ALLOW_DEBUG_GHOST_SIMULATION || !GhostPollEngine.isValidLocator(locator)) {
            return false;
        }
        ensureLoadedOnWriter(nowMs);
        if (host.isGameForeground()) return false;
        GhostPushStore.StoredState state = currentState;
        String accountId = (state != null && GhostPushStore.STATUS_ACTIVE.equals(state.status)
                && state.expiresAtMs > nowMs) ? state.accountId : null;
        String generation = (state != null && GhostPushStore.STATUS_ACTIVE.equals(state.status)
                && state.expiresAtMs > nowMs) ? state.generation : null;
        String tapId = generateTapId();
        GhostPushStore.TapRecord previousTap;
        synchronized (readLock) {
            previousTap = currentTap;
        }
        GhostPushStore.TapRecord record = new GhostPushStore.TapRecord(
                tapId, locator, accountId, generation, nowMs + TAP_TTL_MS, nowMs, 0L, false, false);
        if (!store.saveTap(record)) return false;
        if (host.isGameForeground() || !host.postNotification(tapId)) {
            restoreTapOnWriter(previousTap);
            return false;
        }
        if (pendingTapDeleteId != null && !tapId.equals(pendingTapDeleteId)) {
            pendingTapDeleteId = null;
        }
        synchronized (readLock) {
            currentTap = record;
            ackingTapId = null;
        }
        return true;
    }

    boolean handleNotificationTapOnWriter(String tapId, long nowMs, boolean coldStart) {
        if (tapId == null || tapId.isEmpty()) return false;
        ensureLoadedOnWriter(nowMs);
        if (!loaded) return false;
        GhostPushStore.TapRecord tap;
        GhostPushStore.StoredState state;
        synchronized (readLock) {
            tap = currentTap;
            state = currentState;
        }
        if (tap == null || !tapId.equals(tap.tapId) || tap.tapped || tap.expiresAtMs <= nowMs) {
            return false;
        }
        if (!tapMatchesGrant(tap, state, nowMs)) {
            clearActiveNotificationAndTapOnWriter();
            return false;
        }
        GhostPushStore.TapRecord tapped = tap.markTapped(nowMs, coldStart);
        if (!store.saveTap(tapped)) {
            return false;
        }
        synchronized (readLock) {
            currentTap = tapped;
            ackingTapId = null;
        }
        return true;
    }

    String peekTapJson(long nowMs) {
        synchronized (readLock) {
            GhostPushStore.TapRecord tap = currentTap;
            GhostPushStore.StoredState state = currentState;
            if (!loaded || tap == null || !tap.tapped) return null;
            if (ackingTapId != null && ackingTapId.equals(tap.tapId)) return null;
            if (tap.expiresAtMs <= nowMs || (tap.tappedAtMs > 0L && nowMs - tap.tappedAtMs > TAP_TTL_MS)) {
                return null;
            }
            if (!tapMatchesGrant(tap, state, nowMs)) {
                return null;
            }
            try {
                return tap.toPeekJson().toString();
            } catch (JSONException e) {
                return null;
            }
        }
    }

    boolean beginAckTap(String tapId) {
        if (tapId == null || tapId.isEmpty()) return false;
        synchronized (readLock) {
            if (currentTap == null || !tapId.equals(currentTap.tapId)) {
                return false;
            }
            ackingTapId = tapId;
            return true;
        }
    }

    boolean ackTapOnWriter(String tapId) {
        if (tapId == null || tapId.isEmpty()) return false;
        ensureLoadedOnWriter(host.currentTimeMillis());
        synchronized (readLock) {
            if (currentTap == null || !tapId.equals(currentTap.tapId)) {
                return false;
            }
            ackingTapId = tapId;
        }
        if (!store.deleteTap()) {
            // Keep ackingTapId set so peekTapJson permanently hides this acknowledged tap while
            // reconcile retries deletion on disk.
            pendingTapDeleteId = tapId;
            scheduleReconcileAfter(BACKOFF_MS[0]);
            return false;
        }
        if (tapId.equals(pendingTapDeleteId)) {
            pendingTapDeleteId = null;
        }
        synchronized (readLock) {
            if (currentTap != null && tapId.equals(currentTap.tapId)) {
                currentTap = null;
            }
            if (tapId.equals(ackingTapId)) {
                ackingTapId = null;
            }
        }
        return true;
    }

    boolean consumePendingAutoLaunchOnWriter(long nowMs) {
        ensureLoadedOnWriter(nowMs);
        if (!loaded) return false;
        GhostPushStore.TapRecord tap;
        GhostPushStore.StoredState state;
        synchronized (readLock) {
            tap = currentTap;
            state = currentState;
        }
        if (tap == null || !tap.tapped || !tap.autoLaunchPending) {
            return false;
        }
        if (tap.expiresAtMs <= nowMs
                || (tap.tappedAtMs > 0L && nowMs - tap.tappedAtMs > TAP_TTL_MS)
                || !tapMatchesGrant(tap, state, nowMs)) {
            if (store.deleteTap()) {
                synchronized (readLock) {
                    currentTap = null;
                    ackingTapId = null;
                }
            }
            return false;
        }
        GhostPushStore.TapRecord consumed = tap.consumeAutoLaunch();
        if (!store.saveTap(consumed)) {
            return false;
        }
        synchronized (readLock) {
            currentTap = consumed;
        }
        return true;
    }

    void clearPendingAutoLaunchOnWriter() {
        ensureLoadedOnWriter(host.currentTimeMillis());
        GhostPushStore.TapRecord tap;
        synchronized (readLock) {
            tap = currentTap;
        }
        if (tap == null || !tap.autoLaunchPending) {
            return;
        }
        GhostPushStore.TapRecord updated = tap.consumeAutoLaunch();
        if (store.saveTap(updated)) {
            synchronized (readLock) {
                currentTap = updated;
            }
        }
    }

    void clearActiveNotificationAndTapOnWriter() {
        host.cancelActiveNotification();
        synchronized (readLock) {
            currentTap = null;
            ackingTapId = null;
        }
        store.deleteTap();
    }

    private void restoreTapOnWriter(GhostPushStore.TapRecord previousTap) {
        boolean previousAlreadyAcked;
        synchronized (readLock) {
            previousAlreadyAcked = previousTap != null
                    && (previousTap.tapId.equals(ackingTapId)
                    || previousTap.tapId.equals(pendingTapDeleteId));
        }
        if (previousTap == null || previousAlreadyAcked) {
            boolean deleted = store.deleteTap();
            synchronized (readLock) {
                currentTap = null;
                ackingTapId = deleted ? null : (previousTap != null ? previousTap.tapId : ackingTapId);
            }
            if (deleted) {
                pendingTapDeleteId = null;
            } else if (previousTap != null) {
                pendingTapDeleteId = previousTap.tapId;
                scheduleReconcileAfter(BACKOFF_MS[0]);
            }
            return;
        }
        if (store.saveTap(previousTap)) {
            boolean racedAck;
            synchronized (readLock) {
                racedAck = previousTap.tapId.equals(ackingTapId)
                        || previousTap.tapId.equals(pendingTapDeleteId);
                currentTap = previousTap;
                if (!racedAck) {
                    ackingTapId = null;
                }
            }
            if (racedAck) {
                if (store.deleteTap()) {
                    if (previousTap.tapId.equals(pendingTapDeleteId)) {
                        pendingTapDeleteId = null;
                    }
                    synchronized (readLock) {
                        if (currentTap != null && previousTap.tapId.equals(currentTap.tapId)) {
                            currentTap = null;
                        }
                        if (previousTap.tapId.equals(ackingTapId)) {
                            ackingTapId = null;
                        }
                    }
                } else {
                    pendingTapDeleteId = previousTap.tapId;
                    scheduleReconcileAfter(BACKOFF_MS[0]);
                }
            }
        } else {
            synchronized (readLock) {
                currentTap = null;
                ackingTapId = null;
            }
            store.deleteTap();
        }
    }

    private boolean tryScheduleJob(int intervalSeconds) {
        try {
            return host.schedulePeriodicJob(intervalSeconds);
        } catch (Throwable ignored) {
            return false;
        }
    }

    private void publish(
            GhostPushStore.StoredState state,
            boolean isLoaded,
            boolean isJobEnsurePending) {
        GhostPushStore.StoredState effective = state == null
                ? GhostPushStore.StoredState.empty(0L)
                : state;
        boolean isDisabling = !effective.pendingRevokes.isEmpty()
                || pendingDisableWhenLoaded
                || (stateSavePending && !GhostPushStore.STATUS_ACTIVE.equals(effective.status));
        PublishedSnapshot nextSnap = new PublishedSnapshot(
                isLoaded,
                isJobEnsurePending,
                effective.status,
                effective.accountId,
                effective.generation,
                effective.registrationVersion,
                effective.expiresAtMs,
                effective.cursorInvalid,
                desiredEnable,
                enableDeadlineMs,
                desiredEnableAccountId,
                isDisabling,
                conflictAccountId,
                lastError);
        synchronized (readLock) {
            currentState = effective;
            published = nextSnap;
        }
    }

    private static boolean sameGrantSnapshot(
            GhostPushStore.StoredState latest,
            GhostPushStore.StoredState snapshot) {
        if (latest == null || snapshot == null) return false;
        return latest.localRevision == snapshot.localRevision
                && latest.registrationVersion == snapshot.registrationVersion
                && GhostPushStore.STATUS_ACTIVE.equals(latest.status)
                && equalsNullable(latest.accountId, snapshot.accountId)
                && equalsNullable(latest.generation, snapshot.generation);
    }

    private static boolean tapMatchesGrant(
            GhostPushStore.TapRecord tap,
            GhostPushStore.StoredState state,
            long nowMs) {
        if (tap.accountId == null && tap.generation == null) {
            return DevOverrides.ALLOW_DEBUG_GHOST_SIMULATION;
        }
        if (state == null || !GhostPushStore.STATUS_ACTIVE.equals(state.status) || state.expiresAtMs <= nowMs) {
            return false;
        }
        if (tap.accountId != null && !tap.accountId.equals(state.accountId)) {
            return false;
        }
        if (tap.generation != null && !tap.generation.equals(state.generation)) {
            return false;
        }
        return true;
    }

    private static String normalizeNullable(String value) {
        if (value == null) return null;
        String trimmed = value.trim();
        return trimmed.isEmpty() ? null : trimmed;
    }

    private static boolean equalsNullable(String a, String b) {
        return a == null ? b == null : a.equals(b);
    }

    private static String generateTapId() {
        byte[] bytes = new byte[16];
        RNG.nextBytes(bytes);
        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes);
    }
}
