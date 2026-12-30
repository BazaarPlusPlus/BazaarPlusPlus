package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import android.os.Build;
import android.os.VibrationEffect;
import android.view.HapticFeedbackConstants;

import org.junit.Test;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;

public final class HapticsBridgeTest {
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
    }

    @Test
    public void falls_back_for_api_29_and_rejects_unknown_cues() {
        assertEquals(HapticFeedbackConstants.VIRTUAL_KEY, HapticsBridge.resolveEffect(HapticsBridge.CUE_CARD_DROP, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.CONTEXT_CLICK, HapticsBridge.resolveEffect(HapticsBridge.CUE_REROLL, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.CONTEXT_CLICK, HapticsBridge.resolveEffect(HapticsBridge.CUE_UPGRADE_SPARK, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_SOFT_REJECT, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.VIRTUAL_KEY, HapticsBridge.resolveEffect(HapticsBridge.CUE_VICTORY_BANNER, Build.VERSION_CODES.Q));
        assertEquals(HapticFeedbackConstants.LONG_PRESS, HapticsBridge.resolveEffect(HapticsBridge.CUE_DEFEAT_BANNER, Build.VERSION_CODES.Q));
        assertEquals(-1, HapticsBridge.resolveEffect(-1, Build.VERSION_CODES.R));
        assertEquals(-1, HapticsBridge.resolveEffect(99, Build.VERSION_CODES.R));
    }

    @Test
    public void resolves_linear_motor_primitives_for_all_cues_within_hardware_caps() {
        int[] capSets = new int[] {
            HapticsBridge.CAP_API_31_ALL,
            HapticsBridge.CAP_API_30_ALL,
            HapticsBridge.CAP_CLICK | HapticsBridge.CAP_TICK,
            HapticsBridge.CAP_CLICK,
            HapticsBridge.CAP_TICK,
        };
        for (int caps : capSets) {
            for (int cue = 0; cue < HapticsBridge.CUE_COUNT; cue++) {
                HapticsBridge.PrimitiveStep[] steps = HapticsBridge.resolvePrimitives(cue, caps);
                assertNotNull("cue " + cue + " caps " + caps, steps);
                assertTrue(steps.length > 0);
                assertEquals(0, steps[0].delayMs);
                for (HapticsBridge.PrimitiveStep step : steps) {
                    assertTrue(step.scale > 0.0f && step.scale <= 1.0f);
                    assertTrue(step.delayMs >= 0);
                    assertTrue(
                            "unsupported primitive " + step.primitiveId + " for caps " + caps,
                            (caps & capBitFor(step.primitiveId)) != 0
                    );
                }
            }
            assertNull(HapticsBridge.resolvePrimitives(-1, caps));
            assertNull(HapticsBridge.resolvePrimitives(HapticsBridge.CUE_COUNT, caps));
        }

        assertNull(HapticsBridge.resolvePrimitives(HapticsBridge.CUE_BUTTON_TAP, 0));
        assertNull(HapticsBridge.resolvePrimitives(HapticsBridge.CUE_BUTTON_TAP, HapticsBridge.CAP_THUD));
    }

    @Test
    public void api_30_caps_never_emit_api_31_only_primitives() {
        for (int cue = 0; cue < HapticsBridge.CUE_COUNT; cue++) {
            HapticsBridge.PrimitiveStep[] steps =
                    HapticsBridge.resolvePrimitives(cue, HapticsBridge.CAP_API_30_ALL);
            assertNotNull(steps);
            for (HapticsBridge.PrimitiveStep step : steps) {
                assertTrue(step.primitiveId != VibrationEffect.Composition.PRIMITIVE_THUD);
                assertTrue(step.primitiveId != VibrationEffect.Composition.PRIMITIVE_LOW_TICK);
            }
        }
    }

    @Test
    public void rich_cues_use_multi_step_material_waveforms() {
        HapticsBridge.PrimitiveStep[] cardDrop =
                HapticsBridge.resolvePrimitives(HapticsBridge.CUE_CARD_DROP, HapticsBridge.CAP_API_31_ALL);
        assertEquals(2, cardDrop.length);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_THUD, cardDrop[0].primitiveId);

        HapticsBridge.PrimitiveStep[] reroll =
                HapticsBridge.resolvePrimitives(HapticsBridge.CUE_REROLL, HapticsBridge.CAP_API_31_ALL);
        assertEquals(3, reroll.length);

        HapticsBridge.PrimitiveStep[] upgrade =
                HapticsBridge.resolvePrimitives(HapticsBridge.CUE_UPGRADE_SPARK, HapticsBridge.CAP_API_31_ALL);
        assertEquals(2, upgrade.length);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_QUICK_RISE, upgrade[0].primitiveId);

        HapticsBridge.PrimitiveStep[] victory =
                HapticsBridge.resolvePrimitives(HapticsBridge.CUE_VICTORY_BANNER, HapticsBridge.CAP_API_31_ALL);
        assertEquals(4, victory.length);

        HapticsBridge.PrimitiveStep[] defeat =
                HapticsBridge.resolvePrimitives(HapticsBridge.CUE_DEFEAT_BANNER, HapticsBridge.CAP_API_31_ALL);
        assertEquals(2, defeat.length);
        assertEquals(VibrationEffect.Composition.PRIMITIVE_QUICK_FALL, defeat[1].primitiveId);
    }

    @Test
    public void drops_stale_or_clock_skewed_callbacks() {
        assertTrue(HapticsBridge.isFresh(1000L, 1000L));
        assertTrue(HapticsBridge.isFresh(1150L, 1000L));
        assertFalse(HapticsBridge.isFresh(1151L, 1000L));
        assertFalse(HapticsBridge.isFresh(999L, 1000L));
    }

    @Test
    public void manifest_declares_game_mode_and_vibrate_permission() throws Exception {
        Path manifestPath = Paths.get("src/main/AndroidManifest.xml");
        Path configPath = Paths.get("src/main/res/xml/game_mode_config.xml");
        String manifest = new String(Files.readAllBytes(manifestPath), StandardCharsets.UTF_8);
        String config = new String(Files.readAllBytes(configPath), StandardCharsets.UTF_8);

        assertTrue(manifest.contains("android.permission.VIBRATE"));
        assertTrue(manifest.contains("android:appCategory=\"game\""));
        assertTrue(manifest.contains("android:name=\"android.game_mode_config\""));
        assertTrue(manifest.contains("android:resource=\"@xml/game_mode_config\""));

        assertTrue(config.contains("<game-mode-config"));
        assertTrue(config.contains("android:supportsBatteryGameMode=\"false\""));
        assertTrue(config.contains("android:supportsPerformanceGameMode=\"false\""));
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
