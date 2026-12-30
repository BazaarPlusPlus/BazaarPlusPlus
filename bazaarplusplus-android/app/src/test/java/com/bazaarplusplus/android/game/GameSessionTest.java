package com.bazaarplusplus.android.game;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertThrows;
import static org.junit.Assert.assertTrue;

import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.io.File;
import java.io.IOException;
import java.util.HashMap;
import java.util.Map;

public class GameSessionTest {
    @Rule public TemporaryFolder tmp = new TemporaryFolder();

    @Test
    public void configuresBothDirectoriesOnlyAfterCheckingThePayload() throws Exception {
        File runtime = tmp.newFolder("loader", "a".repeat(64));
        File interop = tmp.newFolder("interop-trees", "b".repeat(64));
        GameSession.Inputs inputs = new GameSession.Inputs(tmp.newFile("bridge.dex"), runtime, interop);
        Map<String, String> values = new HashMap<>();
        Map<String, Boolean> overwrites = new HashMap<>();
        GameSession.Environment env = (key, value, overwrite) -> {
            values.put(key, value);
            overwrites.put(key, overwrite);
        };
        assertThrows(IOException.class, () -> GameSession.configureLoader(inputs, env));
        assertTrue(values.isEmpty());
        assertTrue(new File(runtime, "payload.json").createNewFile());
        GameSession.configureLoader(inputs, env);
        assertEquals(Map.of(
                "LEMONLOADER_RUNTIME_DIR", runtime.getAbsolutePath(),
                "LEMONLOADER_INTEROP_DIR", interop.getAbsolutePath(),
                "DOTNET_GCConserveMemory", "9",
                "DOTNET_TieredCompilation", "0"), values);
        assertEquals(Map.of(
                "LEMONLOADER_RUNTIME_DIR", true,
                "LEMONLOADER_INTEROP_DIR", true,
                "DOTNET_GCConserveMemory", false,
                "DOTNET_TieredCompilation", false), overwrites);
    }

    @Test
    public void preservesExistingDotnetOverridesIncludingEmptyAcrossRepeatedCalls() throws Exception {
        File runtimeA = tmp.newFolder("loader", "a".repeat(64));
        File runtimeB = tmp.newFolder("loader", "c".repeat(64));
        File interopA = tmp.newFolder("interop-trees", "b".repeat(64));
        File interopB = tmp.newFolder("interop-trees", "d".repeat(64));
        assertTrue(new File(runtimeA, "payload.json").createNewFile());
        assertTrue(new File(runtimeB, "payload.json").createNewFile());

        Map<String, String> envMap = new HashMap<>();
        envMap.put("DOTNET_GCConserveMemory", "");
        envMap.put("DOTNET_TieredCompilation", "1");
        GameSession.Environment env = (key, value, overwrite) -> {
            if (overwrite || !envMap.containsKey(key)) envMap.put(key, value);
        };

        GameSession.configureLoader(new GameSession.Inputs(tmp.newFile("bridgeA.dex"), runtimeA, interopA), env);
        GameSession.configureLoader(new GameSession.Inputs(tmp.newFile("bridgeB.dex"), runtimeB, interopB), env);

        assertEquals(Map.of(
                "LEMONLOADER_RUNTIME_DIR", runtimeB.getAbsolutePath(),
                "LEMONLOADER_INTEROP_DIR", interopB.getAbsolutePath(),
                "DOTNET_GCConserveMemory", "",
                "DOTNET_TieredCompilation", "1"), envMap);
    }

    @Test
    public void retryAfterEnvironmentWriteFailureCompletesConfiguration() throws Exception {
        File runtime = tmp.newFolder("loader", "e".repeat(64));
        File interop = tmp.newFolder("interop-trees", "f".repeat(64));
        assertTrue(new File(runtime, "payload.json").createNewFile());
        GameSession.Inputs inputs = new GameSession.Inputs(tmp.newFile("bridgeRetry.dex"), runtime, interop);

        Map<String, String> envMap = new HashMap<>();
        int[] calls = { 0 };
        GameSession.Environment env = (key, value, overwrite) -> {
            if (++calls[0] == 4) {
                throw new android.system.ErrnoException("setenv", 12);
            }
            if (overwrite || !envMap.containsKey(key)) envMap.put(key, value);
        };

        assertThrows(android.system.ErrnoException.class, () -> GameSession.configureLoader(inputs, env));
        assertEquals("9", envMap.get("DOTNET_GCConserveMemory"));
        assertTrue(!envMap.containsKey("DOTNET_TieredCompilation"));

        GameSession.configureLoader(inputs, env);
        assertEquals(Map.of(
                "LEMONLOADER_RUNTIME_DIR", runtime.getAbsolutePath(),
                "LEMONLOADER_INTEROP_DIR", interop.getAbsolutePath(),
                "DOTNET_GCConserveMemory", "9",
                "DOTNET_TieredCompilation", "0"), envMap);
    }
}
