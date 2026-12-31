package com.bazaarplusplus.android.game;

import android.content.Context;

import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.Consumer;

/**
 * Debug-only Ghost Battle notification simulation hooks (absent from release builds).
 */
public final class DevGhostPush {
    private DevGhostPush() {}

    public static void simulateNotifyAsync(Context context, String locator, Consumer<Boolean> callback) {
        if (context == null || !GhostPollEngine.isValidLocator(locator)) {
            if (callback != null) callback.accept(false);
            return;
        }
        GhostPushBridge.postDebugNotificationAsync(locator, callback);
    }

    public static boolean runPollNowSync(Context context) {
        if (context == null) return false;
        GhostPollEngine.UrlConnectionTransport transport = new GhostPollEngine.UrlConnectionTransport();
        return GhostPushBridge.runScheduledPoll(
                context.getApplicationContext(), transport, new AtomicBoolean(false));
    }
}
