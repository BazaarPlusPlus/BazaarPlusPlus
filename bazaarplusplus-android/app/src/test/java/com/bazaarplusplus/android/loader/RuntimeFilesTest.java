package com.bazaarplusplus.android.loader;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertThrows;
import static org.junit.Assert.assertTrue;

import com.bazaarplusplus.android.TestCarried;
import com.bazaarplusplus.android.TestZips;
import com.bazaarplusplus.android.io.AtomicFiles;

import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;
import org.tukaani.xz.LZMA2Options;
import org.tukaani.xz.XZOutputStream;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.nio.file.Files;
import java.util.Arrays;
import java.util.Base64;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

public class RuntimeFilesTest {
    @Rule public TemporaryFolder tmp = new TemporaryFolder();
    private static final String ROOT = "assets/LemonLoader/";
    private static final String A = "a".repeat(64);
    private static final String B = "b".repeat(64);

    // A stored zip that Python wrote and `xz -6 -T1` packed, as release/android/android-app.ts does.
    private static final byte[] XZ_COMMAND_OUTPUT = Base64.getDecoder().decode(
            "/Td6WFoAAATm1rRGAgAhARYAAAB0L+Wj4AIEAMJdACgSvGAol9Vo4iUjwHLAcWpIjo5uYk+auOyyp0wiK++djwpF9O1v5j/f"
            + "x/T5msT0aK2E9eX2mWgCsdQscwFLg7ljYpnUgcASopP6bE5u9vIHnkNsEnQrB5B85oJtB3L4iTaiNZ5JIY5AiAgatvs/WnTN"
            + "mmE+XI/TpzRAqAPBv5qpxiU0Ji7stBQIcoK8EKs2ks3axi61UMqi9c7qQOFejO41y7zSd9R0wIW2BTsr+TAAriRgxaRmkxZ3"
            + "NTjUU9bzB2IAAAAAlKIsMSnOmMEAAd4BhQQAAOdujwuxxGf7AgAAAAAEWVo=");

    private File runtime(String hash, Map<String, String> entries) throws IOException {
        byte[] zip = Files.readAllBytes(TestZips.write(tmp.newFile(), entries).toPath());
        ByteArrayOutputStream archive = new ByteArrayOutputStream();
        try (XZOutputStream xz = new XZOutputStream(archive, new LZMA2Options())) {
            xz.write(zip);
        }
        return runtime(hash, archive.toByteArray());
    }

    private File runtime(String hash, byte[] archive) throws IOException {
        return RuntimeFiles.runtimeDir(tmp.getRoot(), hash, () -> new ByteArrayInputStream(archive));
    }

    @Test
    public void publishesOnlyCompleteTreesAndReusesThemWithoutOpeningTheAsset() throws IOException {
        File old = tmp.newFolder("loader", A);
        File partial = tmp.newFolder("loader", B + ".tmp");
        AtomicFiles.writeUtf8(new File(partial, "partial"), "unfinished");
        File legacy = tmp.newFile("123-lemon-runtime.zip");
        File unrelated = tmp.newFile("123-other.zip");
        File tree = runtime(B, Map.of(ROOT + "payload.json", "{}", ROOT + "runtime/loader/net6/a.dll", "dll"));
        assertEquals(new File(tmp.getRoot(), "loader/" + B), tree);
        assertEquals("dll", AtomicFiles.readUtf8(new File(tree, "runtime/loader/net6/a.dll")));
        assertFalse(new File(tree, "partial").exists());
        assertFalse(partial.exists());
        assertFalse(old.exists());
        assertFalse(legacy.exists());
        assertTrue(unrelated.exists());
        assertEquals(tree, RuntimeFiles.runtimeDir(tmp.getRoot(), B, () -> { throw new AssertionError("cache miss"); }));
    }

    @Test
    public void aFailedUpgradeLeavesThePreviousRuntimeAndNoPartialPublication() throws IOException {
        File old = runtime(A, Map.of(ROOT + "payload.json", "old"));
        for (String bad : List.of("outside", ROOT + "../escape", ROOT + "a/../../escape",
                ROOT + "/absolute", ROOT + "a\\b", ROOT + "a//b", ROOT + "./file")) {
            Map<String, String> entries = new LinkedHashMap<>();
            entries.put(ROOT + "payload.json", "new");
            entries.put(bad, "bad");
            assertThrows(IOException.class, () -> runtime(B, entries));
            assertEquals(List.of(A), List.of(old.getParentFile().list()));
            assertEquals("old", AtomicFiles.readUtf8(new File(old, "payload.json")));
        }
        assertThrows(IOException.class, () -> runtime(B, Map.of(ROOT + "other", "data")));
        assertThrows(IOException.class, () -> runtime("../escape", Map.of(ROOT + "payload.json", "{}")));
        assertFalse(new File(tmp.getRoot(), "loader/" + B).exists());
        assertTrue(runtime(B, Map.of(ROOT + "payload.json", "retry")).isDirectory());
        assertFalse(old.exists());
    }

    @Test
    public void unpacksWhatTheXzCommandWrote() throws IOException {
        File tree = runtime(A, XZ_COMMAND_OUTPUT);
        assertEquals("{\"golden\":1}", AtomicFiles.readUtf8(new File(tree, "payload.json")));
        assertEquals("loader bytes", AtomicFiles.readUtf8(new File(tree, "runtime/loader/net6/a.dll")));
        assertEquals("updater", AtomicFiles.readUtf8(new File(tree, "deployment/Plugins/u.dll")));
    }

    @Test
    public void anyTruncatedOrDamagedArchiveLeavesThePreviousRuntime() throws IOException {
        File old = runtime(A, Map.of(ROOT + "payload.json", "old"));
        for (int i = 0; i < XZ_COMMAND_OUTPUT.length; i++) {
            byte[] truncated = Arrays.copyOf(XZ_COMMAND_OUTPUT, i);
            assertThrows("cut at " + i, IOException.class, () -> runtime(B, truncated));
            byte[] damaged = XZ_COMMAND_OUTPUT.clone();
            damaged[i] ^= 0x10;
            assertThrows("damaged at " + i, IOException.class, () -> runtime(B, damaged));
            assertEquals(List.of(A), List.of(old.getParentFile().list()));
        }
        assertEquals("old", AtomicFiles.readUtf8(new File(old, "payload.json")));
        assertTrue(runtime(B, XZ_COMMAND_OUTPUT).isDirectory());
        assertFalse(old.exists());
    }

    @Test
    public void interopSwapsIndependentlyAndRejectsStrayOrNestedEntries() throws IOException {
        File root = tmp.getRoot();
        File runtime = runtime(A, Map.of(ROOT + "payload.json", "{}"));
        String prefix = ROOT + "runtime/interop/";
        String entry = prefix + "Assembly-CSharp.dll";
        File zip = TestZips.write(tmp.newFile(), Map.of(entry, "publisher", prefix + "Il2Cppmscorlib.dll", "library"));
        File first = RuntimeFiles.interopDir(root, zip, A);
        assertEquals(new File(root, "interop-trees/" + A), first);
        assertEquals("publisher", AtomicFiles.readUtf8(new File(first, "Assembly-CSharp.dll")));
        assertEquals("library", AtomicFiles.readUtf8(new File(first, "Il2Cppmscorlib.dll")));
        Files.delete(zip.toPath());
        assertEquals(first, RuntimeFiles.interopDir(root, zip, A));
        for (String bad : List.of(ROOT + "payload.json", prefix, entry + "/nested", prefix + "../other")) {
            TestZips.write(zip, Map.of(entry, "ok", bad, "bad"));
            assertThrows(IOException.class, () -> RuntimeFiles.interopDir(root, zip, B));
            assertEquals(List.of(A), List.of(first.getParentFile().list()));
        }
        TestZips.write(zip, Map.of());
        assertThrows(IOException.class, () -> RuntimeFiles.interopDir(root, zip, B));
        TestZips.write(zip, Map.of(entry, "play"));
        File second = RuntimeFiles.interopDir(root, zip, B);
        assertEquals("play", AtomicFiles.readUtf8(new File(second, "Assembly-CSharp.dll")));
        assertFalse(first.exists());
        assertTrue(runtime.isDirectory());
    }

    @Test
    public void carriedInteropFollowsTheRulesOfADownloadedOne() throws IOException {
        File root = tmp.getRoot();
        String prefix = ROOT + "runtime/interop/";
        byte[] publisher = zip(Map.of(prefix + "Assembly-CSharp.dll", "publisher", prefix + "Il2Cppmscorlib.dll", "library"));
        byte[] play = zip(Map.of(prefix + "Assembly-CSharp.dll", "play", prefix + "Il2Cppmscorlib.dll", "library"));
        assertFalse(RuntimeFiles.hasInterop(root, A));
        File first = RuntimeFiles.interopDir(root, TestCarried.pack(publisher, play), A, read -> {});
        assertTrue(RuntimeFiles.hasInterop(root, A));
        assertEquals(new File(root, "interop-trees/" + A), first);
        assertEquals(java.util.Set.of("Assembly-CSharp.dll", "Il2Cppmscorlib.dll"), java.util.Set.of(first.list()));
        assertEquals("publisher", AtomicFiles.readUtf8(new File(first, "Assembly-CSharp.dll")));
        for (String bad : List.of(ROOT + "payload.json", prefix + "nested/x.dll", prefix + "../other")) {
            byte[] stray = zip(Map.of(prefix + "Assembly-CSharp.dll", "ok", bad, "bad"));
            assertThrows(IOException.class, () -> RuntimeFiles.interopDir(root, TestCarried.pack(stray), B, read -> {}));
            assertEquals(List.of(A), List.of(first.getParentFile().list()));
        }
        File second = RuntimeFiles.interopDir(root, TestCarried.pack(play, publisher), B, read -> {});
        assertEquals("play", AtomicFiles.readUtf8(new File(second, "Assembly-CSharp.dll")));
        assertFalse(first.exists());
    }

    private byte[] zip(Map<String, String> entries) throws IOException {
        return Files.readAllBytes(TestZips.write(tmp.newFile(), entries).toPath());
    }
}
