package com.bazaarplusplus.android;

import android.app.Application;

import com.bazaarplusplus.android.diag.AppLog;
import com.bazaarplusplus.android.game.HapticsBridge;

public final class BppApplication extends Application {
    public static final String TAG = "BppApp";

    @Override
    public void onCreate() {
        super.onCreate();
        AppLog.init(this);
        HapticsBridge.install(this);
        AppLog.i(TAG, "process " + android.os.Process.myPid() + " started, version " + BuildConfigFacts.versionName(this));
    }
}
