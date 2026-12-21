package com.bazaarplusplus.android.game;

import android.app.Application;
import android.content.ComponentCallbacks;
import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.content.res.AssetManager;
import android.content.res.Resources;

import java.io.File;

/**
 * Application wrapper returned by {@link GameContext#getApplicationContext()} so Android SDKs
 * (such as Google Play Games Services v2) that cast {@code getApplicationContext()} to
 * {@link Application} and register activity lifecycle callbacks succeed inside the hosted game.
 */
final class GameApplication extends Application {
    private final Application hostApp;
    private final InstalledGame game;
    private final Resources resources;
    private final ClassLoader loader;
    private final ApplicationInfo info;

    GameApplication(Context base, InstalledGame game, Resources resources, ClassLoader loader, File libraryDir) {
        attachBaseContext(base);
        this.hostApp = base instanceof Application ? (Application) base : null;
        this.game = game;
        this.resources = resources;
        this.loader = loader;
        this.info = GameContext.buildApplicationInfo(base, game, libraryDir);
    }

    @Override public Resources getResources() { return resources; }
    @Override public AssetManager getAssets() { return resources.getAssets(); }
    @Override public ClassLoader getClassLoader() { return loader; }
    @Override public String getPackageName() { return InstalledGame.PACKAGE; }
    @Override public ApplicationInfo getApplicationInfo() { return info; }
    @Override public String getPackageCodePath() { return game.info.sourceDir; }
    @Override public String getPackageResourcePath() { return game.info.sourceDir; }

    @Override
    public File getExternalFilesDir(String type) {
        return GameContext.externalFilesDir(getBaseContext(), type);
    }

    @Override
    public File[] getExternalFilesDirs(String type) {
        return new File[] { getExternalFilesDir(type) };
    }

    @Override
    public Context getApplicationContext() {
        return this;
    }

    @Override
    public void registerActivityLifecycleCallbacks(ActivityLifecycleCallbacks callback) {
        if (hostApp != null) hostApp.registerActivityLifecycleCallbacks(callback);
        else super.registerActivityLifecycleCallbacks(callback);
    }

    @Override
    public void unregisterActivityLifecycleCallbacks(ActivityLifecycleCallbacks callback) {
        if (hostApp != null) hostApp.unregisterActivityLifecycleCallbacks(callback);
        else super.unregisterActivityLifecycleCallbacks(callback);
    }

    @Override
    public void registerComponentCallbacks(ComponentCallbacks callback) {
        if (hostApp != null) hostApp.registerComponentCallbacks(callback);
        else super.registerComponentCallbacks(callback);
    }

    @Override
    public void unregisterComponentCallbacks(ComponentCallbacks callback) {
        if (hostApp != null) hostApp.unregisterComponentCallbacks(callback);
        else super.unregisterComponentCallbacks(callback);
    }

    @Override
    public void registerOnProvideAssistDataListener(OnProvideAssistDataListener callback) {
        if (hostApp != null) hostApp.registerOnProvideAssistDataListener(callback);
        else super.registerOnProvideAssistDataListener(callback);
    }

    @Override
    public void unregisterOnProvideAssistDataListener(OnProvideAssistDataListener callback) {
        if (hostApp != null) hostApp.unregisterOnProvideAssistDataListener(callback);
        else super.unregisterOnProvideAssistDataListener(callback);
    }
}
