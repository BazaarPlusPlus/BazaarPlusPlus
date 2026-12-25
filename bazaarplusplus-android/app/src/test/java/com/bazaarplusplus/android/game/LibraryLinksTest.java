package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertThrows;
import static org.junit.Assert.assertTrue;

import com.bazaarplusplus.android.TestZips;

import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.io.File;
import java.io.IOException;
import java.util.List;
import java.util.Map;

public class LibraryLinksTest {
    @Rule public TemporaryFolder tmp = new TemporaryFolder();

    @Test
    public void theAppsLibrariesReplaceTheGamesAndUnextractedOnesGetNoLink() throws IOException {
        File gameLibs = tmp.newFolder("game-lib");
        new File(gameLibs, "libunity.so").createNewFile();
        new File(gameLibs, "libmain.so").createNewFile();
        File appLibs = tmp.newFolder("app-lib");
        Map<String, File> plan = LibraryLinks.plan(List.of("libunity.so", "libmain.so", "libil2cpp.so"), gameLibs,
                List.of("libmain.so", "libe_sqlite3.so"), appLibs);
        assertEquals(Map.of(
                "libunity.so", new File(gameLibs, "libunity.so"),
                "libmain.so", new File(appLibs, "libmain.so"),
                "libe_sqlite3.so", new File(appLibs, "libe_sqlite3.so")), plan);
    }

    @Test
    public void listsOnlyTopLevelArm64LibrariesOfEveryApk() throws IOException {
        String base = TestZips.write(tmp.newFile("base.apk"), Map.of(
                "lib/arm64-v8a/libunity.so", "", "lib/armeabi-v7a/libunity.so", "", "assets/x.so", "")).getPath();
        String split = TestZips.write(tmp.newFile("split.apk"), Map.of(
                "lib/arm64-v8a/libil2cpp.so", "", "lib/arm64-v8a/sub/libnested.so", "")).getPath();
        assertEquals(List.of("libunity.so", "libil2cpp.so"), LibraryLinks.scan(List.of(base, split)).libraries);
    }

    @Test
    public void cacheUsesBothUpdateTimeAndOrderedApkPaths() throws IOException {
        File cache = tmp.newFile("contents.json");
        File apk = TestZips.write(tmp.newFile("a.apk"), Map.of("lib/arm64-v8a/a.so", "", "assets/LemonLoader/x", ""));
        List<String> paths = List.of(apk.getPath());
        assertEquals(List.of("a.so"), LibraryLinks.contents(cache, 1, paths).libraries);
        TestZips.write(apk, Map.of("lib/arm64-v8a/b.so", "", "assets/LemonLoader/y", ""));
        assertEquals(List.of("a.so"), LibraryLinks.contents(cache, 1, paths).libraries);
        assertEquals(List.of("b.so"), LibraryLinks.contents(cache, 2, paths).libraries);
        String other = TestZips.write(tmp.newFile("c.apk"), Map.of("lib/arm64-v8a/c.so", "")).getPath();
        assertEquals(List.of("c.so"), LibraryLinks.contents(cache, 2, List.of(other)).libraries);
    }

    @Test
    public void changedSplitSizeInvalidatesCacheEvenWithSamePathsAndUpdateTime() throws IOException {
        File cache = tmp.newFile("contents.json");
        File base = TestZips.write(tmp.newFile("base.apk"), Map.of("assets/base", ""));
        File split = TestZips.write(tmp.newFile("split.apk"), Map.of("lib/arm64-v8a/a.so", ""));
        List<String> paths = List.of(base.getPath(), split.getPath());
        assertEquals(List.of("a.so"), LibraryLinks.contents(cache, 1, paths).libraries);
        TestZips.write(split, Map.of("lib/arm64-v8a/changed.so", "", "assets/LemonLoader/x", ""));
        LibraryLinks.ApkContents changed = LibraryLinks.contents(cache, 1, paths);
        assertEquals(List.of("changed.so"), changed.libraries);
        assertTrue(changed.injectedLoader);
        java.nio.file.Files.write(split.toPath(), new byte[0]);
        assertThrows(IOException.class, () -> LibraryLinks.contents(cache, 1, paths));
        java.nio.file.Files.delete(split.toPath());
        assertThrows(IOException.class, () -> LibraryLinks.contents(cache, 1, paths));
    }

    @Test
    public void theSearchPathEndsWithEachApksLibraryDirectory() {
        assertEquals(String.join(File.pathSeparator,
                        new File("/l").getAbsolutePath(), new File("/app").getAbsolutePath(), new File("/game").getAbsolutePath(),
                        "/a/base.apk!/lib/arm64-v8a", "/a/split.apk!/lib/arm64-v8a"),
                LibraryLinks.librarySearchPath(new File("/l"), new File("/app"), new File("/game"),
                        List.of("/a/base.apk", "/a/split.apk")));
    }
}
