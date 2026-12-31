package com.bazaarplusplus.android.release;

import static org.junit.Assert.assertArrayEquals;
import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertThrows;
import static org.junit.Assert.assertTrue;

import com.bazaarplusplus.android.TestCarried;
import com.bazaarplusplus.android.io.Sha256;

import org.junit.Test;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;

public class CarriedPackageTest {
    // release/android/android-app.test.ts holds the packages this fixture was staged from.
    private static final File FIXTURE = new File("../../release/fixtures/android-carried-packages");
    private static final String PUBLISHER = "a".repeat(64);

    private static byte[] utf8(String text) {
        return text.getBytes(StandardCharsets.UTF_8);
    }

    private static String entry(String path, String content) {
        return path + "/" + Sha256.of(utf8(content));
    }

    private static CarriedPackage of(byte[] archive, String... entries) {
        return new CarriedPackage(() -> new ByteArrayInputStream(archive), archive.length, List.of(entries));
    }

    private static Map<String, String> unpack(CarriedPackage carried) throws IOException {
        Map<String, String> files = new TreeMap<>();
        carried.unpack((path, in) -> files.put(path, new String(in.readAllBytes(), StandardCharsets.UTF_8)), read -> {});
        return files;
    }

    @Test
    public void readsWhatTheReleaseStages() throws Exception {
        String index = new String(Files.readAllBytes(new File(FIXTURE, "packages.json").toPath()), StandardCharsets.UTF_8);
        String prefix = "assets/LemonLoader/runtime/interop/";
        Map<String, Map<String, String>> packages = new TreeMap<>();
        for (String archive : List.of("interop.zip.xz", "managed.zip.xz")) {
            byte[] bytes = Files.readAllBytes(new File(FIXTURE, archive).toPath());
            for (String sha256 : digests(index, archive)) {
                CarriedRelease.Contents contents = CarriedRelease.contents(index, sha256);
                assertEquals(archive, contents.archive);
                Map<String, String> files = unpack(of(bytes, contents.entries.toArray(new String[0])));
                packages.put(files.values().toString(), files);
            }
        }
        assertEquals(Map.of(
                "[publisher proxies, shared corlib]", Map.of(prefix + "Assembly-CSharp.dll", "publisher proxies",
                        prefix + "Il2Cppmscorlib.dll", "shared corlib"),
                "[play proxies, shared corlib]", Map.of(prefix + "Assembly-CSharp.dll", "play proxies",
                        prefix + "Il2Cppmscorlib.dll", "shared corlib"),
                "[core, version 1]", Map.of("files/MelonLoader/Mods/Core.dll", "core", "manifest.txt", "version 1"),
                "[core, version 2]", Map.of("files/MelonLoader/Mods/Core.dll", "core", "manifest.txt", "version 2")),
                packages);
        assertNull(CarriedRelease.contents(index, PUBLISHER));
    }

    private static List<String> digests(String index, String archive) throws Exception {
        List<String> digests = new ArrayList<>();
        new org.json.JSONObject(index).getJSONObject("archives").getJSONObject(archive).keys().forEachRemaining(digests::add);
        assertEquals(2, digests.size());
        return digests;
    }

    @Test
    public void anUnknownIndexIsNotReadAsAnAppWithoutPackages() {
        for (String bad : List.of("{}", "[]", "{\"schemaVersion\":2,\"archives\":{}}", "{\"schemaVersion\":1}")) {
            assertThrows(bad, IOException.class, () -> CarriedRelease.contents(bad, PUBLISHER));
        }
    }

    @Test
    public void rejectsAFileWhoseContentIsNotTheOneNamed() throws Exception {
        String name = entry("a.dll", "expected");
        byte[] archive = TestCarried.archive(Map.of(name, utf8("another!")));
        IOException e = assertThrows(IOException.class, () -> unpack(of(archive, name)));
        assertTrue(e.getMessage(), e.getMessage().contains("a.dll"));
        // A sink that reads nothing must not hide the difference.
        assertThrows(IOException.class, () -> of(archive, name).unpack((path, in) -> {}, read -> {}));
        assertThrows(IOException.class, () -> of(archive, name).unpack((path, in) -> {
            while (in.read() >= 0) {}
        }, read -> {}));
    }

    @Test
    public void rejectsAnArchiveWithoutEveryFile() throws Exception {
        String held = entry("a.dll", "one");
        byte[] archive = TestCarried.archive(Map.of(held, utf8("one")));
        assertEquals(Map.of("a.dll", "one"), unpack(of(archive, held)));
        IOException e = assertThrows(IOException.class, () -> unpack(of(archive, held, entry("b.dll", "two"))));
        assertTrue(e.getMessage(), e.getMessage().contains("b.dll"));
        byte[] unnamed = TestCarried.archive(Map.of("a.dll", utf8("one")));
        assertThrows(IOException.class, () -> unpack(of(unnamed, "a.dll")));
    }

    @Test
    public void damageNeverYieldsOtherContent() throws Exception {
        String a = entry("a.dll", "first content");
        String b = entry("b.dll", "second content");
        byte[] archive = TestCarried.archive(new TreeMap<>(Map.of(a, utf8("first content"), b, utf8("second content"))));
        Map<String, String> expected = Map.of("a.dll", "first content", "b.dll", "second content");
        int rejected = 0;
        for (int i = 0; i < archive.length; i++) {
            byte[] damaged = archive.clone();
            damaged[i] ^= 0x10;
            for (byte[] bad : List.of(damaged, Arrays.copyOf(archive, i))) {
                try {
                    assertEquals(expected, unpack(of(bad, a, b)));
                } catch (IOException e) {
                    rejected++;
                }
            }
        }
        assertTrue("rejected " + rejected, rejected > archive.length);
    }

    @Test
    public void reportsTheArchiveBytesItReads() throws Exception {
        byte[] noise = new byte[300_000];
        new java.util.Random(7).nextBytes(noise);
        String name = "noise/" + Sha256.of(noise);
        byte[] archive = TestCarried.archive(Map.of(name, noise));
        List<Long> reads = new ArrayList<>();
        byte[][] content = new byte[1][];
        of(archive, name).unpack((path, in) -> content[0] = in.readAllBytes(), reads::add);
        assertArrayEquals(noise, content[0]);
        assertTrue("several steps: " + reads, reads.size() >= 4);
        for (int i = 1; i < reads.size(); i++) assertTrue(reads.toString(), reads.get(i) > reads.get(i - 1));
        assertTrue(reads.toString(), reads.get(0) < archive.length / 2);
        assertEquals(archive.length, (long) reads.get(reads.size() - 1));
    }
}
