package com.bazaarplusplus.android;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

import com.bazaarplusplus.android.diag.AppLog;
import com.bazaarplusplus.android.game.DevGhostPush;
import com.bazaarplusplus.android.game.GhostPushBridge;

import org.json.JSONObject;

/**
 * Debug-only adb simulation receiver (absent from release builds; gated by DUMP permission).
 */
public final class DevGhostPushReceiver extends BroadcastReceiver {
    private static final String TAG = "BppDevGhostPush";

    @Override
    public void onReceive(Context context, Intent intent) {
        if (intent == null) return;
        String action = intent.getStringExtra("action");
        if ("simulate_notify".equals(action)) {
            String locator = intent.getStringExtra("locator");
            PendingResult pending = goAsync();
            DevGhostPush.simulateNotifyAsync(context, locator, posted -> {
                AppLog.i(TAG, "simulate_notify posted=" + posted);
                pending.finish();
            });
        } else if ("dump_state".equals(action)) {
            String state = GhostPushBridge.stateJson();
            String tap = GhostPushBridge.peekTapJson();
            String expected = intent.getStringExtra("expected_locator");
            boolean tapMatches = false;
            if (tap != null && expected != null && !expected.isEmpty()) {
                try {
                    tapMatches = expected.equals(new JSONObject(tap).optString("id", ""));
                } catch (Exception ignored) {
                }
            }
            AppLog.i(TAG, "dump_state state=" + state + " peek_present=" + (tap != null) + " peek_matches=" + tapMatches);
        } else if ("trigger_poll".equals(action)) {
            PendingResult pending = goAsync();
            Context app = context.getApplicationContext();
            Thread thread = new Thread(() -> {
                try {
                    boolean reschedule = DevGhostPush.runPollNowSync(app);
                    AppLog.i(TAG, "trigger_poll completed reschedule=" + reschedule);
                } catch (Throwable t) {
                    AppLog.i(TAG, "trigger_poll failed: " + t.getClass().getSimpleName());
                } finally {
                    pending.finish();
                }
            }, "bpp-dev-ghost-poll");
            thread.setDaemon(true);
            thread.start();
        }
    }
}
