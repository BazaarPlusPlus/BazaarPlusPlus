package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertSame;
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
