package com.bazaarplusplus.android.game;

import android.content.Context;

/** The game class loader defines this bridge so its superclass resolves to the installed game's UnityPlayerActivity. */
public class GameActivity extends com.unity3d.player.UnityPlayerActivity {
    static final String SESSION = "com.bazaarplusplus.android.game.GameSession";
    static final String GHOST_PUSH = "com.bazaarplusplus.android.game.GhostPushBridge";

    @Override
    protected void attachBaseContext(Context base) {
        Context wrapped;
        try {
            wrapped = (Context) Class.forName(SESSION).getMethod("wrap", Context.class).invoke(null, base);
        } catch (ReflectiveOperationException e) {
            throw new IllegalStateException("Cannot reach " + SESSION, e);
        }
        super.attachBaseContext(wrapped);
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        try {
            Class.forName(GHOST_PUSH)
                    .getMethod("onRequestPermissionsResult", int.class, String[].class, int[].class)
                    .invoke(null, requestCode, permissions, grantResults);
        } catch (ReflectiveOperationException ignored) {
        }
    }
}
