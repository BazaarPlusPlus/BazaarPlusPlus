package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertSame;
import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertTrue;

import android.app.Activity;
import android.app.Application;
import android.content.pm.ApplicationInfo;
import android.os.Bundle;

import org.junit.Test;

import java.io.File;
import java.util.List;
import java.util.Set;
import java.util.concurrent.atomic.AtomicReference;

public final class GameApplicationTest {
    @org.junit.Rule public org.junit.rules.TemporaryFolder tmp = new org.junit.rules.TemporaryFolder();

    @Test
    public void gameUsesHostIdentityAndPrivateStorageButLoadsGameCode() {
        ApplicationInfo host = new ApplicationInfo();
        host.uid = 123;
        host.dataDir = "/host/data";
        host.deviceProtectedDataDir = "/host/protected";
        Application base = new Application() {
            @Override public ApplicationInfo getApplicationInfo() { return host; }
            @Override public File getNoBackupFilesDir() { return tmp.getRoot(); }
        };
        ApplicationInfo original = new ApplicationInfo();
        original.sourceDir = "/game/base.apk";
        original.dataDir = "/game/data";
        InstalledGame game = new InstalledGame("1", 1L, 0L, original, List.of(), Set.of());
        File libs = new File(tmp.getRoot(), "libs");
        GameApplication app = new GameApplication(base, game, null, getClass().getClassLoader(), libs);
        ApplicationInfo info = app.getApplicationInfo();
        assertEquals(123, info.uid);
        assertEquals(host.dataDir, info.dataDir);
        assertEquals(host.deviceProtectedDataDir, info.deviceProtectedDataDir);
        assertEquals(libs.getAbsolutePath(), info.nativeLibraryDir);
        assertEquals(original.sourceDir, app.getPackageCodePath());
        assertEquals(original.sourceDir, info.sourceDir);
        assertEquals("/game/data", original.dataDir);
        File root = new File(tmp.getRoot(), "game-external");
        assertEquals(root, GameContext.externalFilesDir(base, null));
        assertEquals(new File(root, "saves"), GameContext.externalFilesDir(base, "saves"));
        assertTrue(new File(root, "saves").isDirectory());
    }

    @Test
    public void gameContextApplicationContextIsAnApplicationThatForwardsLifecycleCallbacks() {
        AtomicReference<Application.ActivityLifecycleCallbacks> registered = new AtomicReference<>();
        AtomicReference<Application.ActivityLifecycleCallbacks> unregistered = new AtomicReference<>();
        Application hostApp = new Application() {
            @Override
            public ApplicationInfo getApplicationInfo() {
                return new ApplicationInfo();
            }

            @Override
            public void registerActivityLifecycleCallbacks(ActivityLifecycleCallbacks callback) {
                registered.set(callback);
            }

            @Override
            public void unregisterActivityLifecycleCallbacks(ActivityLifecycleCallbacks callback) {
                unregistered.set(callback);
            }
        };

        ApplicationInfo gameInfo = new ApplicationInfo();
        InstalledGame installed = new InstalledGame("1.0.14", 13626L, 0L, gameInfo, List.of(), Set.of());
        File libDir = new File("/tmp/bpp-test-libs");
        ClassLoader loader = GameApplicationTest.class.getClassLoader();

        GameApplication wrappedApp = new GameApplication(hostApp, installed, null, loader, libDir);
        GameContext activityContext = new GameContext(hostApp, installed, null, loader, libDir);
        activityContext.setApplicationContext(wrappedApp);

        assertTrue(activityContext.getApplicationContext() instanceof Application);
        assertSame(wrappedApp, activityContext.getApplicationContext());
        assertSame(wrappedApp, wrappedApp.getApplicationContext());

        Application.ActivityLifecycleCallbacks callback = new Application.ActivityLifecycleCallbacks() {
            @Override public void onActivityCreated(Activity a, Bundle b) {}
            @Override public void onActivityStarted(Activity a) {}
            @Override public void onActivityResumed(Activity a) {}
            @Override public void onActivityPaused(Activity a) {}
            @Override public void onActivityStopped(Activity a) {}
            @Override public void onActivitySaveInstanceState(Activity a, Bundle b) {}
            @Override public void onActivityDestroyed(Activity a) {}
        };
        ((Application) activityContext.getApplicationContext()).registerActivityLifecycleCallbacks(callback);
        ((Application) activityContext.getApplicationContext()).unregisterActivityLifecycleCallbacks(callback);

        assertSame(callback, registered.get());
        assertSame(callback, unregistered.get());
    }
}
