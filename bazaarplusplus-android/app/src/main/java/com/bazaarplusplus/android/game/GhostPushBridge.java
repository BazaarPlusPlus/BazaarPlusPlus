package com.bazaarplusplus.android.game;

import android.Manifest;
import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.Application;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.job.JobInfo;
import android.app.job.JobScheduler;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;

import com.bazaarplusplus.android.DevOverrides;
import com.bazaarplusplus.android.R;
import com.bazaarplusplus.android.diag.AppLog;

import org.json.JSONException;
import org.json.JSONObject;

import java.lang.ref.WeakReference;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;
import java.util.function.Consumer;

/**
 * Non-blocking JNI v1 bridge + Android host facade for background Ghost Battle notifications.
 * Installed in {@link com.bazaarplusplus.android.BppApplication#onCreate()}.
 */
public final class GhostPushBridge {
    static final String TAG = "BppGhostPush";
    static final int API_VERSION = 1;

    static final int PERM_UNKNOWN = 0;
    static final int PERM_DENIED = 1;
    static final int PERM_AUTHORIZED = 2;

    static final String CHANNEL_ID = "bpp_ghost_battles";
    static final int NOTIFICATION_ID = 0x42505002;
    static final int REQUEST_CODE_POST_NOTIFICATIONS = 0x4250;
    private static final long PERMISSION_FLIGHT_TIMEOUT_MS = 60_000L;
    private static final long TRANSIENT_RELOAD_INTERVAL_MS = 5_000L;
    private static final long MIN_POLL_PERIOD_MS = 15L * 60L * 1000L;
    private static final String PREFS_NAME = "ghost_push_ui";
    private static final String PREF_DENIED_ONCE = "post_notifications_denied";
    private static final String PREF_GRANTED_ONCE = "post_notifications_granted";

    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    private static final ScheduledExecutorService WRITER = Executors.newSingleThreadScheduledExecutor(r -> {
        Thread thread = new Thread(r, "bpp-ghost-push-state");
        thread.setDaemon(true);
        return thread;
    });
    private static final ExecutorService NETWORK = Executors.newSingleThreadExecutor(r -> {
        Thread thread = new Thread(r, "bpp-ghost-push-reg-net");
        thread.setDaemon(true);
        return thread;
    });

    @SuppressLint("StaticFieldLeak")
    private static volatile Application appContext;
    private static volatile GhostPushCoordinator coordinator;
    private static volatile WeakReference<Activity> resumedGame = new WeakReference<>(null);
    private static volatile boolean gameForeground;
    private static volatile boolean permissionRequestInFlight;
    private static volatile long permissionRequestStartedElapsedMs;
    private static volatile boolean prefsCached;
    private static volatile boolean cachedDeniedOnce;
    private static volatile boolean cachedGrantedOnce;
    private static final AtomicLong lastReloadKickElapsedMs = new AtomicLong(0L);

    private GhostPushBridge() {}

    public static void install(Application app) {
        if (app == null) return;
        appContext = app;
        primePermissionFlagsCache(app);
        GhostPushStore store = new GhostPushStore(app);
        coordinator = new GhostPushCoordinator(store, new AndroidHost(app));
        app.registerActivityLifecycleCallbacks(LIFECYCLE);
        WRITER.execute(() -> {
            GhostPushCoordinator coord = coordinator;
            if (coord != null) coord.ensureLoadedOnWriter(System.currentTimeMillis());
        });
    }

    /** JNI v1: returns 1 when the native Android Ghost push bridge is installed. */
    public static int apiVersion() {
        return appContext == null || coordinator == null ? 0 : API_VERSION;
    }

    /** JNI v1: true once the encrypted store has completed loading (distinguishes no-tap from unloaded). */
    public static boolean isLoaded() {
        GhostPushCoordinator coord = coordinator;
        if (appContext == null || coord == null) return false;
        kickReloadIfNeeded(coord);
        return coord.snapshot().loaded;
    }

    /** JNI v1: 0 = Unknown (including request in flight), 1 = Denied, 2 = Authorized. */
    public static int permissionState() {
        Application app = appContext;
        if (app == null) return PERM_DENIED;
        NotificationManager nm = app.getSystemService(NotificationManager.class);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            boolean runtimeGranted = app.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                    == PackageManager.PERMISSION_GRANTED;
            if (runtimeGranted) {
                permissionRequestInFlight = false;
                recordPermissionGranted(app);
                if (nm == null || !nm.areNotificationsEnabled()) {
                    return PERM_DENIED;
                }
                NotificationChannel channel = nm.getNotificationChannel(CHANNEL_ID);
                if (channel != null && channel.getImportance() == NotificationManager.IMPORTANCE_NONE) {
                    return PERM_DENIED;
                }
                return PERM_AUTHORIZED;
            }
            if (isPermissionFlightActive()) return PERM_UNKNOWN;
            if (wasPermissionDeniedOnce(app) || wasPermissionGrantedOnce(app)) {
                return PERM_DENIED;
            }
            return PERM_UNKNOWN;
        }
        if (nm == null || !nm.areNotificationsEnabled()) {
            return PERM_DENIED;
        }
        NotificationChannel channel = nm.getNotificationChannel(CHANNEL_ID);
        if (channel != null && channel.getImportance() == NotificationManager.IMPORTANCE_NONE) {
            return PERM_DENIED;
        }
        return PERM_AUTHORIZED;
    }

    /** JNI v1: requests POST_NOTIFICATIONS on the resumed GameActivity via Java main Looper. */
    public static boolean requestPermission() {
        Application app = appContext;
        if (app == null) return false;
        if (permissionState() == PERM_AUTHORIZED) {
            return true;
        }
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) {
            return false;
        }
        if (app.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                == PackageManager.PERMISSION_GRANTED) {
            return false;
        }
        if (isPermissionFlightActive()) {
            return true;
        }
        Activity activity = resumedGame.get();
        if (!gameForeground || activity == null || activity.isFinishing() || activity.isDestroyed()) {
            return false;
        }
        permissionRequestInFlight = true;
        permissionRequestStartedElapsedMs = SystemClock.elapsedRealtime();
        MAIN.post(() -> {
            Activity current = resumedGame.get();
            if (!gameForeground || current == null || current.isFinishing() || current.isDestroyed()) {
                permissionRequestInFlight = false;
                return;
            }
            try {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    current.requestPermissions(
                            new String[] { Manifest.permission.POST_NOTIFICATIONS },
                            REQUEST_CODE_POST_NOTIFICATIONS);
                }
            } catch (Throwable t) {
                permissionRequestInFlight = false;
                AppLog.i(TAG, "requestPermissions failed: " + t.getClass().getSimpleName());
            }
        });
        return true;
    }

    /** Called via reflection from GameActivity.onRequestPermissionsResult in bridge.dex. */
    public static void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        if (requestCode != REQUEST_CODE_POST_NOTIFICATIONS) return;
        permissionRequestInFlight = false;
        Application app = appContext;
        if (app == null) return;
        if (permissions != null && grantResults != null) {
            boolean granted = false;
            for (int i = 0; i < permissions.length && i < grantResults.length; i++) {
                if (Manifest.permission.POST_NOTIFICATIONS.equals(permissions[i])
                        && grantResults[i] == PackageManager.PERMISSION_GRANTED) {
                    granted = true;
                    break;
                }
            }
            if (granted) {
                recordPermissionGranted(app);
            } else if (permissions.length > 0 && grantResults.length > 0) {
                setPermissionFlag(app, PREF_DENIED_ONCE, true);
            }
        }
        GhostPushCoordinator coord = coordinator;
        if (coord != null) {
            WRITER.execute(() -> coord.onPermissionResultOnWriter(System.currentTimeMillis()));
        }
    }

    /** JNI v1: non-blocking session sync from managed host ("signed_in", "signed_out", "unavailable"). */
    public static boolean syncSessionJson(String sessionJson) {
        GhostPushCoordinator coord = coordinator;
        if (appContext == null || coord == null || sessionJson == null || sessionJson.isEmpty()) {
            return false;
        }
        final GhostPushCoordinator.SessionKind kind;
        final String accountId;
        final String gameToken;
        final String authProvider;
        final String platform;
        final String flavor;
        try {
            JSONObject obj = new JSONObject(sessionJson);
            String rawState = obj.optString("state", "unavailable");
            if ("signed_in".equals(rawState)) {
                kind = GhostPushCoordinator.SessionKind.SIGNED_IN;
            } else if ("signed_out".equals(rawState)) {
                kind = GhostPushCoordinator.SessionKind.SIGNED_OUT;
            } else {
                kind = GhostPushCoordinator.SessionKind.UNAVAILABLE;
            }
            accountId = obj.optString("account_id", "");
            gameToken = obj.optString("game_token", "");
            authProvider = obj.optString("auth_provider", "sdk");
            platform = obj.optString("platform", "");
            flavor = obj.optString("flavor", "");
        } catch (JSONException e) {
            return false;
        }
        if (kind == GhostPushCoordinator.SessionKind.SIGNED_OUT
                && !coord.markDisableIntentSynchronously()) {
            return false;
        }
        WRITER.execute(() -> coord.syncSessionOnWriter(
                kind, accountId, gameToken, authProvider, platform, flavor, System.currentTimeMillis()));
        return true;
    }

    /** JNI v1: non-blocking user toggle intent from Settings Dock. */
    public static boolean setEnabled(boolean enable, boolean replace) {
        GhostPushCoordinator coord = coordinator;
        if (appContext == null || coord == null) return false;
        if (!enable && !coord.markDisableIntentSynchronously()) {
            WRITER.execute(() -> coord.setEnabledOnWriter(false, false, System.currentTimeMillis()));
            return false;
        }
        WRITER.execute(() -> coord.setEnabledOnWriter(enable, replace, System.currentTimeMillis()));
        return true;
    }

    /** JNI v1: integer mode overload (0 = disable, 1 = enable, 2 = enable with replace). */
    public static boolean setEnabledMode(int mode) {
        return setEnabled(mode > 0, mode == 2);
    }

    /** JNI v1: lock-free integer GhostPushUiState projection (0..7) for Settings Dock. */
    public static int uiState(String currentAccountId) {
        GhostPushCoordinator coord = coordinator;
        if (appContext == null || coord == null) {
            return GhostPushCoordinator.UI_UNAVAILABLE;
        }
        kickReloadIfNeeded(coord);
        int perm = permissionState();
        GhostPushCoordinator.PublishedSnapshot snap = coord.snapshot();
        long nowMs = System.currentTimeMillis();
        if (snap.enabling && nowMs < snap.enableDeadlineMs && perm == PERM_AUTHORIZED) {
            kickThrottledReconcile(coord);
        }
        return coord.computeUiState(currentAccountId, perm, nowMs);
    }

    /** JNI v1 / diagnostics: lock-free public status JSON (never contains bearer token or revoke secret). */
    public static String stateJson() {
        GhostPushCoordinator coord = coordinator;
        if (coord == null) {
            return "{\"loaded\":false,\"status\":\"temporarily_unavailable\",\"ui_state_code\":0}";
        }
        kickReloadIfNeeded(coord);
        return coord.diagnosticStateJson(permissionState(), System.currentTimeMillis());
    }

    /** JNI v1: lock-free read of the latest valid tapped notification payload JSON, or null. */
    public static String peekTapJson() {
        GhostPushCoordinator coord = coordinator;
        return coord == null ? null : coord.peekTapJson(System.currentTimeMillis());
    }

    /** JNI v1: non-blocking tap acknowledgement (hides tap immediately in memory and deletes tap.json on writer). */
    public static boolean ackTap(String tapId) {
        GhostPushCoordinator coord = coordinator;
        if (coord == null || tapId == null || tapId.isEmpty()) return false;
        if (!coord.beginAckTap(tapId)) return false;
        WRITER.execute(() -> coord.ackTapOnWriter(tapId));
        return true;
    }

    /** Non-blocking cold-start auto-launch check invoked by LauncherActivity on the UI thread. */
    public static void consumePendingAutoLaunchAsync(Consumer<Boolean> callback) {
        GhostPushCoordinator coord = coordinator;
        if (coord == null) {
            if (callback != null) MAIN.post(() -> callback.accept(false));
            return;
        }
        WRITER.execute(() -> {
            boolean ok = coord.consumePendingAutoLaunchOnWriter(System.currentTimeMillis());
            if (callback != null) {
                MAIN.post(() -> callback.accept(ok));
            }
        });
    }

    /** Non-blocking clear of pending auto-launch when manual Play is tapped or launcher check fails. */
    public static void clearPendingAutoLaunch() {
        GhostPushCoordinator coord = coordinator;
        if (coord == null) return;
        WRITER.execute(coord::clearPendingAutoLaunchOnWriter);
    }

    /** Non-blocking notification tap persistence before GhostNotificationRouterActivity routes. */
    static void handleNotificationTapAsync(String tapId, boolean coldStart, Consumer<Boolean> callback) {
        GhostPushCoordinator coord = coordinator;
        if (coord == null || tapId == null || tapId.isEmpty()) {
            if (callback != null) MAIN.post(() -> callback.accept(false));
            return;
        }
        WRITER.execute(() -> {
            boolean committed = coord.handleNotificationTapOnWriter(
                    tapId, System.currentTimeMillis(), coldStart);
            if (callback != null) {
                MAIN.post(() -> callback.accept(committed));
            }
        });
    }

    static boolean shouldStartPollJob() {
        GhostPushCoordinator coord = coordinator;
        return coord != null && coord.shouldStartPollJob();
    }

    /**
     * Executes one scheduled background poll pass against {@code GET /ghost-battles/inbox/poll}.
     * Invoked strictly on a background worker thread (never on {@link #MAIN} or {@link #WRITER}).
     */
    static boolean runScheduledPoll(
            Context context,
            GhostPollEngine.Transport transport,
            AtomicBoolean osStopped) {
        GhostPushCoordinator coord = coordinator;
        if (coord == null || (osStopped != null && osStopped.get())) {
            return false;
        }
        AtomicBoolean pollLease = new AtomicBoolean(false);
        GhostPollEngine.Transport effectiveTransport = new GhostPollEngine.Transport() {
            @Override
            public GhostPollEngine.HttpResponse request(
                    String method,
                    String url,
                    String bearerToken,
                    String jsonBody,
                    AtomicBoolean stopped) throws java.io.IOException {
                if ((osStopped != null && osStopped.get()) || pollLease.get()) {
                    pollLease.set(true);
                    throw new java.io.IOException("stopped");
                }
                try {
                    GhostPollEngine.HttpResponse response =
                            transport.request(method, url, bearerToken, jsonBody, pollLease);
                    if (osStopped != null && osStopped.get()) {
                        pollLease.set(true);
                        throw new java.io.IOException("stopped");
                    }
                    return response;
                } catch (java.io.IOException e) {
                    if (osStopped != null && osStopped.get()) {
                        pollLease.set(true);
                    }
                    throw e;
                }
            }

            @Override
            public void cancel() {
                transport.cancel();
            }
        };
        try {
            GhostPushStore.StoredState snapshot = callOnWriterFromBackground(
                    () -> {
                        if (osStopped != null && osStopped.get()) {
                            pollLease.set(true);
                        }
                        return coord.beginPollSnapshotOnWriter(
                                System.currentTimeMillis(), pollLease);
                    },
                    5000L,
                    null);
            if (snapshot == null) {
                return !coord.snapshot().loaded;
            }
            if (osStopped != null && osStopped.get()) {
                pollLease.set(true);
                return true;
            }
            if (pollLease.get()) {
                return coord.shouldStartPollJob();
            }
            String rawOrigin = context == null ? null : DevOverrides.ghostPollOrigin(context);
            String origin = GhostPollEngine.normalizeOrigin(rawOrigin);
            GhostPollEngine.PollRunResult result = GhostPollEngine.poll(
                    effectiveTransport,
                    origin,
                    snapshot.pollToken,
                    snapshot.cursor,
                    System.currentTimeMillis(),
                    pollLease);
            if (osStopped != null && osStopped.get()) {
                pollLease.set(true);
                return true;
            }
            if (pollLease.get()) {
                return coord.shouldStartPollJob();
            }
            return callOnWriterFromBackground(
                    () -> {
                        if (osStopped != null && osStopped.get()) {
                            pollLease.set(true);
                        }
                        return coord.commitPollResultOnWriter(
                                snapshot, result, System.currentTimeMillis(), pollLease);
                    },
                    5000L,
                    true);
        } finally {
            pollLease.set(true);
            WRITER.execute(() -> coord.endPollOnWriter(pollLease, System.currentTimeMillis()));
        }
    }

    static GhostPushCoordinator coordinatorForPackage() {
        return coordinator;
    }

    static void postDebugNotificationAsync(String locator, Consumer<Boolean> callback) {
        GhostPushCoordinator coord = coordinator;
        if (coord == null || !GhostPollEngine.isValidLocator(locator)) {
            if (callback != null) callback.accept(false);
            return;
        }
        WRITER.execute(() -> {
            boolean posted = coord.postDebugNotificationOnWriter(locator, System.currentTimeMillis());
            if (callback != null) callback.accept(posted);
        });
    }

    private static void kickReloadIfNeeded(GhostPushCoordinator coord) {
        GhostPushCoordinator.PublishedSnapshot snap = coord.snapshot();
        if (!snap.loaded || snap.jobEnsurePending) {
            kickThrottledReconcile(coord);
        }
    }

    private static void kickThrottledReconcile(GhostPushCoordinator coord) {
        long now = SystemClock.elapsedRealtime();
        long prev = lastReloadKickElapsedMs.get();
        if ((prev == 0L || now - prev >= TRANSIENT_RELOAD_INTERVAL_MS)
                && lastReloadKickElapsedMs.compareAndSet(prev, now)) {
            WRITER.execute(() -> coord.reconcileOnWriter(System.currentTimeMillis()));
        }
    }

    private static <T> T callOnWriterFromBackground(Callable<T> task, long timeoutMs, T fallback) {
        try {
            Future<T> future = WRITER.submit(task);
            return future.get(timeoutMs, TimeUnit.MILLISECONDS);
        } catch (Exception e) {
            return fallback;
        }
    }

    private static boolean isPermissionFlightActive() {
        if (!permissionRequestInFlight) return false;
        long elapsed = SystemClock.elapsedRealtime() - permissionRequestStartedElapsedMs;
        if (elapsed > PERMISSION_FLIGHT_TIMEOUT_MS) {
            permissionRequestInFlight = false;
            return false;
        }
        return true;
    }

    private static void primePermissionFlagsCache(Context context) {
        if (prefsCached || context == null) return;
        SharedPreferences prefs = getPrefs(context);
        cachedDeniedOnce = prefs.getBoolean(PREF_DENIED_ONCE, false);
        cachedGrantedOnce = prefs.getBoolean(PREF_GRANTED_ONCE, false);
        prefsCached = true;
    }

    private static boolean wasPermissionDeniedOnce(Context context) {
        primePermissionFlagsCache(context);
        return cachedDeniedOnce;
    }

    private static boolean wasPermissionGrantedOnce(Context context) {
        primePermissionFlagsCache(context);
        return cachedGrantedOnce;
    }

    private static void recordPermissionGranted(Context context) {
        primePermissionFlagsCache(context);
        if (cachedGrantedOnce && !cachedDeniedOnce) return;
        cachedGrantedOnce = true;
        cachedDeniedOnce = false;
        getPrefs(context).edit()
                .putBoolean(PREF_GRANTED_ONCE, true)
                .putBoolean(PREF_DENIED_ONCE, false)
                .apply();
    }

    private static void setPermissionFlag(Context context, String key, boolean value) {
        primePermissionFlagsCache(context);
        if (PREF_DENIED_ONCE.equals(key)) {
            if (cachedDeniedOnce == value) return;
            cachedDeniedOnce = value;
        } else if (PREF_GRANTED_ONCE.equals(key)) {
            if (cachedGrantedOnce == value) return;
            cachedGrantedOnce = value;
        }
        getPrefs(context).edit().putBoolean(key, value).apply();
    }

    private static SharedPreferences getPrefs(Context context) {
        return context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE);
    }

    static boolean schedulePeriodicJob(Context context, int intervalSeconds) {
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        if (scheduler == null) return false;
        long periodMs = Math.max(MIN_POLL_PERIOD_MS, intervalSeconds * 1000L);
        ComponentName service = new ComponentName(context, GhostInboxPollJobService.class);
        JobInfo existing = scheduler.getPendingJob(GhostInboxPollJobService.JOB_ID);
        if (existing != null
                && existing.isPeriodic()
                && existing.getIntervalMillis() == periodMs
                && service.equals(existing.getService())) {
            return true;
        }
        JobInfo info = new JobInfo.Builder(GhostInboxPollJobService.JOB_ID, service)
                .setPeriodic(periodMs)
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                .setPersisted(true)
                .build();
        return scheduler.schedule(info) == JobScheduler.RESULT_SUCCESS;
    }

    static void cancelScheduledJob(Context context) {
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        if (scheduler != null) {
            scheduler.cancel(GhostInboxPollJobService.JOB_ID);
        }
    }

    static void ensureNotificationChannel(Context context, NotificationManager nm) {
        if (nm.getNotificationChannel(CHANNEL_ID) != null) return;
        NotificationChannel channel = new NotificationChannel(
                CHANNEL_ID,
                context.getString(R.string.ghost_push_channel_name),
                NotificationManager.IMPORTANCE_DEFAULT);
        channel.setDescription(context.getString(R.string.ghost_push_channel_description));
        nm.createNotificationChannel(channel);
    }

    static boolean canPostNotifications(Context context) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED) {
            return false;
        }
        NotificationManager nm = context.getSystemService(NotificationManager.class);
        if (nm == null || !nm.areNotificationsEnabled()) {
            return false;
        }
        ensureNotificationChannel(context, nm);
        NotificationChannel ch = nm.getNotificationChannel(CHANNEL_ID);
        return ch == null || ch.getImportance() != NotificationManager.IMPORTANCE_NONE;
    }

    static boolean postLocalNotification(Context context, String tapId) {
        if (!canPostNotifications(context)) {
            return false;
        }
        NotificationManager nm = context.getSystemService(NotificationManager.class);
        if (nm == null) {
            return false;
        }

        Intent tapIntent = new Intent(context, GhostNotificationRouterActivity.class)
                .setData(android.net.Uri.parse("bpp://ghost-tap/" + tapId))
                .putExtra(GhostNotificationRouterActivity.EXTRA_TAP_ID, tapId)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        int requestCode = (tapId.hashCode() & 0x7fffffff);
        PendingIntent contentIntent = PendingIntent.getActivity(
                context,
                requestCode,
                tapIntent,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);

        String title = context.getString(R.string.ghost_push_notification_title);
        String body = context.getString(R.string.ghost_push_notification_body);
        Notification notification = new Notification.Builder(context, CHANNEL_ID)
                .setSmallIcon(R.drawable.bpp_mark)
                .setContentTitle(title)
                .setContentText(body)
                .setStyle(new Notification.BigTextStyle().bigText(body))
                .setContentIntent(contentIntent)
                .setAutoCancel(true)
                .setVisibility(Notification.VISIBILITY_PRIVATE)
                .setCategory(Notification.CATEGORY_STATUS)
                .setOnlyAlertOnce(true)
                .build();
        nm.notify(NOTIFICATION_ID, notification);
        return true;
    }

    /**
     * Cancels any active Ghost Battle notification using the host {@link Context} (NEVER a
     * {@link GameContext}-wrapped {@code GameActivity}, which reports the game's package name to
     * {@link NotificationManager} and triggers a {@link SecurityException}).
     */
    static void cancelNotificationSafely(Context host) {
        if (host == null) return;
        try {
            NotificationManager nm =
                    (NotificationManager) host.getSystemService(Context.NOTIFICATION_SERVICE);
            if (nm != null) {
                nm.cancel(NOTIFICATION_ID);
            }
        } catch (Throwable t) {
            AppLog.i(TAG, "cancel notification ignored: " + t.getClass().getSimpleName());
        }
    }

    private static final class AndroidHost implements GhostPushCoordinator.Host {
        private final Application app;

        AndroidHost(Application app) {
            this.app = app;
        }

        @Override
        public boolean isGameForeground() {
            return gameForeground;
        }

        @Override
        public int permissionState() {
            return GhostPushBridge.permissionState();
        }

        @Override
        public boolean requestPermission() {
            return GhostPushBridge.requestPermission();
        }

        @Override
        public boolean canPostNotifications() {
            return GhostPushBridge.canPostNotifications(app);
        }

        @Override
        public boolean schedulePeriodicJob(int intervalSeconds) {
            return GhostPushBridge.schedulePeriodicJob(app, intervalSeconds);
        }

        @Override
        public void cancelScheduledJob() {
            GhostPushBridge.cancelScheduledJob(app);
        }

        @Override
        public void cancelActiveNotification() {
            cancelNotificationSafely(app);
        }

        @Override
        public boolean postNotification(String tapId) {
            return GhostPushBridge.postLocalNotification(app, tapId);
        }

        @Override
        public String pollOrigin() {
            return GhostPollEngine.normalizeOrigin(DevOverrides.ghostPollOrigin(app));
        }

        @Override
        public GhostPollEngine.Transport createTransport() {
            return new GhostPollEngine.UrlConnectionTransport();
        }

        @Override
        public void runNetwork(Runnable task) {
            NETWORK.execute(task);
        }

        @Override
        public void scheduleWriterDelayed(Runnable task, long delayMs) {
            if (delayMs <= 0L) {
                WRITER.execute(task);
            } else {
                WRITER.schedule(task, delayMs, TimeUnit.MILLISECONDS);
            }
        }
    }

    static Application.ActivityLifecycleCallbacks lifecycleCallbacks() {
        return LIFECYCLE;
    }

    static void setAppContextForTest(Application app) {
        appContext = app;
    }

    static void setCoordinatorForTest(GhostPushCoordinator coord) {
        coordinator = coord;
    }

    static void flushWriterForTest() throws Exception {
        WRITER.submit(() -> {}).get(5, TimeUnit.SECONDS);
    }

    static boolean isGameForegroundForTest() {
        return gameForeground;
    }

    private static final Application.ActivityLifecycleCallbacks LIFECYCLE =
            new Application.ActivityLifecycleCallbacks() {
                private boolean isGameActivity(Activity activity) {
                    return activity != null
                            && GameSession.GAME_ACTIVITY.equals(activity.getClass().getName());
                }

                @Override
                public void onActivityCreated(Activity activity, Bundle savedInstanceState) {}

                @Override
                public void onActivityStarted(Activity activity) {}

                @Override
                public void onActivityResumed(Activity activity) {
                    if (isGameActivity(activity)) {
                        resumedGame = new WeakReference<>(activity);
                        gameForeground = true;
                        cancelNotificationSafely(appContext);
                    }
                }

                @Override
                public void onActivityPaused(Activity activity) {
                    if (isGameActivity(activity) && resumedGame.get() == activity) {
                        resumedGame = new WeakReference<>(null);
                        gameForeground = false;
                    }
                }

                @Override
                public void onActivityStopped(Activity activity) {
                    if (isGameActivity(activity) && resumedGame.get() == activity) {
                        resumedGame = new WeakReference<>(null);
                        gameForeground = false;
                    }
                }

                @Override
                public void onActivitySaveInstanceState(Activity activity, Bundle outState) {}

                @Override
                public void onActivityDestroyed(Activity activity) {
                    if (isGameActivity(activity) && resumedGame.get() == activity) {
                        resumedGame = new WeakReference<>(null);
                        gameForeground = false;
                    }
                }
            };
}
