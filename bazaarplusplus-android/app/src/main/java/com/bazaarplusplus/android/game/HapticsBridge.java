package com.bazaarplusplus.android.game;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.Application;
import android.content.Context;
import android.media.AudioAttributes;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.os.VibrationAttributes;
import android.os.VibrationEffect;
import android.os.Vibrator;
import android.os.VibratorManager;
import android.provider.Settings;
import android.view.HapticFeedbackConstants;
import android.view.View;
import android.view.Window;

import java.lang.ref.WeakReference;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * UI-thread haptic bridge for the Android mod. Uses Android 11+ VibrationEffect.Composition
 * primitives on linear-motor hardware (via the host Application Context so VIBRATE checks match
 * this app's package) and falls back to View.performHapticFeedback on older or non-primitive motors.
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
    static final int CUE_COUNT = 12;
    static final long MAX_DISPATCH_AGE_MS = 150L;

    static final int CAP_TICK = 1;
    static final int CAP_CLICK = 1 << 1;
    static final int CAP_QUICK_RISE = 1 << 2;
    static final int CAP_QUICK_FALL = 1 << 3;
    static final int CAP_LOW_TICK = 1 << 4;
    static final int CAP_THUD = 1 << 5;
    static final int CAP_API_30_ALL = CAP_TICK | CAP_CLICK | CAP_QUICK_RISE | CAP_QUICK_FALL;
    static final int CAP_API_31_ALL = CAP_API_30_ALL | CAP_LOW_TICK | CAP_THUD;

    static final class PrimitiveStep {
        final int primitiveId;
        final float scale;
        final int delayMs;

        PrimitiveStep(int primitiveId, float scale, int delayMs) {
            this.primitiveId = primitiveId;
            this.scale = scale;
            this.delayMs = delayMs;
        }
    }

    private static final int LEGACY_TOUCH_DISABLED = 0;
    private static final int LEGACY_TOUCH_ENABLED = 1;
    private static final int LEGACY_TOUCH_UNREADABLE = -1;

    private static final Object LOCK = new Object();
    private static final AtomicInteger GENERATION = new AtomicInteger();
    private static WeakReference<Activity> resumedGameActivity = new WeakReference<>(null);
    @SuppressLint("StaticFieldLeak")
    private static Context hostContext;
    private static Handler mainHandler;
    private static boolean installed;

    private static boolean vibratorProbed;
    private static volatile Vibrator cachedVibrator;
    private static int cachedSupportedCaps;
    private static final VibrationEffect[] CACHED_EFFECTS = new VibrationEffect[CUE_COUNT];

    private HapticsBridge() {}

    public static void install(Application app) {
        synchronized (LOCK) {
            if (installed) return;
            installed = true;
            Context appContext = app.getApplicationContext();
            hostContext = appContext != null ? appContext : app;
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
        int fallbackEffect = resolveEffect(cue, Build.VERSION.SDK_INT);
        if (fallbackEffect < 0) return false;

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
            return performOnUiThread(activity, generation, enqueuedAt, cue, fallbackEffect);
        }
        if (handler == null) return false;
        return handler.post(() -> performOnUiThread(activity, generation, enqueuedAt, cue, fallbackEffect));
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

    @SuppressLint("InlinedApi")
    static PrimitiveStep[] resolvePrimitives(int cue, int supportedCaps) {
        boolean hasTick = (supportedCaps & CAP_TICK) != 0;
        boolean hasClick = (supportedCaps & CAP_CLICK) != 0;
        boolean hasRise = (supportedCaps & CAP_QUICK_RISE) != 0;
        boolean hasFall = (supportedCaps & CAP_QUICK_FALL) != 0;
        boolean hasLowTick = (supportedCaps & CAP_LOW_TICK) != 0;
        boolean hasThud = (supportedCaps & CAP_THUD) != 0;
        if (!hasTick && !hasClick) return null;

        int clickOrTick = hasClick ? VibrationEffect.Composition.PRIMITIVE_CLICK
                : VibrationEffect.Composition.PRIMITIVE_TICK;
        int tickOrClick = hasTick ? VibrationEffect.Composition.PRIMITIVE_TICK
                : VibrationEffect.Composition.PRIMITIVE_CLICK;
        int lowOrTick = hasLowTick ? VibrationEffect.Composition.PRIMITIVE_LOW_TICK : tickOrClick;
        int thudOrClick = hasThud ? VibrationEffect.Composition.PRIMITIVE_THUD : clickOrTick;

        switch (cue) {
            case CUE_SOFT_TICK:
                return new PrimitiveStep[] {
                    step(lowOrTick, hasLowTick ? 0.34f : 0.32f, 0),
                };
            case CUE_BUTTON_TAP:
                return new PrimitiveStep[] {
                    step(clickOrTick, hasClick ? 0.48f : 0.52f, 0),
                };
            case CUE_EVENT_SELECT:
                return new PrimitiveStep[] {
                    step(clickOrTick, 0.56f, 0),
                    step(lowOrTick, 0.34f, 22),
                };
            case CUE_CARD_DROP:
                return new PrimitiveStep[] {
                    step(thudOrClick, hasThud ? 0.68f : 0.58f, 0),
                    step(lowOrTick, 0.28f, 16),
                };
            case CUE_COIN_CLINK:
                return new PrimitiveStep[] {
                    step(clickOrTick, 0.58f, 0),
                    step(tickOrClick, 0.44f, 36),
                };
            case CUE_REROLL:
                return new PrimitiveStep[] {
                    step(tickOrClick, 0.34f, 0),
                    step(tickOrClick, 0.48f, 28),
                    step(clickOrTick, 0.64f, 30),
                };
            case CUE_UPGRADE_SPARK:
                if (hasRise) {
                    return new PrimitiveStep[] {
                        step(VibrationEffect.Composition.PRIMITIVE_QUICK_RISE, 0.55f, 0),
                        step(clickOrTick, 0.85f, 12),
                    };
                }
                return new PrimitiveStep[] {
                    step(tickOrClick, 0.36f, 0),
                    step(tickOrClick, 0.56f, 26),
                    step(clickOrTick, 0.84f, 26),
                };
            case CUE_SOFT_REJECT:
                return new PrimitiveStep[] {
                    step(lowOrTick, 0.44f, 0),
                    step(lowOrTick, 0.32f, 52),
                };
            case CUE_COMBAT_IMPACT_WIN:
                if (hasFall) {
                    return new PrimitiveStep[] {
                        step(thudOrClick, hasThud ? 1.0f : 0.95f, 0),
                        step(VibrationEffect.Composition.PRIMITIVE_QUICK_FALL, 0.60f, 10),
                    };
                }
                return new PrimitiveStep[] {
                    step(thudOrClick, hasThud ? 1.0f : 0.95f, 0),
                    step(clickOrTick, 0.52f, 24),
                };
            case CUE_COMBAT_IMPACT_LOSS:
                return new PrimitiveStep[] {
                    step(thudOrClick, hasThud ? 0.78f : 0.72f, 0),
                    step(lowOrTick, 0.38f, 18),
                };
            case CUE_VICTORY_BANNER:
                if (hasRise) {
                    return new PrimitiveStep[] {
                        step(tickOrClick, 0.45f, 0),
                        step(clickOrTick, 0.68f, 62),
                        step(VibrationEffect.Composition.PRIMITIVE_QUICK_RISE, 0.88f, 68),
                        step(clickOrTick, 1.0f, 12),
                    };
                }
                return new PrimitiveStep[] {
                    step(tickOrClick, 0.45f, 0),
                    step(clickOrTick, 0.68f, 62),
                    step(clickOrTick, 0.96f, 68),
                };
            case CUE_DEFEAT_BANNER:
                if (hasFall) {
                    return new PrimitiveStep[] {
                        step(thudOrClick, hasThud ? 0.72f : 0.68f, 0),
                        step(VibrationEffect.Composition.PRIMITIVE_QUICK_FALL, 0.54f, 85),
                    };
                }
                return new PrimitiveStep[] {
                    step(thudOrClick, hasThud ? 0.72f : 0.68f, 0),
                    step(lowOrTick, 0.42f, 95),
                };
            default:
                return null;
        }
    }

    static boolean isFresh(long nowUptimeMs, long enqueuedUptimeMs) {
        long age = nowUptimeMs - enqueuedUptimeMs;
        return age >= 0L && age <= MAX_DISPATCH_AGE_MS;
    }

    private static PrimitiveStep step(int primitiveId, float scale, int delayMs) {
        return new PrimitiveStep(primitiveId, scale, delayMs);
    }

    private static boolean performOnUiThread(
            Activity activity,
            int expectedGeneration,
            long enqueuedAt,
            int cue,
            int fallbackEffect
    ) {
        if (!isFresh(SystemClock.uptimeMillis(), enqueuedAt)) return false;
        final Context host;
        synchronized (LOCK) {
            if (GENERATION.get() != expectedGeneration || resumedGameActivity.get() != activity) {
                return false;
            }
            host = hostContext;
        }
        if (activity.isFinishing() || activity.isDestroyed()) return false;
        Window window = activity.getWindow();
        if (window == null) return false;
        View decor = window.getDecorView();
        if (decor == null || !decor.isAttachedToWindow() || !decor.hasWindowFocus()) return false;

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && host != null) {
            int touchPref = readLegacyTouchFeedbackPreference(host);
            if (touchPref == LEGACY_TOUCH_DISABLED) return false;
            if (touchPref == LEGACY_TOUCH_ENABLED && tryLinearMotorHaptic(host, cue)) return true;
        }
        return decor.performHapticFeedback(fallbackEffect);
    }

    @SuppressWarnings("deprecation")
    private static int readLegacyTouchFeedbackPreference(Context context) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) return LEGACY_TOUCH_ENABLED;
        try {
            return Settings.System.getInt(
                    context.getContentResolver(),
                    Settings.System.HAPTIC_FEEDBACK_ENABLED,
                    1
            ) != 0 ? LEGACY_TOUCH_ENABLED : LEGACY_TOUCH_DISABLED;
        } catch (RuntimeException ignored) {
            return LEGACY_TOUCH_UNREADABLE;
        }
    }

    @SuppressLint("NewApi")
    private static boolean tryLinearMotorHaptic(Context context, int cue) {
        if (cue < 0 || cue >= CUE_COUNT) return false;
        try {
            Vibrator vibrator = ensureVibratorOnUiThread(context);
            if (vibrator == null || cachedSupportedCaps == 0) return false;

            VibrationEffect effect = CACHED_EFFECTS[cue];
            if (effect == null) {
                PrimitiveStep[] steps = resolvePrimitives(cue, cachedSupportedCaps);
                if (steps == null || steps.length == 0) return false;
                effect = Api30.compose(steps);
                if (effect == null) return false;
                CACHED_EFFECTS[cue] = effect;
            }

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                Api33.vibrateTouch(vibrator, effect);
            } else {
                Api30.vibrateLegacyTouch(vibrator, effect);
            }
            return true;
        } catch (RuntimeException ignored) {
            return false;
        }
    }

    @SuppressLint("NewApi")
    private static Vibrator ensureVibratorOnUiThread(Context context) {
        if (vibratorProbed) return cachedVibrator;
        Vibrator vibrator = Build.VERSION.SDK_INT >= Build.VERSION_CODES.S
                ? Api31.defaultVibrator(context)
                : context.getSystemService(Vibrator.class);
        if (vibrator == null || !vibrator.hasVibrator()) {
            vibratorProbed = true;
            return null;
        }

        int caps = Api30.querySupportedCaps(vibrator);
        if (caps < 0) return null;
        vibratorProbed = true;
        if (caps == 0) return null;
        cachedVibrator = vibrator;
        cachedSupportedCaps = caps;
        return vibrator;
    }

    private static void cancelLinearMotor() {
        Vibrator vibrator = cachedVibrator;
        if (vibrator == null) return;
        try {
            vibrator.cancel();
        } catch (RuntimeException ignored) {
        }
    }

    private static boolean isGameActivity(Activity activity) {
        return activity != null && GameSession.GAME_ACTIVITY.equals(activity.getClass().getName());
    }

    private static void clearIfCurrent(Activity activity) {
        if (!isGameActivity(activity)) return;
        boolean cleared = false;
        synchronized (LOCK) {
            if (resumedGameActivity.get() == activity) {
                resumedGameActivity = new WeakReference<>(null);
                GENERATION.incrementAndGet();
                cleared = true;
            }
        }
        if (cleared) cancelLinearMotor();
    }

    @SuppressLint("NewApi")
    private static final class Api30 {
        private static final AudioAttributes TOUCH_AUDIO_ATTRIBUTES =
                new AudioAttributes.Builder()
                        .setUsage(AudioAttributes.USAGE_ASSISTANCE_SONIFICATION)
                        .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
                        .build();

        private Api30() {}

        static int querySupportedCaps(Vibrator vibrator) {
            boolean[] base = vibrator.arePrimitivesSupported(
                    VibrationEffect.Composition.PRIMITIVE_TICK,
                    VibrationEffect.Composition.PRIMITIVE_CLICK,
                    VibrationEffect.Composition.PRIMITIVE_QUICK_RISE,
                    VibrationEffect.Composition.PRIMITIVE_QUICK_FALL
            );
            if (base == null || base.length != 4) return -1;
            int caps = 0;
            if (base[0]) caps |= CAP_TICK;
            if (base[1]) caps |= CAP_CLICK;
            if (base[2]) caps |= CAP_QUICK_RISE;
            if (base[3]) caps |= CAP_QUICK_FALL;

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                int extra = Api31.queryExtraCaps(vibrator);
                if (extra < 0) return -1;
                caps |= extra;
            }
            return caps;
        }

        static VibrationEffect compose(PrimitiveStep[] steps) {
            VibrationEffect.Composition composition = VibrationEffect.startComposition();
            for (PrimitiveStep step : steps) {
                composition.addPrimitive(step.primitiveId, step.scale, step.delayMs);
            }
            return composition.compose();
        }

        @SuppressWarnings("deprecation")
        static void vibrateLegacyTouch(Vibrator vibrator, VibrationEffect effect) {
            vibrator.vibrate(effect, TOUCH_AUDIO_ATTRIBUTES);
        }
    }

    @SuppressLint("NewApi")
    private static final class Api31 {
        private Api31() {}

        static Vibrator defaultVibrator(Context context) {
            VibratorManager manager = context.getSystemService(VibratorManager.class);
            return manager != null ? manager.getDefaultVibrator() : null;
        }

        static int queryExtraCaps(Vibrator vibrator) {
            boolean[] extra = vibrator.arePrimitivesSupported(
                    VibrationEffect.Composition.PRIMITIVE_LOW_TICK,
                    VibrationEffect.Composition.PRIMITIVE_THUD
            );
            if (extra == null || extra.length != 2) return -1;
            int caps = 0;
            if (extra[0]) caps |= CAP_LOW_TICK;
            if (extra[1]) caps |= CAP_THUD;
            return caps;
        }
    }

    @SuppressLint("NewApi")
    private static final class Api33 {
        private static final VibrationAttributes TOUCH_ATTRIBUTES =
                VibrationAttributes.createForUsage(VibrationAttributes.USAGE_TOUCH);

        private Api33() {}

        static void vibrateTouch(Vibrator vibrator, VibrationEffect effect) {
            vibrator.vibrate(effect, TOUCH_ATTRIBUTES);
        }
    }
}
