package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertArrayEquals;
import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNotSame;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertSame;
import static org.junit.Assert.assertTrue;

import android.app.Activity;
import android.app.Application;
import android.content.Context;
import android.os.Build;
import android.os.VibrationEffect;
import android.provider.Settings;
import android.view.HapticFeedbackConstants;
import android.view.View;

import org.junit.Test;

import java.util.concurrent.atomic.AtomicInteger;

public final class HapticsBridgeTest {
    private static final int[] FAST_MOTOR_DURATIONS = new int[] { 5, 12, 80, 45, 12, 25 };
    private static final int[] AOSP_SLOW_DURATIONS = new int[] { 5, 12, 150, 100, 12, 300 };

    @Test
    public void queuedFeedbackRequiresCurrentGameGenerationFocusAndFreshness() {
        Application.ActivityLifecycleCallbacks events = HapticsBridge.callbacks();
        Activity game = new GameActivity();
        Activity other = new Activity();
        class Queue extends HapticsBridge.Ui {
            long time;
            boolean focused = true;
            int effects;
            java.util.function.BooleanSupplier pending;
            @Override long now() { return time; }
            @Override boolean dispatch(java.util.function.BooleanSupplier perform) {
                pending = perform;
                return true;
            }
            @Override View decor(Activity activity) {
                return new View(activity) {
                    @Override public boolean isAttachedToWindow() { return true; }
                    @Override public boolean hasWindowFocus() { return focused; }
                    @Override public boolean performHapticFeedback(int effect) {
                        assertEquals(HapticFeedbackConstants.KEYBOARD_TAP, effect);
                        effects++;
                        return true;
                    }
                };
            }
            void enqueue() { assertTrue(HapticsBridge.tryHaptic(HapticsBridge.CUE_BUTTON_TAP, this)); }
        }
        Queue queue = new Queue();
        try {
            events.onActivityResumed(other);
            assertFalse(HapticsBridge.tryHaptic(1));
            events.onActivityResumed(game);
            queue.enqueue();
            events.onActivityResumed(other);
            events.onActivityPaused(other);
            queue.time = 150;
            assertTrue(queue.pending.getAsBoolean());
            queue.enqueue();
            queue.time += 151;
            assertFalse(queue.pending.getAsBoolean());
            queue.enqueue();
            queue.focused = false;
            assertFalse(queue.pending.getAsBoolean());
            queue.focused = true;
            for (java.util.function.Consumer<Activity> leave : java.util.List.<java.util.function.Consumer<Activity>>of(
                    events::onActivityPaused, events::onActivityStopped, events::onActivityDestroyed)) {
                queue.enqueue();
                leave.accept(game);
                assertFalse(HapticsBridge.tryHaptic(1, queue));
                events.onActivityResumed(game);
                assertFalse(queue.pending.getAsBoolean());
            }
            assertEquals(1, queue.effects);
        } finally {
            events.onActivityDestroyed(game);
        }
    }

    @Test
    public void linearMotorRequiresApi31AndRespectsTouchSettingFallbackAndCancel() {
        Activity game = new GameActivity();
        Context fakeHost = new Activity();
        class LinearUi extends HapticsBridge.Ui {
            int sdk = Build.VERSION_CODES.TIRAMISU;
            int touchPref = HapticsBridge.LEGACY_TOUCH_ENABLED;
            boolean linearAvailable = true;
            int linearCalls;
            int lastCue = -1;
            float lastScale = Float.NaN;
            float lastBias = Float.NaN;
            int fallbackCalls;
            int cancelCalls;
            java.util.function.BooleanSupplier pending;

            @Override long now() { return 1000L; }
            @Override int sdkInt() { return sdk; }
            @Override Context hostContext() { return fakeHost; }
            @Override int readLegacyTouchFeedbackPreference(Context context) {
                assertSame(fakeHost, context);
                return touchPref;
            }
            @Override boolean playLinearMotor(Context context, int cue, float scale, float bias) {
                assertSame(fakeHost, context);
                if (!linearAvailable) return false;
                linearCalls++;
                lastCue = cue;
                lastScale = scale;
                lastBias = bias;
                return true;
            }
            @Override void cancelLinearMotor() { cancelCalls++; }
            @Override boolean dispatch(java.util.function.BooleanSupplier perform) {
                pending = perform;
                return true;
            }
            @Override View decor(Activity activity) {
                return new View(activity) {
                    @Override public boolean isAttachedToWindow() { return true; }
                    @Override public boolean hasWindowFocus() { return true; }
                    @Override public boolean performHapticFeedback(int effect) {
                        fallbackCalls++;
                        return true;
                    }
                };
            }
        }

        LinearUi ui = new LinearUi();
        Application.ActivityLifecycleCallbacks events = HapticsBridge.callbacks(ui);
        try {
            events.onActivityResumed(game);

            // API 30 (Android 11) must always fall back to View.performHapticFeedback even when
            // linear motor is available, avoiding AOSP VibratorService primitive misreporting.
            ui.sdk = Build.VERSION_CODES.R;
            assertTrue(HapticsBridge.tryHapticScaled(HapticsBridge.CUE_UPGRADE_SPARK, 1.0f, 0.0f, ui));
            assertTrue(ui.pending.getAsBoolean());
            assertEquals(0, ui.linearCalls);
            assertEquals(1, ui.fallbackCalls);

            // API 33 linear motor receives iOS-aligned clamped scale [0.15, 1.0] and bias [-0.50, 0.50].
            ui.sdk = Build.VERSION_CODES.TIRAMISU;
            assertTrue(HapticsBridge.tryHapticScaled(HapticsBridge.CUE_CARD_DROP, 2.5f, -0.9f, ui));
            assertTrue(ui.pending.getAsBoolean());
            assertEquals(1, ui.linearCalls);
            assertEquals(HapticsBridge.CUE_CARD_DROP, ui.lastCue);
            assertEquals(1.0f, ui.lastScale, 0.0001f);
            assertEquals(-0.50f, ui.lastBias, 0.0001f);
            assertEquals(1, ui.fallbackCalls);

            // Fixed cues force (1.0, 0.0) even when non-default modulation is passed.
            assertTrue(HapticsBridge.tryHapticScaled(HapticsBridge.CUE_DEFEAT_BANNER, 0.5f, 0.3f, ui));
            assertTrue(ui.pending.getAsBoolean());
            assertEquals(2, ui.linearCalls);
            assertEquals(1.0f, ui.lastScale, 0.0001f);
            assertEquals(0.0f, ui.lastBias, 0.0001f);

            // API 31-32 system touch feedback disabled suppresses both linear motor and fallback.
            ui.sdk = Build.VERSION_CODES.S;
            ui.touchPref = HapticsBridge.LEGACY_TOUCH_DISABLED;
            assertTrue(HapticsBridge.tryHapticScaled(HapticsBridge.CUE_BOARD_SLAM, 1.0f, 0.0f, ui));
            assertFalse(ui.pending.getAsBoolean());
            assertEquals(2, ui.linearCalls);
            assertEquals(1, ui.fallbackCalls);

            // Unreadable touch feedback setting falls back to View.performHapticFeedback.
            ui.touchPref = HapticsBridge.LEGACY_TOUCH_UNREADABLE;
            assertTrue(HapticsBridge.tryHapticScaled(HapticsBridge.CUE_BOARD_SLAM, 1.0f, 0.0f, ui));
            assertTrue(ui.pending.getAsBoolean());
            assertEquals(2, ui.linearCalls);
            assertEquals(2, ui.fallbackCalls);

            // Non-primitive linear motor fallback invokes View.performHapticFeedback cleanly.
            ui.touchPref = HapticsBridge.LEGACY_TOUCH_ENABLED;
            ui.linearAvailable = false;
            assertTrue(HapticsBridge.tryHapticScaled(HapticsBridge.CUE_SKILL_SLAM, 1.0f, 0.0f, ui));
            assertTrue(ui.pending.getAsBoolean());
            assertEquals(2, ui.linearCalls);
            assertEquals(3, ui.fallbackCalls);

            // Leaving game activity cancels any in-flight linear motor waveform.
            events.onActivityPaused(game);
            assertEquals(1, ui.cancelCalls);
            events.onActivityStopped(game);
            assertEquals(1, ui.cancelCalls);
            events.onActivityResumed(game);
            events.onActivityDestroyed(game);
            assertEquals(2, ui.cancelCalls);
        } finally {
            events.onActivityDestroyed(game);
        }
    }

    @Test
    public void decodesLegacyTouchFeedbackSettingIncludingMissingValueFallback() {
        assertEquals(
                HapticsBridge.LEGACY_TOUCH_ENABLED,
                HapticsBridge.decodeLegacyTouchFeedbackPreference(Build.VERSION_CODES.S, () -> 1)
        );
        assertEquals(
                HapticsBridge.LEGACY_TOUCH_DISABLED,
                HapticsBridge.decodeLegacyTouchFeedbackPreference(Build.VERSION_CODES.S, () -> 0)
        );
        assertEquals(
                HapticsBridge.LEGACY_TOUCH_UNREADABLE,
                HapticsBridge.decodeLegacyTouchFeedbackPreference(
                        Build.VERSION_CODES.S,
                        () -> { throw new Settings.SettingNotFoundException("missing"); }
                )
        );
        assertEquals(
                HapticsBridge.LEGACY_TOUCH_ENABLED,
                HapticsBridge.decodeLegacyTouchFeedbackPreference(
                        Build.VERSION_CODES.TIRAMISU,
                        () -> { throw new Settings.SettingNotFoundException("ignored on 33+"); }
                )
        );
    }

    @Test
    public void maps_all_cues_on_api_30_and_above() {
        assertEquals(HapticFeedbackConstants.CLOCK_TICK, HapticsBridge.resolveEffect(HapticsBridge.CUE_SOFT_TICK, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.KEYBOARD_TAP, HapticsBridge.resolveEffect(HapticsBridge.CUE_BUTTON_TAP, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.CONTEXT_CLICK, HapticsBridge.resolveEffect(HapticsBridge.CUE_EVENT_SELECT, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.GESTURE_END, HapticsBridge.resolveEffect(HapticsBridge.CUE_CARD_DROP, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.VIRTUAL_KEY, HapticsBridge.resolveEffect(HapticsBridge.CUE_COIN_CLINK, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.GESTURE_START, HapticsBridge.resolveEffect(HapticsBridge.CUE_REROLL, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.CONFIRM, HapticsBridge.resolveEffect(HapticsBridge.CUE_UPGRADE_SPARK, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.REJECT, HapticsBridge.resolveEffect(HapticsBridge.CUE_SOFT_REJECT, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_COMBAT_IMPACT_WIN, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.CONTEXT_CLICK, HapticsBridge.resolveEffect(HapticsBridge.CUE_COMBAT_IMPACT_LOSS, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.CONFIRM, HapticsBridge.resolveEffect(HapticsBridge.CUE_VICTORY_BANNER, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.REJECT, HapticsBridge.resolveEffect(HapticsBridge.CUE_DEFEAT_BANNER, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.GESTURE_START, HapticsBridge.resolveEffect(HapticsBridge.CUE_STORAGE_OPEN, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.GESTURE_END, HapticsBridge.resolveEffect(HapticsBridge.CUE_STORAGE_CLOSE, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.GESTURE_END, HapticsBridge.resolveEffect(HapticsBridge.CUE_CARD_LAND, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_BOARD_SLAM, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.CONFIRM, HapticsBridge.resolveEffect(HapticsBridge.CUE_SKILL_SLAM, Build.VERSION_CODES.R));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_COMBAT_HEAVY_HIT, Build.VERSION_CODES.R));
    }

    @Test
    public void falls_back_for_api_29_and_rejects_unknown_cues() {
        assertEquals(HapticFeedbackConstants.VIRTUAL_KEY, HapticsBridge.resolveEffect(HapticsBridge.CUE_CARD_DROP, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.CONTEXT_CLICK, HapticsBridge.resolveEffect(HapticsBridge.CUE_REROLL, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.CONTEXT_CLICK, HapticsBridge.resolveEffect(HapticsBridge.CUE_UPGRADE_SPARK, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_SOFT_REJECT, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.VIRTUAL_KEY, HapticsBridge.resolveEffect(HapticsBridge.CUE_VICTORY_BANNER, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_DEFEAT_BANNER, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.VIRTUAL_KEY, HapticsBridge.resolveEffect(HapticsBridge.CUE_STORAGE_OPEN, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.VIRTUAL_KEY, HapticsBridge.resolveEffect(HapticsBridge.CUE_STORAGE_CLOSE, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.KEYBOARD_TAP, HapticsBridge.resolveEffect(HapticsBridge.CUE_CARD_LAND, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_BOARD_SLAM, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.VIRTUAL_KEY, HapticsBridge.resolveEffect(HapticsBridge.CUE_SKILL_SLAM, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_COMBAT_HEAVY_HIT, Build.VERSION_CODES.Q));
        assertEquals(-1, HapticsBridge.resolveEffect(-1, Build.VERSION_CODES.R));
        assertEquals(-1, HapticsBridge.resolveEffect(18, Build.VERSION_CODES.R));
        assertEquals(-1, HapticsBridge.resolveEffect(99, Build.VERSION_CODES.R));
    }

    @Test
    public void resolves_primitives_for_all_cues_across_capability_and_duration_profiles() {
        int[] capSets = new int[] {
            HapticsBridge.CAP_API_31_ALL,
            HapticsBridge.CAP_TICK | HapticsBridge.CAP_CLICK | HapticsBridge.CAP_QUICK_RISE
                    | HapticsBridge.CAP_QUICK_FALL,
            HapticsBridge.CAP_TICK,
            HapticsBridge.CAP_CLICK,
            HapticsBridge.CAP_CLICK | HapticsBridge.CAP_THUD,
        };
        int[][] profiles = new int[][] { FAST_MOTOR_DURATIONS, AOSP_SLOW_DURATIONS, null };
        float[] scales = new float[] { 0.15f, 0.72f, 1.0f, Float.NaN, Float.POSITIVE_INFINITY };
        float[] biases = new float[] { -0.50f, -0.075f, 0.0f, 0.22f, Float.NaN };

        for (int[] profile : profiles) {
            for (int caps : capSets) {
                for (int cue = 0; cue < 18; cue++) {
                    for (float scale : scales) {
                        for (float bias : biases) {
                            HapticsBridge.PrimitiveStep[] steps =
                                    HapticsBridge.resolvePrimitives(cue, caps, profile, scale, bias);
                            assertNotNull("expected primitives for cue " + cue, steps);
                            assertTrue(steps.length >= 1);
                            for (HapticsBridge.PrimitiveStep step : steps) {
                                assertTrue(step.scale >= 0.05f && step.scale <= 1.0f);
                                assertTrue(step.delayMs >= 0);
                                assertTrue(
                                        "unsupported primitive " + step.primitiveId + " for caps " + caps,
                                        (caps & capBitFor(step.primitiveId)) != 0
                                );
                            }
                        }
                    }
                }
                assertNull(HapticsBridge.resolvePrimitives(-1, caps, profile));
                assertNull(HapticsBridge.resolvePrimitives(18, caps, profile));
            }
        }

        assertNull(HapticsBridge.resolvePrimitives(HapticsBridge.CUE_BUTTON_TAP, 0, FAST_MOTOR_DURATIONS));
        assertNull(HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_BUTTON_TAP, HapticsBridge.CAP_THUD, FAST_MOTOR_DURATIONS));
    }

    @Test
    public void reconstructed_start_times_match_ios_beats_and_hold_windows_on_fast_and_slow_motors() {
        for (int[] profile : new int[][] { FAST_MOTOR_DURATIONS, AOSP_SLOW_DURATIONS }) {
            assertArrayEquals(new int[] { 0, 38 }, startTimes(HapticsBridge.CUE_EVENT_SELECT, profile));
            assertArrayEquals(new int[] { 0, 60 }, startTimes(HapticsBridge.CUE_COIN_CLINK, profile));
            assertArrayEquals(new int[] { 0, 50, 104 }, startTimes(HapticsBridge.CUE_REROLL, profile));
            assertArrayEquals(new int[] { 0, 80 }, startTimes(HapticsBridge.CUE_SOFT_REJECT, profile));
            assertArrayEquals(new int[] { 0, 246 }, startTimes(HapticsBridge.CUE_STORAGE_OPEN, profile));
            assertArrayEquals(new int[] { 0, 167, 206 }, startTimes(HapticsBridge.CUE_STORAGE_CLOSE, profile));
            assertArrayEquals(new int[] { 0, 22, 184 }, startTimes(HapticsBridge.CUE_SKILL_SLAM, profile));

            int[] upgrade = startTimes(HapticsBridge.CUE_UPGRADE_SPARK, profile);
            assertEquals(102, upgrade[upgrade.length - 1]);

            int[] victory = startTimes(HapticsBridge.CUE_VICTORY_BANNER, profile);
            assertEquals(0, victory[0]);
            assertEquals(85, victory[1]);
            assertEquals(175, victory[2]);
            assertTrue("VictoryBanner must finish inside 300ms hold", totalEnd(HapticsBridge.CUE_VICTORY_BANNER, profile) <= 300);

            int[] defeat = startTimes(HapticsBridge.CUE_DEFEAT_BANNER, profile);
            assertEquals(183, defeat[0]);
            assertEquals(333, defeat[defeat.length - 1]);
            assertTrue("DefeatBanner must finish inside 360ms hold", totalEnd(HapticsBridge.CUE_DEFEAT_BANNER, profile) <= 360);

            int[] boardSlam = startTimes(HapticsBridge.CUE_BOARD_SLAM, profile);
            assertEquals(0, boardSlam[0]);
            assertEquals(83, boardSlam[boardSlam.length - 1]);
            assertTrue("BoardSlam must finish inside 105ms hold", totalEnd(HapticsBridge.CUE_BOARD_SLAM, profile) <= 105);

            assertTrue("SkillSlam must finish inside 210ms hold", totalEnd(HapticsBridge.CUE_SKILL_SLAM, profile) <= 210);
            assertTrue("CombatImpactWin must finish inside 160ms hold", totalEnd(HapticsBridge.CUE_COMBAT_IMPACT_WIN, profile) <= 160);
            assertTrue("CombatImpactLoss must finish inside 160ms hold", totalEnd(HapticsBridge.CUE_COMBAT_IMPACT_LOSS, profile) <= 160);
            assertTrue("CombatHeavyHit must finish inside 100ms hold", totalEnd(HapticsBridge.CUE_COMBAT_HEAVY_HIT, profile) <= 100);
        }

        // Asymmetric short-primitive durations (LOW_TICK=25ms > 22ms budget) fall back to TICK so BoardSlam still ends <= 105ms.
        int[] longLowTick = new int[] { 5, 12, 80, 45, 25, 25 };
        assertTrue(totalEnd(HapticsBridge.CUE_BOARD_SLAM, longLowTick) <= 105);

        // Fast motor keeps THUD & QUICK_FALL on BoardSlam and THUD on StorageClose; slow 300ms THUD swaps to CLICK.
        HapticsBridge.PrimitiveStep[] fastBoard = HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_BOARD_SLAM, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS);
        assertEquals(3, fastBoard.length);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_THUD, fastBoard[0].primitiveId);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_QUICK_FALL, fastBoard[1].primitiveId);

        HapticsBridge.PrimitiveStep[] slowBoard = HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_BOARD_SLAM, HapticsBridge.CAP_API_31_ALL, AOSP_SLOW_DURATIONS);
        assertEquals(2, slowBoard.length);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_CLICK, slowBoard[0].primitiveId);
    }

    @Test
    public void modulation_matches_ios_intensity_rounding_material_shifts_and_fixed_cues() {
        // Small card (0.72, +0.22) matches haptics_ios.m intensity 0.94 * 0.72 = 0.6768 and uses crisp CLICK.
        HapticsBridge.PrimitiveStep[] smallCard = HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.72f, 0.22f);
        HapticsBridge.PrimitiveStep[] largeCard = HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 1.0f, -0.12f);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_CLICK, smallCard[0].primitiveId);
        assertEquals(0.94f * 0.72f, smallCard[0].scale, 0.0001f);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_THUD, largeCard[0].primitiveId);
        assertEquals(0.94f, largeCard[0].scale, 0.0001f);

        // Negative half-value quantization matches C lroundf (-0.075 * 100 -> -8, crossing the -0.08 material edge).
        assertEquals(-8, HapticsBridge.roundHalfAwayFromZero(-7.5f));
        assertEquals(8, HapticsBridge.roundHalfAwayFromZero(7.5f));
        HapticsBridge.EffectCache<HapticsBridge.PrimitiveStep[]> stepCache = new HapticsBridge.EffectCache<>();
        HapticsBridge.PrimitiveStep[] quantLand = stepCache.getOrBuild(
                HapticsBridge.CUE_CARD_LAND,
                HapticsBridge.CAP_API_31_ALL,
                FAST_MOTOR_DURATIONS,
                1.0f,
                -0.075f,
                steps -> steps
        );
        assertEquals(VibrationEffect.Composition.PRIMITIVE_THUD, quantLand[0].primitiveId);

        // Sharpness bias shifts CombatHeavyHit material between crisp CLICK and heavy THUD on fast motors.
        HapticsBridge.PrimitiveStep[] lightHit = HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_COMBAT_HEAVY_HIT, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.68f, 0.06f);
        HapticsBridge.PrimitiveStep[] massiveHit = HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_COMBAT_HEAVY_HIT, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.98f, -0.06f);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_CLICK, lightHit[0].primitiveId);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_THUD, massiveHit[0].primitiveId);

        // Fixed cues ignore modulation.
        HapticsBridge.PrimitiveStep[] defeatBase = HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_DEFEAT_BANNER, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 1.0f, 0.0f);
        HapticsBridge.PrimitiveStep[] defeatMod = HapticsBridge.resolvePrimitives(
                HapticsBridge.CUE_DEFEAT_BANNER, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.4f, 0.3f);
        assertEquals(defeatBase.length, defeatMod.length);
        for (int i = 0; i < defeatBase.length; i++) {
            assertEquals(defeatBase[i].primitiveId, defeatMod[i].primitiveId);
            assertEquals(defeatBase[i].scale, defeatMod[i].scale, 0.0001f);
            assertEquals(defeatBase[i].delayMs, defeatMod[i].delayMs);
        }
    }

    @Test
    public void quantized_effect_cache_reuses_entries_and_evicts_at_32nd_distinct_slot() {
        HapticsBridge.EffectCache<int[]> cache = new HapticsBridge.EffectCache<>();
        AtomicInteger builds = new AtomicInteger();

        int[] baseDrop = cache.getOrBuild(
                HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 1.0f, 0.0f,
                steps -> new int[] { builds.incrementAndGet() });
        int[] baseDropAgain = cache.getOrBuild(
                HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 1.004f, -0.004f,
                steps -> new int[] { builds.incrementAndGet() });
        assertSame(baseDrop, baseDropAgain);
        assertEquals(1, builds.get());

        // Fixed cues share the default slot regardless of scale/bias.
        int[] fixedA = cache.getOrBuild(
                HapticsBridge.CUE_UPGRADE_SPARK, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 1.0f, 0.0f,
                steps -> new int[] { builds.incrementAndGet() });
        int[] fixedB = cache.getOrBuild(
                HapticsBridge.CUE_UPGRADE_SPARK, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.45f, 0.25f,
                steps -> new int[] { builds.incrementAndGet() });
        assertSame(fixedA, fixedB);
        assertEquals(2, builds.get());

        // Insert slot 0, then 31 distinct modulated entries -> slot 0 still hits; 32nd distinct entry evicts slot 0.
        int[] firstMod = cache.getOrBuild(
                HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.701f, 0.101f,
                steps -> new int[] { builds.incrementAndGet() });
        int[] firstModHit = cache.getOrBuild(
                HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.704f, 0.104f,
                steps -> new int[] { builds.incrementAndGet() });
        assertSame(firstMod, firstModHit);

        for (int i = 1; i <= 31; i++) {
            float scale = 0.20f + i * 0.02f;
            cache.getOrBuild(
                    HapticsBridge.CUE_BOARD_SLAM, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, scale, 0.05f,
                    steps -> new int[] { builds.incrementAndGet() });
        }
        assertSame(firstMod, cache.getOrBuild(
                HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.701f, 0.101f,
                steps -> new int[] { builds.incrementAndGet() }));

        cache.getOrBuild(
                HapticsBridge.CUE_BOARD_SLAM, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.90f, 0.05f,
                steps -> new int[] { builds.incrementAndGet() });
        int[] rebuiltFirst = cache.getOrBuild(
                HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL, FAST_MOTOR_DURATIONS, 0.701f, 0.101f,
                steps -> new int[] { builds.incrementAndGet() });
        assertNotSame(firstMod, rebuiltFirst);
    }

    @Test
    public void drops_stale_or_clock_skewed_callbacks() {
        assertTrue(HapticsBridge.isFresh(1000L, 1000L));
        assertTrue(HapticsBridge.isFresh(1150L, 1000L));
        assertFalse(HapticsBridge.isFresh(1151L, 1000L));
        assertFalse(HapticsBridge.isFresh(999L, 1000L));
    }

    @Test
    public void selectMotorTier_promotesAmplitudeControlWhenCompositionUnavailable() {
        assertEquals(
                HapticsBridge.TIER_COMPOSITION,
                HapticsBridge.selectMotorTier(HapticsBridge.CAP_API_31_ALL, true));
        assertEquals(
                HapticsBridge.TIER_COMPOSITION,
                HapticsBridge.selectMotorTier(HapticsBridge.CAP_TICK, false));
        assertEquals(
                HapticsBridge.TIER_AMPLITUDE_WAVEFORM,
                HapticsBridge.selectMotorTier(0, true));
        assertEquals(
                HapticsBridge.TIER_AMPLITUDE_WAVEFORM,
                HapticsBridge.selectMotorTier(HapticsBridge.CAP_THUD, true));
        assertEquals(
                HapticsBridge.TIER_FALLBACK,
                HapticsBridge.selectMotorTier(0, false));
        assertEquals(
                HapticsBridge.TIER_FALLBACK,
                HapticsBridge.selectMotorTier(HapticsBridge.CAP_THUD, false));
    }

    @Test
    public void resolveWaveform_producesValidAmplitudesAndMultiBeatEnvelopesForAll18Cues() {
        for (int cue = 0; cue < HapticsBridge.CUE_COUNT; cue++) {
            HapticsBridge.WaveformSpec spec = HapticsBridge.resolveWaveform(cue);
            assertNotNull("cue " + cue, spec);
            assertEquals("cue " + cue, spec.timingsMs.length, spec.amplitudes.length);
            assertTrue("cue " + cue, spec.timingsMs.length > 0);
            boolean hasActive = false;
            for (int i = 0; i < spec.timingsMs.length; i++) {
                assertTrue("cue " + cue + " timing " + i, spec.timingsMs[i] > 0);
                assertTrue("cue " + cue + " amp " + i, spec.amplitudes[i] >= 0 && spec.amplitudes[i] <= 255);
                if (spec.amplitudes[i] > 0) hasActive = true;
            }
            assertTrue("cue " + cue + " active pulse", hasActive);
        }
        assertNull(HapticsBridge.resolveWaveform(-1));
        assertNull(HapticsBridge.resolveWaveform(HapticsBridge.CUE_COUNT));

        HapticsBridge.WaveformSpec coin = HapticsBridge.resolveWaveform(HapticsBridge.CUE_COIN_CLINK);
        assertEquals(3, coin.timingsMs.length);
        assertEquals(0, coin.amplitudes[1]);
        assertTrue(coin.amplitudes[0] > coin.amplitudes[2]);

        HapticsBridge.WaveformSpec reroll = HapticsBridge.resolveWaveform(HapticsBridge.CUE_REROLL);
        assertEquals(5, reroll.timingsMs.length);
        assertTrue(reroll.amplitudes[0] < reroll.amplitudes[2] && reroll.amplitudes[2] < reroll.amplitudes[4]);

        HapticsBridge.WaveformSpec defeat = HapticsBridge.resolveWaveform(HapticsBridge.CUE_DEFEAT_BANNER);
        assertEquals(4, defeat.timingsMs.length);
        assertEquals(183L, defeat.timingsMs[0]);
        assertEquals(0, defeat.amplitudes[0]);
        assertTrue(defeat.amplitudes[1] > defeat.amplitudes[3]);
    }

    @Test
    public void resolveWaveform_modulatesScaleAndCardSizeTextureAndLocksFixedCues() {
        HapticsBridge.WaveformSpec smallDrop = HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_DROP, 0.72f, 0.22f);
        HapticsBridge.WaveformSpec stashDrop = HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_DROP, 0.76f, 0.18f);
        HapticsBridge.WaveformSpec medDrop = HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_DROP, 0.84f, 0.10f);
        HapticsBridge.WaveformSpec largeDrop = HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_DROP, 1.00f, 0.00f);
        assertEquals(12L, smallDrop.timingsMs[0]);
        assertEquals(12L, stashDrop.timingsMs[0]);
        assertEquals(18L, medDrop.timingsMs[0]);
        assertEquals(52L, largeDrop.timingsMs[0]);
        assertTrue(smallDrop.amplitudes[0] < medDrop.amplitudes[0] && medDrop.amplitudes[0] < largeDrop.amplitudes[0]);

        HapticsBridge.WaveformSpec smallLand = HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_LAND, 0.64f, 0.24f);
        HapticsBridge.WaveformSpec medLand = HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_LAND, 0.78f, 0.12f);
        HapticsBridge.WaveformSpec largeLand = HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_LAND, 0.90f, 0.02f);
        assertEquals(12L, smallLand.timingsMs[0]);
        assertEquals(14L, medLand.timingsMs[0]);
        assertEquals(24L, largeLand.timingsMs[0]);
        assertTrue(smallLand.amplitudes[0] < medLand.amplitudes[0] && medLand.amplitudes[0] < largeLand.amplitudes[0]);

        // Linear amplitude curve over [110, 255] gives foldable LRA motors crisp taps with full headroom.
        assertEquals(117, HapticsBridge.toWaveformAmplitude(0.0f));
        assertEquals(117, HapticsBridge.toWaveformAmplitude(0.05f));
        assertEquals(117, HapticsBridge.toWaveformAmplitude(Float.NaN));
        assertEquals(183, HapticsBridge.toWaveformAmplitude(0.5f));
        assertTrue(HapticsBridge.toWaveformAmplitude(0.58f) < HapticsBridge.toWaveformAmplitude(0.72f));
        assertEquals(214, HapticsBridge.toWaveformAmplitude(0.72f));
        assertEquals(255, HapticsBridge.toWaveformAmplitude(1.0f));

        HapticsBridge.WaveformSpec winDefault = HapticsBridge.resolveWaveform(HapticsBridge.CUE_COMBAT_IMPACT_WIN, 1.0f, 0.0f);
        HapticsBridge.WaveformSpec winMod = HapticsBridge.resolveWaveform(HapticsBridge.CUE_COMBAT_IMPACT_WIN, 0.25f, 0.40f);
        assertArrayEquals(winDefault.timingsMs, winMod.timingsMs);
        assertArrayEquals(winDefault.amplitudes, winMod.amplitudes);

        HapticsBridge.EffectCache<HapticsBridge.WaveformSpec> cache = new HapticsBridge.EffectCache<>();
        AtomicInteger builds = new AtomicInteger();
        HapticsBridge.WaveformSpec a = cache.getOrBuild(
                HapticsBridge.CUE_CARD_DROP, 0.841f, 0.101f,
                (s, b) -> { builds.incrementAndGet(); return HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_DROP, s, b); });
        HapticsBridge.WaveformSpec b = cache.getOrBuild(
                HapticsBridge.CUE_CARD_DROP, 0.844f, 0.104f,
                (s, bi) -> { builds.incrementAndGet(); return HapticsBridge.resolveWaveform(HapticsBridge.CUE_CARD_DROP, s, bi); });
        assertSame(a, b);
        assertEquals(1, builds.get());
    }

    private static int[] startTimes(int cue, int[] profile) {
        HapticsBridge.PrimitiveStep[] steps = HapticsBridge.resolvePrimitives(
                cue, HapticsBridge.CAP_API_31_ALL, profile);
        assertNotNull(steps);
        int[] starts = new int[steps.length];
        int cursorEnd = 0;
        for (int i = 0; i < steps.length; i++) {
            int start = cursorEnd + steps[i].delayMs;
            starts[i] = start;
            cursorEnd = start + durationFor(steps[i].primitiveId, profile);
        }
        return starts;
    }

    private static int totalEnd(int cue, int[] profile) {
        HapticsBridge.PrimitiveStep[] steps = HapticsBridge.resolvePrimitives(
                cue, HapticsBridge.CAP_API_31_ALL, profile);
        assertNotNull(steps);
        int cursorEnd = 0;
        for (HapticsBridge.PrimitiveStep step : steps) {
            cursorEnd += step.delayMs + durationFor(step.primitiveId, profile);
        }
        return cursorEnd;
    }

    private static int durationFor(int primitiveId, int[] profile) {
        switch (primitiveId) {
            case VibrationEffect.Composition.PRIMITIVE_TICK:
                return profile[0];
            case VibrationEffect.Composition.PRIMITIVE_CLICK:
                return profile[1];
            case VibrationEffect.Composition.PRIMITIVE_QUICK_RISE:
                return profile[2];
            case VibrationEffect.Composition.PRIMITIVE_QUICK_FALL:
                return profile[3];
            case VibrationEffect.Composition.PRIMITIVE_LOW_TICK:
                return profile[4];
            case VibrationEffect.Composition.PRIMITIVE_THUD:
                return profile[5];
            default:
                throw new AssertionError("Unknown primitive " + primitiveId);
        }
    }

    private static int capBitFor(int primitiveId) {
        switch (primitiveId) {
            case VibrationEffect.Composition.PRIMITIVE_TICK:
                return HapticsBridge.CAP_TICK;
            case VibrationEffect.Composition.PRIMITIVE_CLICK:
                return HapticsBridge.CAP_CLICK;
            case VibrationEffect.Composition.PRIMITIVE_QUICK_RISE:
                return HapticsBridge.CAP_QUICK_RISE;
            case VibrationEffect.Composition.PRIMITIVE_QUICK_FALL:
                return HapticsBridge.CAP_QUICK_FALL;
            case VibrationEffect.Composition.PRIMITIVE_LOW_TICK:
                return HapticsBridge.CAP_LOW_TICK;
            case VibrationEffect.Composition.PRIMITIVE_THUD:
                return HapticsBridge.CAP_THUD;
            default:
                return 0;
        }
    }
}

// The real Activity lives in the separately packaged game bridge.
final class GameActivity extends Activity {}
