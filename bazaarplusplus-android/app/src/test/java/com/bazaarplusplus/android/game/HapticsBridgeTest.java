package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import android.app.Activity;
import android.app.Application;
import android.os.Build;
import android.view.HapticFeedbackConstants;
import android.view.View;

import org.junit.Test;

public final class HapticsBridgeTest {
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
        events.onActivityDestroyed(game);
        assertEquals(1, queue.effects);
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
    public void drops_stale_or_clock_skewed_callbacks() {
        assertTrue(HapticsBridge.isFresh(1000L, 1000L));
        assertTrue(HapticsBridge.isFresh(1150L, 1000L));
        assertFalse(HapticsBridge.isFresh(1151L, 1000L));
        assertFalse(HapticsBridge.isFresh(999L, 1000L));
    }
}

// The real Activity lives in the separately packaged game bridge.
final class GameActivity extends Activity {}
