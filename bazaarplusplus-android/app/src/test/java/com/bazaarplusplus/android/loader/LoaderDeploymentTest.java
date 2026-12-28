package com.bazaarplusplus.android.loader;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;

import java.io.File;
import java.io.IOException;
import java.nio.file.Files;
import java.util.List;

public class LoaderDeploymentTest {
    @Rule public TemporaryFolder tmp = new TemporaryFolder();

    static final String INTEROP_A = "a".repeat(64);
    static final String INTEROP_B = "b".repeat(64);

    @Test
    public void applyDeletesTheStaleMarkersKeepsTheModsAndRecordsTheLaunch() throws IOException {
        File melon = tmp.newFolder("MelonLoader");
        File state = new File(tmp.getRoot(), "loader-deployment.json");
        File deploymentState = new File(melon, ".lemonloader-deployment-state/Mods");
        assertTrue(deploymentState.mkdirs());
        Files.write(new File(deploymentState, "BazaarPlusPlus.Core.dll").toPath(), new byte[] {1});
        Files.write(new File(melon, ".lemonloader-interop-hash").toPath(), "apk-1".getBytes());
        assertTrue(new File(melon, "Plugins").mkdirs());
        Files.write(new File(melon, "Plugins/BazaarPlusPlus.Updater.dll").toPath(), new byte[] {2});
        assertTrue(new File(melon, "Mods").mkdirs());
        Files.write(new File(melon, "Mods/BazaarPlusPlus.Core.dll").toPath(), new byte[] {3});

        List<String> deleted = LoaderDeployment.apply(state, melon, new LoaderDeployment.Identity(6001000, INTEROP_A));
        assertEquals(List.of(".lemonloader-deployment-state", ".lemonloader-interop-hash",
                "Plugins/BazaarPlusPlus.Updater.dll"), deleted);
        assertFalse(new File(melon, ".lemonloader-deployment-state").exists());
        assertTrue("the Updater owns Mods/", new File(melon, "Mods/BazaarPlusPlus.Core.dll").isFile());

        Files.write(new File(melon, ".lemonloader-interop-hash").toPath(), "apk-1".getBytes());
        assertTrue(new File(melon, "MelonLoader/Il2CppAssemblies").mkdirs());
        Files.write(new File(melon, "MelonLoader/Il2CppAssemblies/Assembly-CSharp.dll").toPath(), new byte[] {4});
        assertEquals(List.of(), LoaderDeployment.apply(state, melon, new LoaderDeployment.Identity(6001000, INTEROP_A)));
        assertEquals(List.of(".lemonloader-interop-hash", "MelonLoader/Il2CppAssemblies"),
                LoaderDeployment.apply(state, melon, new LoaderDeployment.Identity(6001000, INTEROP_B)));
    }

    @Test
    public void aSwapUnlinksPrunedAssembliesAndOnlyAnAppUpdateResetsTheSeededUpdater() throws IOException {
        File melon = tmp.newFolder("MelonLoader");
        File state = new File(tmp.getRoot(), "state");
        LoaderDeployment.apply(state, melon, new LoaderDeployment.Identity(1, INTEROP_A));
        File pruned = new File(tmp.getRoot(), "interop-trees/" + INTEROP_A);
        File link = new File(melon, "MelonLoader/Il2CppAssemblies");
        assertTrue(link.getParentFile().mkdirs());
        Files.createSymbolicLink(link.toPath(), pruned.toPath());
        File updater = new File(melon, "Plugins/BazaarPlusPlus.Updater.dll");
        assertTrue(updater.getParentFile().mkdirs());
        Files.write(updater.toPath(), new byte[] {2});

        LoaderDeployment.apply(state, melon, new LoaderDeployment.Identity(1, INTEROP_B));
        assertFalse(Files.isSymbolicLink(link.toPath()));
        assertTrue(updater.isFile());
        LoaderDeployment.apply(state, melon, new LoaderDeployment.Identity(2, INTEROP_B));
        assertFalse(updater.exists());
    }

    @Test
    public void anUnreadableRecordCountsAsANewAppBuild() throws IOException {
        File state = tmp.newFile("loader-deployment.json");
        Files.write(state.toPath(), "{not json".getBytes());
        File melon = tmp.newFolder("MelonLoader");
        File marker = new File(melon, ".lemonloader-deployment-state");
        assertTrue(marker.createNewFile());
        LoaderDeployment.apply(state, melon, new LoaderDeployment.Identity(1, INTEROP_A));
        assertFalse(marker.exists());
    }
}
