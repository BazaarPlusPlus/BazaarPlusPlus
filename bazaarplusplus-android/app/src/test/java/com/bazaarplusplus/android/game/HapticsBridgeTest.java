package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import android.os.Build;
import android.view.HapticFeedbackConstants;

import org.junit.Test;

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
    public void drops_stale_or_clock_skewed_callbacks() {
        assertTrue(HapticsBridge.isFresh(1000L, 1000L));
        assertTrue(HapticsBridge.isFresh(1150L, 1000L));
        assertFalse(HapticsBridge.isFresh(1151L, 1000L));
        assertFalse(HapticsBridge.isFresh(999L, 1000L));
    }
}
