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
import java.util.ArrayList;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.Function;

/**
 * UI-thread haptic bridge for the Android mod. Uses a three-tier linear-motor ladder on Android 12+
 * (API 31+, via the host Application Context so VIBRATE checks match this app's package):
 * 1) VibrationEffect.Composition primitives calibrated against Vibrator.getPrimitiveDurations;
 * 2) VibrationEffect.createWaveform amplitude-controlled multi-beat envelopes for LRA motors that
 *    expose AMPLITUDE_CONTROL without AOSP composition primitives (e.g. ColorOS / O-Haptics);
 * 3) View.performHapticFeedback fallback on API 29-30 or motors without amplitude control.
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
    static final int CUE_STORAGE_OPEN = 12;
    static final int CUE_STORAGE_CLOSE = 13;
    static final int CUE_CARD_LAND = 14;
    static final int CUE_BOARD_SLAM = 15;
    static final int CUE_SKILL_SLAM = 16;
    static final int CUE_COMBAT_HEAVY_HIT = 17;
    static final int CUE_COUNT = 18;
    static final long MAX_DISPATCH_AGE_MS = 150L;

    static final int CAP_TICK = 1;
    static final int CAP_CLICK = 1 << 1;
    static final int CAP_QUICK_RISE = 1 << 2;
    static final int CAP_QUICK_FALL = 1 << 3;
    static final int CAP_LOW_TICK = 1 << 4;
    static final int CAP_THUD = 1 << 5;
    static final int CAP_API_31_ALL =
            CAP_TICK | CAP_CLICK | CAP_QUICK_RISE | CAP_QUICK_FALL | CAP_LOW_TICK | CAP_THUD;

    static final int IDX_TICK = 0;
    static final int IDX_CLICK = 1;
    static final int IDX_QUICK_RISE = 2;
    static final int IDX_QUICK_FALL = 3;
    static final int IDX_LOW_TICK = 4;
    static final int IDX_THUD = 5;
    static final int PRIMITIVE_SLOT_COUNT = 6;

    // Conservative AOSP fallback durations (ms) when a HAL reports 0/unknown for a primitive.
    static final int[] FALLBACK_DURATIONS_MS = new int[] { 5, 12, 150, 100, 12, 300 };

    static final int LEGACY_TOUCH_DISABLED = 0;
    static final int LEGACY_TOUCH_ENABLED = 1;
    static final int LEGACY_TOUCH_UNREADABLE = -1;

    static final int TIER_FALLBACK = 0;
    static final int TIER_AMPLITUDE_WAVEFORM = 1;
    static final int TIER_COMPOSITION = 2;

    static final int MOD_CACHE_SIZE = 32;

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

    static final class WaveformSpec {
        final long[] timingsMs;
        final int[] amplitudes;

        WaveformSpec(long[] timingsMs, int[] amplitudes) {
            this.timingsMs = timingsMs;
            this.amplitudes = amplitudes;
        }
    }

    @FunctionalInterface
    interface ModulatedBuilder<T> {
        T build(float scale, float bias);
    }

    @FunctionalInterface
    interface SettingIntReader {
        int read() throws Settings.SettingNotFoundException;
    }

    static final class EffectCache<T> {
        private static final class Entry<T> {
            int cue = -1;
            int scaleQ;
            int biasQ;
            T value;
        }

        @SuppressWarnings("unchecked")
        private final T[] defaults = (T[]) new Object[CUE_COUNT];
        @SuppressWarnings("unchecked")
        private final Entry<T>[] modulated = (Entry<T>[]) new Entry[MOD_CACHE_SIZE];
        private int nextSlot;

        EffectCache() {
            for (int i = 0; i < MOD_CACHE_SIZE; i++) {
                modulated[i] = new Entry<>();
            }
        }

        T getOrBuild(
                int cue,
                int supportedCaps,
                int[] durationsMs,
                float intensityScale,
                float sharpnessBias,
                Function<PrimitiveStep[], T> composer
        ) {
            return getOrBuild(cue, intensityScale, sharpnessBias, (s, b) -> {
                PrimitiveStep[] steps = resolvePrimitives(cue, supportedCaps, durationsMs, s, b);
                return steps == null ? null : composer.apply(steps);
            });
        }

        T getOrBuild(
                int cue,
                float intensityScale,
                float sharpnessBias,
                ModulatedBuilder<T> builder
        ) {
            if (cue < 0 || cue >= CUE_COUNT) return null;

            float normScale = isFixedCue(cue) ? 1.0f : clampScale(intensityScale);
            float normBias = isFixedCue(cue) ? 0.0f : clampBias(sharpnessBias);
            int scaleQ = roundHalfAwayFromZero(normScale * 100.0f);
            int biasQ = roundHalfAwayFromZero(normBias * 100.0f);

            if (scaleQ == 100 && biasQ == 0) {
                T cached = defaults[cue];
                if (cached != null) return cached;
                T built = builder.build(1.0f, 0.0f);
                if (built != null) defaults[cue] = built;
                return built;
            }

            for (int i = 0; i < MOD_CACHE_SIZE; i++) {
                Entry<T> entry = modulated[i];
                if (entry.value != null
                        && entry.cue == cue
                        && entry.scaleQ == scaleQ
                        && entry.biasQ == biasQ) {
                    return entry.value;
                }
            }

            T built = builder.build(scaleQ / 100.0f, biasQ / 100.0f);
            if (built == null) return null;

            Entry<T> slot = modulated[nextSlot];
            nextSlot = (nextSlot + 1) % MOD_CACHE_SIZE;
            slot.cue = cue;
            slot.scaleQ = scaleQ;
            slot.biasQ = biasQ;
            slot.value = built;
            return built;
        }
    }

    private static final class WaveformBuilder {
        private final long[] timings = new long[8];
        private final int[] amplitudes = new int[8];
        private int count;

        void pulse(int durationMs, float intensity) {
            timings[count] = durationMs;
            amplitudes[count] = toWaveformAmplitude(intensity);
            count++;
        }

        void pause(int durationMs) {
            if (durationMs <= 0) return;
            timings[count] = durationMs;
            amplitudes[count] = 0;
            count++;
        }

        WaveformSpec build() {
            long[] t = new long[count];
            int[] a = new int[count];
            System.arraycopy(timings, 0, t, 0, count);
            System.arraycopy(amplitudes, 0, a, 0, count);
            return new WaveformSpec(t, a);
        }
    }

    private static final class Timeline {
        private final ArrayList<PrimitiveStep> steps = new ArrayList<>(4);
        private final int[] durations;
        private int cursorEndMs;

        Timeline(int[] durations) {
            this.durations = durations;
        }

        void addAt(int targetStartMs, int primitiveId, float scale) {
            int delayMs = Math.max(0, targetStartMs - cursorEndMs);
            steps.add(new PrimitiveStep(primitiveId, scale, delayMs));
            cursorEndMs += delayMs + durationOf(primitiveId, durations);
        }

        boolean tryAddTail(int targetStartMs, int maxEndMs, int primitiveId, float scale) {
            int startMs = Math.max(targetStartMs, cursorEndMs);
            int dur = durationOf(primitiveId, durations);
            if (startMs + dur > maxEndMs) return false;
            int delayMs = startMs - cursorEndMs;
            steps.add(new PrimitiveStep(primitiveId, scale, delayMs));
            cursorEndMs = startMs + dur;
            return true;
        }

        PrimitiveStep[] toArray() {
            return steps.toArray(new PrimitiveStep[0]);
        }
    }

    private static final Object LOCK = new Object();
    private static final AtomicInteger GENERATION = new AtomicInteger();
    private static WeakReference<Activity> resumedGameActivity = new WeakReference<>(null);
    @SuppressLint("StaticFieldLeak")
    private static Context hostContext;
    private static Handler mainHandler;
    private static boolean installed;

    private static boolean vibratorProbed;
    private static volatile Vibrator cachedVibrator;
    private static int cachedMotorTier = TIER_FALLBACK;
    private static int cachedSupportedCaps;
    private static int[] cachedDurationsMs = FALLBACK_DURATIONS_MS;
    private static final EffectCache<VibrationEffect> EFFECT_CACHE = new EffectCache<>();

    private HapticsBridge() {}

    static class Ui {
        long now() { return SystemClock.uptimeMillis(); }

        int sdkInt() { return Build.VERSION.SDK_INT; }

        Context hostContext() {
            synchronized (LOCK) {
                return hostContext;
            }
        }

        View decor(Activity activity) {
            Window window = activity.getWindow();
            return window == null ? null : window.getDecorView();
        }

        boolean dispatch(java.util.function.BooleanSupplier perform) {
            Looper main = Looper.getMainLooper();
            if (main == null) return false;
            if (Looper.myLooper() == main) return perform.getAsBoolean();
            synchronized (LOCK) {
                if (mainHandler == null) mainHandler = new Handler(main);
                return mainHandler.post(perform::getAsBoolean);
            }
        }

        int readLegacyTouchFeedbackPreference(Context context) {
            return HapticsBridge.readLegacyTouchFeedbackPreference(context);
        }

        boolean playLinearMotor(Context context, int cue, float intensityScale, float sharpnessBias) {
            return tryLinearMotorHaptic(context, cue, intensityScale, sharpnessBias);
        }

        void cancelLinearMotor() {
            HapticsBridge.cancelLinearMotor();
        }
    }

    private static final Ui UI = new Ui();

    public static void install(Application app) {
        synchronized (LOCK) {
            if (installed) return;
            installed = true;
            Context appContext = app.getApplicationContext();
            hostContext = appContext != null ? appContext : app;
        }
        app.registerActivityLifecycleCallbacks(callbacks());
    }

    static Application.ActivityLifecycleCallbacks callbacks() {
        return callbacks(UI);
    }

    static Application.ActivityLifecycleCallbacks callbacks(Ui ui) {
        return new Application.ActivityLifecycleCallbacks() {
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
                clearIfCurrent(activity, ui);
            }

            @Override
            public void onActivityStopped(Activity activity) {
                clearIfCurrent(activity, ui);
            }

            @Override
            public void onActivitySaveInstanceState(Activity activity, Bundle outState) {}

            @Override
            public void onActivityDestroyed(Activity activity) {
                clearIfCurrent(activity, ui);
            }
        };
    }

    /** Called via JNI from the Android mod; signature (I)Z must stay stable. */
    public static boolean tryHaptic(int cue) {
        return tryHapticScaled(cue, 1.0f, 0.0f, UI);
    }

    /** Called via JNI from the Android mod; signature (IFF)Z must stay stable. */
    public static boolean tryHapticScaled(int cue, float intensityScale, float sharpnessBias) {
        return tryHapticScaled(cue, intensityScale, sharpnessBias, UI);
    }

    static boolean tryHaptic(int cue, Ui ui) {
        return tryHapticScaled(cue, 1.0f, 0.0f, ui);
    }

    static boolean tryHapticScaled(int cue, float intensityScale, float sharpnessBias, Ui ui) {
        int sdkInt = ui.sdkInt();
        int fallbackEffect = resolveEffect(cue, sdkInt);
        if (fallbackEffect < 0) return false;

        final Activity activity;
        final int generation;
        synchronized (LOCK) {
            activity = resumedGameActivity.get();
            generation = GENERATION.get();
        }
        if (activity == null || activity.isFinishing() || activity.isDestroyed()) return false;

        final float normScale = isFixedCue(cue) ? 1.0f : clampScale(intensityScale);
        final float normBias = isFixedCue(cue) ? 0.0f : clampBias(sharpnessBias);
        long enqueuedAt = ui.now();
        return ui.dispatch(() -> performOnUiThread(
                ui,
                activity,
                generation,
                enqueuedAt,
                cue,
                normScale,
                normBias,
                fallbackEffect
        ));
    }

    static boolean isFixedCue(int cue) {
        return cue == CUE_UPGRADE_SPARK
                || cue == CUE_COMBAT_IMPACT_WIN
                || cue == CUE_COMBAT_IMPACT_LOSS
                || cue == CUE_VICTORY_BANNER
                || cue == CUE_DEFEAT_BANNER;
    }

    // Matches haptics_ios.m bpp_ios_clamp_scale / bpp_ios_clamp_bias / lroundf semantics.
    static float clampScale(float scale) {
        if (Float.isNaN(scale)) return 1.0f;
        if (scale < 0.15f) return 0.15f;
        if (scale > 1.0f) return 1.0f;
        return scale;
    }

    static float clampBias(float bias) {
        if (Float.isNaN(bias)) return 0.0f;
        if (bias < -0.50f) return -0.50f;
        if (bias > 0.50f) return 0.50f;
        return bias;
    }

    static int roundHalfAwayFromZero(float value) {
        return value >= 0.0f ? (int) Math.floor(value + 0.5f) : (int) Math.ceil(value - 0.5f);
    }

    static int[] sanitizeDurations(int[] raw) {
        int[] out = new int[PRIMITIVE_SLOT_COUNT];
        for (int i = 0; i < PRIMITIVE_SLOT_COUNT; i++) {
            int val = (raw != null && i < raw.length) ? raw[i] : 0;
            out[i] = val > 0 ? val : FALLBACK_DURATIONS_MS[i];
        }
        return out;
    }

    @SuppressLint("InlinedApi")
    static int durationOf(int primitiveId, int[] durations) {
        int idx;
        switch (primitiveId) {
            case VibrationEffect.Composition.PRIMITIVE_TICK:
                idx = IDX_TICK;
                break;
            case VibrationEffect.Composition.PRIMITIVE_CLICK:
                idx = IDX_CLICK;
                break;
            case VibrationEffect.Composition.PRIMITIVE_QUICK_RISE:
                idx = IDX_QUICK_RISE;
                break;
            case VibrationEffect.Composition.PRIMITIVE_QUICK_FALL:
                idx = IDX_QUICK_FALL;
                break;
            case VibrationEffect.Composition.PRIMITIVE_LOW_TICK:
                idx = IDX_LOW_TICK;
                break;
            case VibrationEffect.Composition.PRIMITIVE_THUD:
                idx = IDX_THUD;
                break;
            default:
                return 12;
        }
        return (durations != null && idx < durations.length && durations[idx] > 0)
                ? durations[idx]
                : FALLBACK_DURATIONS_MS[idx];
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
            case CUE_STORAGE_OPEN:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.GESTURE_START
                        : HapticFeedbackConstants.VIRTUAL_KEY;
            case CUE_STORAGE_CLOSE:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.GESTURE_END
                        : HapticFeedbackConstants.VIRTUAL_KEY;
            case CUE_CARD_LAND:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.GESTURE_END
                        : HapticFeedbackConstants.KEYBOARD_TAP;
            case CUE_BOARD_SLAM:
                return HapticFeedbackConstants.LONG_PRESS;
            case CUE_SKILL_SLAM:
                return sdkInt >= Build.VERSION_CODES.R
                        ? HapticFeedbackConstants.CONFIRM
                        : HapticFeedbackConstants.VIRTUAL_KEY;
            case CUE_COMBAT_HEAVY_HIT:
                return HapticFeedbackConstants.LONG_PRESS;
            default:
                return -1;
        }
    }

    static PrimitiveStep[] resolvePrimitives(int cue, int supportedCaps, int[] durationsMs) {
        return resolvePrimitives(cue, supportedCaps, durationsMs, 1.0f, 0.0f);
    }

    @SuppressLint("InlinedApi")
    static PrimitiveStep[] resolvePrimitives(
            int cue,
            int supportedCaps,
            int[] durationsMs,
            float intensityScale,
            float sharpnessBias
    ) {
        boolean hasTick = (supportedCaps & CAP_TICK) != 0;
        boolean hasClick = (supportedCaps & CAP_CLICK) != 0;
        boolean hasRise = (supportedCaps & CAP_QUICK_RISE) != 0;
        boolean hasFall = (supportedCaps & CAP_QUICK_FALL) != 0;
        boolean hasLowTick = (supportedCaps & CAP_LOW_TICK) != 0;
        boolean hasThud = (supportedCaps & CAP_THUD) != 0;
        if (!hasTick && !hasClick) return null;

        int[] durations = sanitizeDurations(durationsMs);
        float scale = isFixedCue(cue) ? 1.0f : clampScale(intensityScale);
        float bias = isFixedCue(cue) ? 0.0f : clampBias(sharpnessBias);

        int clickOrTick = hasClick
                ? VibrationEffect.Composition.PRIMITIVE_CLICK
                : VibrationEffect.Composition.PRIMITIVE_TICK;
        int tickOrClick = hasTick
                ? VibrationEffect.Composition.PRIMITIVE_TICK
                : VibrationEffect.Composition.PRIMITIVE_CLICK;
        int lowOrTick = hasLowTick ? VibrationEffect.Composition.PRIMITIVE_LOW_TICK : tickOrClick;
        int lowOrClick = hasLowTick ? VibrationEffect.Composition.PRIMITIVE_LOW_TICK : clickOrTick;
        int thudOrClick = hasThud ? VibrationEffect.Composition.PRIMITIVE_THUD : clickOrTick;
        int thudOrLow = hasThud ? VibrationEffect.Composition.PRIMITIVE_THUD : lowOrClick;

        Timeline tl = new Timeline(durations);
        switch (cue) {
            case CUE_SOFT_TICK:
                tl.addAt(0, tickOrClick, mod(0.58f, scale));
                return tl.toArray();
            case CUE_BUTTON_TAP:
                tl.addAt(0, clickOrTick, mod(0.72f, scale));
                return tl.toArray();
            case CUE_EVENT_SELECT:
                tl.addAt(0, pickForGap(clickOrTick, tickOrClick, 38, durations), mod(0.84f, scale));
                tl.addAt(38, tickOrClick, mod(0.44f, scale));
                return tl.toArray();
            case CUE_CARD_DROP: {
                int material = bias >= 0.08f
                        ? clickOrTick
                        : pickForGap(thudOrClick, lowOrClick, 85, durations);
                tl.addAt(0, material, mod(0.94f, scale));
                return tl.toArray();
            }
            case CUE_COIN_CLINK:
                tl.addAt(0, tickOrClick, mod(0.76f, scale));
                tl.addAt(60, tickOrClick, mod(0.58f, scale));
                return tl.toArray();
            case CUE_REROLL:
                tl.addAt(0, tickOrClick, mod(0.56f, scale));
                tl.addAt(50, pickForGap(clickOrTick, tickOrClick, 54, durations), mod(0.72f, scale));
                tl.addAt(104, clickOrTick, mod(0.90f, scale));
                return tl.toArray();
            case CUE_UPGRADE_SPARK:
                if (hasRise
                        && durationOf(VibrationEffect.Composition.PRIMITIVE_QUICK_RISE, durations)
                                <= 102) {
                    tl.addAt(0, VibrationEffect.Composition.PRIMITIVE_QUICK_RISE, 0.66f);
                    tl.addAt(102, clickOrTick, 0.96f);
                } else {
                    tl.addAt(0, tickOrClick, 0.42f);
                    tl.addAt(46, tickOrClick, 0.66f);
                    tl.addAt(102, clickOrTick, 0.96f);
                }
                return tl.toArray();
            case CUE_SOFT_REJECT:
                tl.addAt(0, pickForGap(lowOrClick, tickOrClick, 80, durations), mod(0.68f, scale));
                tl.addAt(80, lowOrTick, mod(0.56f, scale));
                return tl.toArray();
            case CUE_COMBAT_IMPACT_WIN:
                tl.addAt(0, pickForGap(thudOrClick, clickOrTick, 85, durations), 1.00f);
                if (!hasFall
                        || !tl.tryAddTail(
                                14, 155, VibrationEffect.Composition.PRIMITIVE_QUICK_FALL, 0.58f)) {
                    tl.tryAddTail(32, 155, clickOrTick, 0.54f);
                }
                return tl.toArray();
            case CUE_COMBAT_IMPACT_LOSS:
                tl.addAt(0, pickForGap(thudOrClick, clickOrTick, 85, durations), 0.88f);
                if (!hasFall
                        || !tl.tryAddTail(
                                14, 155, VibrationEffect.Composition.PRIMITIVE_QUICK_FALL, 0.42f)) {
                    tl.tryAddTail(32, 155, lowOrClick, 0.42f);
                }
                return tl.toArray();
            case CUE_VICTORY_BANNER:
                tl.addAt(0, tickOrClick, 0.62f);
                tl.addAt(85, pickForGap(clickOrTick, tickOrClick, 90, durations), 0.82f);
                tl.addAt(175, clickOrTick, 1.00f);
                if (!hasRise
                        || !tl.tryAddTail(
                                189, 295, VibrationEffect.Composition.PRIMITIVE_QUICK_RISE, 0.38f)) {
                    tl.tryAddTail(205, 295, tickOrClick, 0.38f);
                }
                return tl.toArray();
            case CUE_DEFEAT_BANNER:
                tl.addAt(183, pickForGap(thudOrClick, clickOrTick, 135, durations), 0.92f);
                if (hasFall) {
                    tl.tryAddTail(
                            197, 333, VibrationEffect.Composition.PRIMITIVE_QUICK_FALL, 0.36f);
                }
                tl.addAt(333, lowOrClick, 0.48f);
                return tl.toArray();
            case CUE_STORAGE_OPEN:
                tl.addAt(0, tickOrClick, mod(0.60f, scale));
                tl.addAt(246, pickForGap(thudOrLow, lowOrClick, 85, durations), mod(0.78f, scale));
                return tl.toArray();
            case CUE_STORAGE_CLOSE:
                tl.addAt(0, tickOrClick, mod(0.54f, scale));
                tl.addAt(167, pickForGap(thudOrClick, clickOrTick, 39, durations), mod(0.84f, scale));
                tl.addAt(206, tickOrClick, mod(0.46f, scale));
                return tl.toArray();
            case CUE_CARD_LAND: {
                int material = bias >= 0.08f
                        ? tickOrClick
                        : (bias <= -0.08f
                                ? pickForGap(thudOrLow, lowOrClick, 85, durations)
                                : lowOrClick);
                tl.addAt(0, material, mod(0.74f, scale));
                return tl.toArray();
            }
            case CUE_BOARD_SLAM: {
                int slamPrimary = bias >= 0.08f
                        ? clickOrTick
                        : pickForGap(thudOrClick, clickOrTick, 70, durations);
                tl.addAt(0, slamPrimary, mod(0.98f, scale));
                if (hasFall) {
                    tl.tryAddTail(
                            10,
                            83,
                            VibrationEffect.Composition.PRIMITIVE_QUICK_FALL,
                            mod(0.42f, scale)
                    );
                }
                tl.addAt(83, pickForGap(lowOrClick, tickOrClick, 22, durations), mod(0.42f, scale));
                return tl.toArray();
            }
            case CUE_SKILL_SLAM:
                tl.addAt(0, clickOrTick, mod(0.92f, scale));
                tl.tryAddTail(22, 184, tickOrClick, mod(0.30f, scale));
                tl.addAt(184, tickOrClick, mod(0.42f, scale));
                return tl.toArray();
            case CUE_COMBAT_HEAVY_HIT: {
                int hitPrimary = bias >= 0.06f
                        ? clickOrTick
                        : pickForGap(thudOrClick, clickOrTick, 70, durations);
                tl.addAt(0, hitPrimary, mod(0.96f, scale));
                if (!hasFall
                        || !tl.tryAddTail(
                                10,
                                100,
                                VibrationEffect.Composition.PRIMITIVE_QUICK_FALL,
                                mod(0.48f, scale))) {
                    tl.tryAddTail(28, 100, lowOrClick, mod(0.46f, scale));
                }
                return tl.toArray();
            }
            default:
                return null;
        }
    }

    static int selectMotorTier(int supportedCaps, boolean hasAmplitudeControl) {
        if ((supportedCaps & (CAP_TICK | CAP_CLICK)) != 0) return TIER_COMPOSITION;
        return hasAmplitudeControl ? TIER_AMPLITUDE_WAVEFORM : TIER_FALLBACK;
    }

    static int toWaveformAmplitude(float intensity) {
        float clamped = clampUnit(intensity, 0.05f);
        // Linear curve over [75, 255] keeps crisp ticks audible near native LRA tap strength
        // while preserving headroom for heavy drops and combat impacts up to 255.
        int amp = roundHalfAwayFromZero(75.0f + 180.0f * clamped);
        if (amp < 1) return 1;
        if (amp > 255) return 255;
        return amp;
    }

    static WaveformSpec resolveWaveform(int cue) {
        return resolveWaveform(cue, 1.0f, 0.0f);
    }

    /**
     * Synthesizes an amplitude-controlled waveform aligned to haptics_ios.m for LRA motors without
     * AOSP composition primitives. Pulse widths span crisp ticks (10ms), balanced clicks (14-24ms),
     * and resonant heavy impacts (52-54ms), matching iOS impact+body envelopes and ColorOS O-Haptics
     * short/medium/heavy prebaked duration buckets with clean inter-beat silent gaps.
     */
    static WaveformSpec resolveWaveform(int cue, float intensityScale, float sharpnessBias) {
        float scale = isFixedCue(cue) ? 1.0f : clampScale(intensityScale);
        float bias = isFixedCue(cue) ? 0.0f : clampBias(sharpnessBias);

        WaveformBuilder wf = new WaveformBuilder();
        switch (cue) {
            case CUE_SOFT_TICK:
                wf.pulse(10, mod(0.58f, scale));
                return wf.build();
            case CUE_BUTTON_TAP:
                wf.pulse(10, mod(0.72f, scale));
                return wf.build();
            case CUE_EVENT_SELECT:
                wf.pulse(16, mod(0.84f, scale));
                wf.pause(28);
                wf.pulse(10, mod(0.44f, scale));
                return wf.build();
            case CUE_CARD_DROP: {
                int dur = bias >= 0.16f ? 10 : (bias >= 0.05f ? 18 : 52);
                wf.pulse(dur, mod(0.94f, scale));
                return wf.build();
            }
            case CUE_COIN_CLINK:
                wf.pulse(10, mod(0.76f, scale));
                wf.pause(50);
                wf.pulse(10, mod(0.58f, scale));
                return wf.build();
            case CUE_REROLL:
                wf.pulse(10, mod(0.56f, scale));
                wf.pause(40);
                wf.pulse(10, mod(0.72f, scale));
                wf.pause(44);
                wf.pulse(16, mod(0.90f, scale));
                return wf.build();
            case CUE_UPGRADE_SPARK:
                wf.pulse(10, 0.36f);
                wf.pause(36);
                wf.pulse(10, 0.64f);
                wf.pause(46);
                wf.pulse(18, 0.96f);
                return wf.build();
            case CUE_SOFT_REJECT:
                wf.pulse(22, mod(0.68f, scale));
                wf.pause(58);
                wf.pulse(18, mod(0.52f, scale));
                return wf.build();
            case CUE_COMBAT_IMPACT_WIN:
                wf.pulse(54, 1.00f);
                wf.pause(24);
                wf.pulse(10, 0.54f);
                return wf.build();
            case CUE_COMBAT_IMPACT_LOSS:
                wf.pulse(54, 0.88f);
                wf.pause(26);
                wf.pulse(10, 0.38f);
                return wf.build();
            case CUE_VICTORY_BANNER:
                wf.pulse(10, 0.62f);
                wf.pause(75);
                wf.pulse(16, 0.82f);
                wf.pause(74);
                wf.pulse(18, 1.00f);
                wf.pause(28);
                wf.pulse(10, 0.38f);
                return wf.build();
            case CUE_DEFEAT_BANNER:
                wf.pause(183);
                wf.pulse(54, 0.92f);
                wf.pause(96);
                wf.pulse(18, 0.46f);
                return wf.build();
            case CUE_STORAGE_OPEN:
                wf.pulse(10, mod(0.60f, scale));
                wf.pause(236);
                wf.pulse(24, mod(0.78f, scale));
                return wf.build();
            case CUE_STORAGE_CLOSE:
                wf.pulse(10, mod(0.54f, scale));
                wf.pause(157);
                wf.pulse(22, mod(0.84f, scale));
                wf.pause(24);
                wf.pulse(10, mod(0.46f, scale));
                return wf.build();
            case CUE_CARD_LAND: {
                int dur = bias >= 0.20f ? 10 : (bias >= 0.08f ? 14 : 24);
                wf.pulse(dur, mod(0.74f, scale));
                return wf.build();
            }
            case CUE_BOARD_SLAM: {
                int primaryDur = bias >= 0.08f ? 18 : 54;
                wf.pulse(primaryDur, mod(0.98f, scale));
                wf.pause(36);
                wf.pulse(10, mod(0.42f, scale));
                return wf.build();
            }
            case CUE_SKILL_SLAM:
                wf.pulse(10, mod(0.92f, scale));
                wf.pause(24);
                wf.pulse(10, mod(0.30f, scale));
                wf.pause(140);
                wf.pulse(10, mod(0.42f, scale));
                return wf.build();
            case CUE_COMBAT_HEAVY_HIT: {
                int primaryDur = bias >= 0.06f ? 18 : 54;
                wf.pulse(primaryDur, mod(0.96f, scale));
                wf.pause(24);
                wf.pulse(10, mod(0.46f, scale));
                return wf.build();
            }
            default:
                return null;
        }
    }

    static boolean isFresh(long nowUptimeMs, long enqueuedUptimeMs) {
        long age = nowUptimeMs - enqueuedUptimeMs;
        return age >= 0L && age <= MAX_DISPATCH_AGE_MS;
    }

    static int decodeLegacyTouchFeedbackPreference(int sdkInt, SettingIntReader reader) {
        if (sdkInt >= Build.VERSION_CODES.TIRAMISU) return LEGACY_TOUCH_ENABLED;
        try {
            return reader.read() != 0 ? LEGACY_TOUCH_ENABLED : LEGACY_TOUCH_DISABLED;
        } catch (Settings.SettingNotFoundException | RuntimeException ignored) {
            return LEGACY_TOUCH_UNREADABLE;
        }
    }

    private static int pickForGap(int preferredId, int fallbackId, int maxDurationMs, int[] durations) {
        return durationOf(preferredId, durations) <= maxDurationMs ? preferredId : fallbackId;
    }

    private static float clampUnit(float value, float minValue) {
        if (Float.isNaN(value) || value < minValue) return minValue;
        if (value > 1.0f) return 1.0f;
        return value;
    }

    private static float mod(float baseIntensity, float scale) {
        return clampUnit(baseIntensity * scale, 0.05f);
    }

    private static boolean performOnUiThread(
            Ui ui,
            Activity activity,
            int expectedGeneration,
            long enqueuedAt,
            int cue,
            float normScale,
            float normBias,
            int fallbackEffect
    ) {
        if (!isFresh(ui.now(), enqueuedAt)) return false;
        synchronized (LOCK) {
            if (GENERATION.get() != expectedGeneration || resumedGameActivity.get() != activity) {
                return false;
            }
        }
        if (activity.isFinishing() || activity.isDestroyed()) return false;
        View decor = ui.decor(activity);
        if (decor == null || !decor.isAttachedToWindow() || !decor.hasWindowFocus()) return false;

        // Require Android 12+ (API 31+) for VibrationEffect.Composition: Android 11 VibratorService
        // reports all primitives supported whenever composition is present (causing silent drops)
        // and lacks Vibrator.getPrimitiveDurations for hardware-accurate multi-beat timing.
        Context host = ui.hostContext();
        if (ui.sdkInt() >= Build.VERSION_CODES.S && host != null) {
            int touchPref = ui.readLegacyTouchFeedbackPreference(host);
            if (touchPref == LEGACY_TOUCH_DISABLED) return false;
            if (touchPref == LEGACY_TOUCH_ENABLED
                    && ui.playLinearMotor(host, cue, normScale, normBias)) {
                return true;
            }
        }
        return decor.performHapticFeedback(fallbackEffect);
    }

    @SuppressWarnings("deprecation")
    private static int readLegacyTouchFeedbackPreference(Context context) {
        return decodeLegacyTouchFeedbackPreference(
                Build.VERSION.SDK_INT,
                () -> Settings.System.getInt(
                        context.getContentResolver(),
                        Settings.System.HAPTIC_FEEDBACK_ENABLED
                )
        );
    }

    @SuppressLint("NewApi")
    private static boolean tryLinearMotorHaptic(
            Context context,
            int cue,
            float normScale,
            float normBias
    ) {
        try {
            Vibrator vibrator = ensureVibratorOnUiThread(context);
            if (vibrator == null) return false;
            VibrationEffect effect;
            if (cachedMotorTier == TIER_COMPOSITION) {
                effect = EFFECT_CACHE.getOrBuild(
                        cue,
                        cachedSupportedCaps,
                        cachedDurationsMs,
                        normScale,
                        normBias,
                        Api31::compose
                );
            } else if (cachedMotorTier == TIER_AMPLITUDE_WAVEFORM) {
                effect = EFFECT_CACHE.getOrBuild(
                        cue,
                        normScale,
                        normBias,
                        (s, b) -> Api31.composeWaveform(resolveWaveform(cue, s, b))
                );
            } else {
                return false;
            }
            if (effect == null) return false;
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                Api33.vibrateTouch(vibrator, effect);
            } else {
                Api31.vibrateLegacyTouch(vibrator, effect);
            }
            return true;
        } catch (RuntimeException ignored) {
            return false;
        }
    }

    @SuppressLint("NewApi")
    private static Vibrator ensureVibratorOnUiThread(Context context) {
        if (vibratorProbed) return cachedVibrator;
        Vibrator vibrator = Api31.defaultVibrator(context);
        if (vibrator == null || !vibrator.hasVibrator()) {
            vibratorProbed = true;
            return null;
        }

        int caps = Api31.querySupportedCaps(vibrator);
        if (caps < 0) return null;
        boolean hasAmplitude =
                (caps & (CAP_TICK | CAP_CLICK)) == 0 && vibrator.hasAmplitudeControl();
        int tier = selectMotorTier(caps, hasAmplitude);
        if (tier == TIER_FALLBACK) {
            vibratorProbed = true;
            return null;
        }
        int[] durations = tier == TIER_COMPOSITION
                ? sanitizeDurations(Api31.queryPrimitiveDurations(vibrator))
                : FALLBACK_DURATIONS_MS;
        vibratorProbed = true;
        cachedVibrator = vibrator;
        cachedMotorTier = tier;
        cachedSupportedCaps = tier == TIER_COMPOSITION ? caps : 0;
        cachedDurationsMs = durations;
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

    private static void clearIfCurrent(Activity activity, Ui ui) {
        if (!isGameActivity(activity)) return;
        boolean cleared = false;
        synchronized (LOCK) {
            if (resumedGameActivity.get() == activity) {
                resumedGameActivity = new WeakReference<>(null);
                GENERATION.incrementAndGet();
                cleared = true;
            }
        }
        if (cleared) ui.cancelLinearMotor();
    }

    @SuppressLint("NewApi")
    private static final class Api31 {
        private static final int[] QUERY_PRIMITIVE_IDS = new int[] {
            VibrationEffect.Composition.PRIMITIVE_TICK,
            VibrationEffect.Composition.PRIMITIVE_CLICK,
            VibrationEffect.Composition.PRIMITIVE_QUICK_RISE,
            VibrationEffect.Composition.PRIMITIVE_QUICK_FALL,
            VibrationEffect.Composition.PRIMITIVE_LOW_TICK,
            VibrationEffect.Composition.PRIMITIVE_THUD,
        };

        private static final AudioAttributes TOUCH_AUDIO_ATTRIBUTES =
                new AudioAttributes.Builder()
                        .setUsage(AudioAttributes.USAGE_ASSISTANCE_SONIFICATION)
                        .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
                        .build();

        private Api31() {}

        static Vibrator defaultVibrator(Context context) {
            VibratorManager manager = context.getSystemService(VibratorManager.class);
            return manager != null ? manager.getDefaultVibrator() : null;
        }

        static int querySupportedCaps(Vibrator vibrator) {
            boolean[] supported = vibrator.arePrimitivesSupported(QUERY_PRIMITIVE_IDS);
            if (supported == null || supported.length != QUERY_PRIMITIVE_IDS.length) return -1;
            int caps = 0;
            if (supported[IDX_TICK]) caps |= CAP_TICK;
            if (supported[IDX_CLICK]) caps |= CAP_CLICK;
            if (supported[IDX_QUICK_RISE]) caps |= CAP_QUICK_RISE;
            if (supported[IDX_QUICK_FALL]) caps |= CAP_QUICK_FALL;
            if (supported[IDX_LOW_TICK]) caps |= CAP_LOW_TICK;
            if (supported[IDX_THUD]) caps |= CAP_THUD;
            return caps;
        }

        static int[] queryPrimitiveDurations(Vibrator vibrator) {
            try {
                return vibrator.getPrimitiveDurations(QUERY_PRIMITIVE_IDS);
            } catch (RuntimeException ignored) {
                return null;
            }
        }

        static VibrationEffect compose(PrimitiveStep[] steps) {
            VibrationEffect.Composition composition = VibrationEffect.startComposition();
            for (PrimitiveStep step : steps) {
                composition.addPrimitive(step.primitiveId, step.scale, step.delayMs);
            }
            return composition.compose();
        }

        static VibrationEffect composeWaveform(WaveformSpec spec) {
            if (spec == null || spec.timingsMs.length == 0) return null;
            return VibrationEffect.createWaveform(spec.timingsMs, spec.amplitudes, -1);
        }

        @SuppressWarnings("deprecation")
        static void vibrateLegacyTouch(Vibrator vibrator, VibrationEffect effect) {
            vibrator.vibrate(effect, TOUCH_AUDIO_ATTRIBUTES);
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
