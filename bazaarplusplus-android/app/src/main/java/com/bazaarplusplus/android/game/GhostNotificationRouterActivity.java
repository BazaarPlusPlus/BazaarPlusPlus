package com.bazaarplusplus.android.game;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;

import com.bazaarplusplus.android.launch.LauncherActivity;

/**
 * Non-exported notification tap trampoline. Persists the verified one-time tap asynchronously on
 * the single-writer thread before routing to {@code GameActivity} (warm) or {@link LauncherActivity}
 * (cold), avoiding main-thread disk I/O and timeout rollback races.
 */
public final class GhostNotificationRouterActivity extends Activity {
    static final String EXTRA_TAP_ID = "com.bazaarplusplus.android.extra.GHOST_TAP_ID";
    private boolean handled;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        if (savedInstanceState != null) {
            finish();
            return;
        }
        Intent incoming = getIntent();
        String tapId = incoming == null ? null : incoming.getStringExtra(EXTRA_TAP_ID);
        boolean coldStart = !GameSession.isPrepared();
        GhostPushBridge.handleNotificationTapAsync(tapId, coldStart, committed -> {
            if (handled) return;
            handled = true;
            if (committed) {
                if (!coldStart) {
                    Intent warm = new Intent()
                            .setClassName(this, GameSession.GAME_ACTIVITY)
                            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP);
                    startActivity(warm);
                } else {
                    Intent cold = new Intent(this, LauncherActivity.class)
                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP);
                    startActivity(cold);
                }
            }
            finish();
        });
    }
}
