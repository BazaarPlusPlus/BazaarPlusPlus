package com.bazaarplusplus.android.game;

import com.bazaarplusplus.android.io.AtomicFiles;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.File;
import java.io.IOException;
import java.util.ArrayList;
import java.util.Enumeration;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

// Unity loads libmain.so by absolute path from nativeLibraryDir, so it needs the links directory.
// The APK search paths handle libraries that Android did not extract.
public final class LibraryLinks {
    static final String ABI_DIR = "lib/arm64-v8a/";

    private LibraryLinks() {}

    public static Map<String, File> plan(List<String> gameLibraries, File gameLibraryDir, List<String> appLibraries,
            File appLibraryDir) {
        TreeMap<String, File> targets = new TreeMap<>();
        for (String name : gameLibraries) {
            File target = new File(gameLibraryDir, name);
            if (target.isFile()) targets.put(name, target);
        }
        for (String name : appLibraries) targets.put(name, new File(appLibraryDir, name));
        return targets;
    }

    public static final class ApkContents {
        public final List<String> libraries;
        public final boolean injectedLoader;

        ApkContents(List<String> libraries, boolean injectedLoader) {
            this.libraries = libraries;
            this.injectedLoader = injectedLoader;
        }
    }

    static ApkContents contents(File cache, long updated, List<String> apks) throws IOException {
        List<Long> sizes = new ArrayList<>(apks.size());
        for (String apk : apks) {
            long size = new File(apk).length();
            if (size <= 0) throw new IOException("Missing or empty APK: " + apk);
            sizes.add(size);
        }
        String text = AtomicFiles.readUtf8(cache);
        if (text != null) {
            try {
                JSONObject json = new JSONObject(text);
                if (json.getLong("lastUpdateTime") == updated && strings(json.getJSONArray("apks")).equals(apks)
                        && matchesSizes(json.getJSONArray("sizes"), sizes)) {
                    List<String> names = strings(json.getJSONArray("libraries"));
                    if (names.stream().allMatch(LibraryLinks::isLibrary))
                        return new ApkContents(names, json.getBoolean("injectedLoader"));
                }
            } catch (JSONException | RuntimeException ignored) {
                // Rebuild from the installed APKs.
            }
        }
        ApkContents result = scan(apks);
        try {
            AtomicFiles.writeUtf8(cache, new JSONObject().put("lastUpdateTime", updated)
                    .put("apks", new JSONArray(apks)).put("sizes", new JSONArray(sizes))
                    .put("libraries", new JSONArray(result.libraries))
                    .put("injectedLoader", result.injectedLoader).toString());
        } catch (JSONException | IOException ignored) {
            // The APK scan remains authoritative if the cache cannot be written.
        }
        return result;
    }

    private static boolean matchesSizes(JSONArray cached, List<Long> sizes) throws JSONException {
        if (cached.length() != sizes.size()) return false;
        for (int i = 0; i < sizes.size(); i++) if (cached.getLong(i) != sizes.get(i)) return false;
        return true;
    }

    private static List<String> strings(JSONArray array) throws JSONException {
        List<String> values = new ArrayList<>();
        for (int i = 0; i < array.length(); i++) values.add(array.getString(i));
        return values;
    }

    private static boolean isLibrary(String name) {
        return name.endsWith(".so") && name.indexOf('/') < 0;
    }

    static ApkContents scan(List<String> apks) throws IOException {
        boolean injected = false;
        List<String> names = new ArrayList<>();
        for (String apk : apks) {
            try (ZipFile zip = new ZipFile(apk)) {
                Enumeration<? extends ZipEntry> entries = zip.entries();
                while (entries.hasMoreElements()) {
                    String name = entries.nextElement().getName();
                    if (name.startsWith(InstalledGame.INJECTED_LOADER_PREFIX)) injected = true;
                    if (name.startsWith(ABI_DIR) && isLibrary(name.substring(ABI_DIR.length()))) {
                        names.add(name.substring(ABI_DIR.length()));
                    }
                }
            }
        }
        return new ApkContents(names, injected);
    }

    public static String librarySearchPath(File links, File appLibraryDir, File gameLibraryDir, List<String> apks) {
        StringBuilder path = new StringBuilder(links.getAbsolutePath())
                .append(File.pathSeparator).append(appLibraryDir.getAbsolutePath())
                .append(File.pathSeparator).append(gameLibraryDir.getAbsolutePath());
        for (String apk : apks) path.append(File.pathSeparator).append(apk).append("!/").append(ABI_DIR, 0, ABI_DIR.length() - 1);
        return path.toString();
    }
}
