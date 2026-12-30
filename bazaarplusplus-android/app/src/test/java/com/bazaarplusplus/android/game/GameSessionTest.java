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
}
