package com.bazaarplusplus.android.game;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.Application;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.HapticFeedbackConstants;
import android.view.View;
import android.view.Window;

import java.lang.ref.WeakReference;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * UI-thread haptic bridge for the Android mod. Uses View.performHapticFeedback so no VIBRATE
 * permission is needed and the Android system touch-feedback toggle is respected.
 */
public final class HapticsBridge {
    static final int CUE_SOFT_TICK = 0;
    static final int CUE_BUTTON_TAP = 1;
    static final int CUE_EVENT_SELECT = 2;
    static final int CUE_CARD_DROP = 3;
    static final int CUE_COIN_CLINK = 4;
    static final int CUE_REROLL = 5;
    static final int CUE_UPGRADE_SPARK = 6;
    static final int CUE_SOFT_REJECT = 7;
    static final int CUE_COMBAT_IMPACT_WIN = 8;
    static final int CUE_COMBAT_IMPACT_LOSS = 9;
    static final int CUE_VICTORY_BANNER = 10;
    static final int CUE_DEFEAT_BANNER = 11;
    static final long MAX_DISPATCH_AGE_MS = 150L;

    private static final Object LOCK = new Object();
    private static final AtomicInteger GENERATION = new AtomicInteger();
    private static WeakReference<Activity> resumedGameActivity = new WeakReference<>(null);
    private static Handler mainHandler;
    private static boolean installed;

    private HapticsBridge() {}

    public static void install(Application app) {
        synchronized (LOCK) {
            if (installed) return;
            installed = true;
        }
        app.registerActivityLifecycleCallbacks(new Application.ActivityLifecycleCallbacks() {
            @Override
            public void onActivityCreated(Activity activity, Bundle savedInstanceState) {}

            @Override
            public void onActivityStarted(Activity activity) {}

            @Override
            public void onActivityResumed(Activity activity) {
                if (isGameActivity(activity)) {
                    synchronized (LOCK) {
                        resumedGameActivity = new WeakReference<>(activity);
                        GENERATION.incrementAndGet();
                    }
                }
            }

            @Override
            public void onActivityPaused(Activity activity) {
                clearIfCurrent(activity);
            }

            @Override
            public void onActivityStopped(Activity activity) {
                clearIfCurrent(activity);
            }

            @Override
            public void onActivitySaveInstanceState(Activity activity, Bundle outState) {}

            @Override
            public void onActivityDestroyed(Activity activity) {
                clearIfCurrent(activity);
            }
        });
    }

    /** Called via JNI from the Android mod; signature (I)Z must stay stable. */
    public static boolean tryHaptic(int cue) {
        int effect = resolveEffect(cue, Build.VERSION.SDK_INT);
        if (effect < 0) return false;

        final Activity activity;
        final int generation;
        final Handler handler;
        synchronized (LOCK) {
            activity = resumedGameActivity.get();
            generation = GENERATION.get();
            if (mainHandler == null) {
                Looper mainLooper = Looper.getMainLooper();
                if (mainLooper != null) mainHandler = new Handler(mainLooper);
            }
            handler = mainHandler;
        }
        if (activity == null || activity.isFinishing() || activity.isDestroyed()) return false;

        final long enqueuedAt = SystemClock.uptimeMillis();
        Looper mainLooper = Looper.getMainLooper();
        if (mainLooper != null && Looper.myLooper() == mainLooper) {
            return performOnUiThread(activity, generation, enqueuedAt, effect);
        }
        if (handler == null) return false;
        return handler.post(() -> performOnUiThread(activity, generation, enqueuedAt, effect));
    }

    @SuppressLint("InlinedApi")
    static int resolveEffect(int cue, int sdkInt) {
        switch (cue) {
            case CUE_SOFT_TICK:
                return HapticFeedbackConstants.CLOCK_TICK;
            case CUE_BUTTON_TAP:
                return HapticFeedbackConstants.KEYBOARD_TAP;
            case CUE_EVENT_SELECT:
                return HapticFeedbackConstants.CONTEXT_CLICK;
            case CUE_CARD_DROP:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.GESTURE_END
                        : HapticFeedbackConstants.VIRTUAL_KEY;
            case CUE_COIN_CLINK:
                return HapticFeedbackConstants.VIRTUAL_KEY;
            case CUE_REROLL:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.GESTURE_START
                        : HapticFeedbackConstants.CONTEXT_CLICK;
            case CUE_UPGRADE_SPARK:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.CONFIRM
                        : HapticFeedbackConstants.CONTEXT_CLICK;
            case CUE_SOFT_REJECT:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.REJECT
                        : HapticFeedbackConstants.LONG_PRESS;
            case CUE_COMBAT_IMPACT_WIN:
                return HapticFeedbackConstants.LONG_PRESS;
            case CUE_COMBAT_IMPACT_LOSS:
                return HapticFeedbackConstants.CONTEXT_CLICK;
            case CUE_VICTORY_BANNER:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.CONFIRM
                        : HapticFeedbackConstants.VIRTUAL_KEY;
            case CUE_DEFEAT_BANNER:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.REJECT
                        : HapticFeedbackConstants.LONG_PRESS;
            default:
                return -1;
        }
    }

    static boolean isFresh(long nowUptimeMs, long enqueuedUptimeMs) {
        long age = nowUptimeMs - enqueuedUptimeMs;
        return age >= 0L && age <= MAX_DISPATCH_AGE_MS;
    }

    private static boolean performOnUiThread(
            Activity activity,
            int expectedGeneration,
            long enqueuedAt,
            int effect
    ) {
        if (!isFresh(SystemClock.uptimeMillis(), enqueuedAt)) return false;
        synchronized (LOCK) {
            if (GENERATION.get() != expectedGeneration || resumedGameActivity.get() != activity) {
                return false;
            }
        }
        if (activity.isFinishing() || activity.isDestroyed()) return false;
        Window window = activity.getWindow();
        if (window == null) return false;
        View decor = window.getDecorView();
        if (decor == null || !decor.isAttachedToWindow() || !decor.hasWindowFocus()) return false;
        return decor.performHapticFeedback(effect);
    }

    private static boolean isGameActivity(Activity activity) {
        return activity != null && GameSession.GAME_ACTIVITY.equals(activity.getClass().getName());
    }

    private static void clearIfCurrent(Activity activity) {
        if (!isGameActivity(activity)) return;
        synchronized (LOCK) {
            if (resumedGameActivity.get() == activity) {
                resumedGameActivity = new WeakReference<>(null);
                GENERATION.incrementAndGet();
            }
        }
    }
}
