package com.bazaarplusplus.android.launch;

import static org.junit.Assert.assertEquals;

import com.bazaarplusplus.android.game.GameCodeHash;
import com.bazaarplusplus.android.release.PlatformManifest;
import com.bazaarplusplus.android.release.ReleaseOrigin;

import org.junit.Test;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.List;

public class LaunchCheckTest {
    @Test
    public void fallbackMatchesLaunchGateForBothSourcesAndDevelopmentInterop() throws Exception {
        File fixture = new File("../../release/fixtures/latest/android-aarch64.json");
        PlatformManifest manifest = PlatformManifest.decode(
                new String(Files.readAllBytes(fixture.toPath()), StandardCharsets.UTF_8), ReleaseOrigin.PUBLIC);
        List<LaunchGate.Adapted> adaptations = new ArrayList<>();
        for (PlatformManifest.Adaptation a : manifest.adaptations.values()) {
            adaptations.add(new LaunchGate.Adapted(a.source, a.signerSha256, a.game.versionCode, a.game.hash));
        }
        for (LaunchGate.Adapted a : adaptations) {
            GameCodeHash same = new GameCodeHash(a.hash.il2cppSha256, a.hash.metadataSha256);
            GameCodeHash updated = new GameCodeHash(a.hash.il2cppSha256, "0".repeat(64));
            assertMatchesGate(manifest, adaptations, same, null);
            assertMatchesGate(manifest, adaptations, updated, null);
            assertMatchesGate(manifest, adaptations, updated, new File("interop.zip"));
        }
    }

    private static void assertMatchesGate(PlatformManifest manifest, List<LaunchGate.Adapted> adaptations,
            GameCodeHash hash, File devInterop) {
        LaunchGate.Installed installed = LaunchGateTest.installed(1, hash);
        LaunchGate.Decision decision = LaunchGateTest.decide(installed, adaptations, devInterop != null);
        assertEquals(decision.bppLaunch(), LaunchCheck.admitsInstalled(manifest, hash, devInterop));
    }
}
