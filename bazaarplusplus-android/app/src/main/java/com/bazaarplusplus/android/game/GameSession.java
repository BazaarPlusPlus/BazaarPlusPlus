package com.bazaarplusplus.android.game;

import android.annotation.SuppressLint;
import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.content.res.Resources;
import android.util.Log;
import com.bazaarplusplus.android.DevOverrides;

import java.io.File;
import java.io.IOException;
import java.util.List;
import java.util.Map;

import dalvik.system.PathClassLoader;

public final class GameSession {
    public static final String TAG = "BppGame";
    public static final String GAME_ACTIVITY = "com.bazaarplusplus.android.game.GameActivity";

    public static final class Inputs {
        public final File bridgeDex;
        public final File runtimeDir;
        public final File interopDir;

        public Inputs(File bridgeDex, File runtimeDir, File interopDir) {
            this.bridgeDex = bridgeDex;
            this.runtimeDir = runtimeDir;
            this.interopDir = interopDir;
        }
    }

    interface Environment {
        void set(String name, String value, boolean overwrite) throws android.system.ErrnoException;
    }

    static void configureLoader(Inputs inputs, Environment env) throws IOException, android.system.ErrnoException {
        File payload = new File(inputs.runtimeDir, "payload.json");
        if (!payload.isFile()) throw new IOException("Missing LemonLoader payload: " + payload);
        env.set("LEMONLOADER_RUNTIME_DIR", inputs.runtimeDir.getAbsolutePath(), true);
        env.set("LEMONLOADER_INTEROP_DIR", inputs.interopDir.getAbsolutePath(), true);
    }

    // The prepared game outlives each Activity, so retain only the application Context.
    private static volatile boolean prepared;
    private static InstalledGame game;
    private static Resources gameResources;
    private static ClassLoader gameLoader;
    @SuppressLint("StaticFieldLeak")
    private static Context wrappedApp;
    private static File libraryDir;

    private GameSession() {}

    public static synchronized void prepare(Context context, InstalledGame installed, Inputs inputs) throws Exception {
        if (prepared) return;
        configureLoader(inputs, android.system.Os::setenv);
        Context app = context.getApplicationContext() != null ? context.getApplicationContext() : context;
        // CoreCLR must inherit the debug login mailbox when it starts.
        File login = DevOverrides.loginDirectory(app);
        if (login == null) android.system.Os.unsetenv("BPP_DEV_LOGIN_DIR");
        else android.system.Os.setenv("BPP_DEV_LOGIN_DIR", login.getAbsolutePath(), true);
        game = installed;
        ApplicationInfo info = game.info;
        Log.i(TAG, "game " + game.versionName + " (" + game.versionCode + ") apks=" + game.apks.size()
                + " nativeLibraryDir=" + info.nativeLibraryDir);

        StringBuilder dexPath = new StringBuilder(inputs.bridgeDex.getAbsolutePath());
        for (String apk : game.apks) dexPath.append(File.pathSeparator).append(apk);
        File appLibraryDir = new File(app.getApplicationInfo().nativeLibraryDir);
        File gameLibraryDir = new File(info.nativeLibraryDir);
        libraryDir = linkLibraries(app, appLibraryDir, gameLibraryDir);
        String libraryPath = LibraryLinks.librarySearchPath(libraryDir, appLibraryDir, gameLibraryDir, game.apks);
        gameLoader = new PathClassLoader(dexPath.toString(), libraryPath, GameSession.class.getClassLoader());
        Log.i(TAG, "game loader dex=" + dexPath + " lib=" + libraryPath);

        gameResources = app.createPackageContext(InstalledGame.PACKAGE, 0).getResources();
        wrappedApp = new GameApplication(app, game, gameResources, gameLoader, libraryDir);
        prepared = true;
    }

    public static boolean isPrepared() {
        return prepared;
    }

    public static ClassLoader loader() {
        if (!prepared) throw new IllegalStateException("The game is not prepared");
        return gameLoader;
    }

    /** The bridge dex calls this method by reflection, so it must stay public and static. */
    public static Context wrap(Context base) {
        if (!prepared) throw new IllegalStateException("The game is not prepared");
        GameContext wrapped = new GameContext(base, game, gameResources, gameLoader, libraryDir);
        wrapped.setApplicationContext(wrappedApp);
        return wrapped;
    }

    private static File linkLibraries(Context app, File appLibraryDir, File gameLibraryDir) throws Exception {
        File dir = new File(app.getNoBackupFilesDir(), "game-libs/" + game.versionCode + "-" + game.lastUpdateTime);
        String[] own = appLibraryDir.list();
        Map<String, File> targets = LibraryLinks.plan(game.contents(app.getNoBackupFilesDir()).libraries, gameLibraryDir,
                own == null ? List.of() : List.of(own), appLibraryDir);
        File parent = dir.getParentFile();
        File[] stale = parent == null ? null : parent.listFiles();
        if (stale != null) for (File old : stale) if (!old.equals(dir)) deleteTree(old);
        if (!dir.isDirectory() && !dir.mkdirs()) throw new IOException("Cannot create " + dir);
        for (Map.Entry<String, File> e : targets.entrySet()) {
            File link = new File(dir, e.getKey());
            link.delete();
            android.system.Os.symlink(e.getValue().getAbsolutePath(), link.getAbsolutePath());
        }
        Log.i(TAG, "linked " + targets.size() + " libraries into " + dir);
        return dir;
    }

    static void deleteTree(File file) {
        File[] children = file.listFiles();
        if (children != null && !isSymlink(file)) for (File child : children) deleteTree(child);
        file.delete();
    }

    private static boolean isSymlink(File file) {
        try {
            return java.nio.file.Files.isSymbolicLink(file.toPath());
        } catch (SecurityException e) {
            return false;
        }
    }
}
