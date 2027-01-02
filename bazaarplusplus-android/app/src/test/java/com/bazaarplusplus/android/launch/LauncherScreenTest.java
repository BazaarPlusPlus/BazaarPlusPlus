package com.bazaarplusplus.android.launch;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import com.bazaarplusplus.android.launch.LauncherScreen.Action;
import com.bazaarplusplus.android.launch.LauncherScreen.Note;
import com.bazaarplusplus.android.launch.LauncherScreen.Status;
import com.bazaarplusplus.android.launch.LaunchGate.Tier;

import org.junit.Test;

import java.util.ArrayList;
import java.util.EnumSet;
import java.util.List;
import java.util.Set;

public class LauncherScreenTest {
    static LaunchGate.Decision decision(LaunchGate.Installed installed, List<LaunchGate.Adapted> adaptations) {
        return decision(installed, adaptations, false);
    }

    static LaunchGate.Decision decision(LaunchGate.Installed installed, List<LaunchGate.Adapted> adaptations,
            boolean developmentInterop) {
        return LaunchGate.decide(new LaunchGate.Inputs(installed, adaptations, developmentInterop));
    }

    static LaunchGate.Installed installed(long versionCode, boolean adapted) {
        return LaunchGateTest.installed(versionCode, adapted ? LaunchGateTest.ADAPTED : LaunchGateTest.OTHER);
    }

    static LauncherScreen.Facts facts(LaunchGate.Decision decision) {
        return facts(decision, true, true);
    }

    static LauncherScreen.Facts facts(LaunchGate.Decision decision, boolean playInstalled, boolean playSource) {
        return new LauncherScreen.Facts(decision, "1.0.12825", "1.0.12825", false, false, false, null,
                playInstalled, playSource);
    }

    static final Action NONE = null;

    static final class Row {
        final boolean devInterop;
        final Tier tier;
        final Action[] primaries;

        Row(boolean devInterop, Tier tier, Action installedWithRuntime, Action installedNoRuntime,
                Action notInstalledWithRuntime, Action notInstalledNoRuntime) {
            this.devInterop = devInterop;
            this.tier = tier;
            this.primaries = new Action[] {
                installedWithRuntime, installedNoRuntime, notInstalledWithRuntime, notInstalledNoRuntime};
        }
    }

    /** The matrix intentionally includes combinations that LaunchCheck never produces. */
    static final Row[] PRIMARY = {
        new Row(false, Tier.NOT_INSTALLED,       Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY),
        new Row(false, Tier.ANDROID_RELEASE_APK, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY),
        new Row(false, Tier.OFFLINE_NO_CACHE,    Action.RETRY,             Action.RETRY,             Action.RETRY,             Action.RETRY),
        new Row(false, Tier.NORMAL,              Action.PLAY,              NONE,                     Action.PLAY,              NONE),
        new Row(false, Tier.NEWER_WAITING,       NONE,                     NONE,                     NONE,                     NONE),
        new Row(false, Tier.OLDER,               Action.UPDATE_FROM_PLAY,  Action.UPDATE_FROM_PLAY,  Action.UPDATE_FROM_PLAY,  Action.UPDATE_FROM_PLAY),
        new Row(true,  Tier.NOT_INSTALLED,       Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY),
        new Row(true,  Tier.ANDROID_RELEASE_APK, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY, Action.INSTALL_FROM_PLAY),
        new Row(true,  Tier.OFFLINE_NO_CACHE,    Action.PLAY,              NONE,                     Action.PLAY,              NONE),
        new Row(true,  Tier.NORMAL,              Action.PLAY,              NONE,                     Action.PLAY,              NONE),
        new Row(true,  Tier.NEWER_WAITING,       Action.PLAY,              NONE,                     Action.PLAY,              NONE),
        new Row(true,  Tier.OLDER,               Action.PLAY,              NONE,                     Action.PLAY,              NONE),
    };

    static LaunchGate.Decision decision(Tier tier, boolean devInterop) {
        LaunchGate.Decision decision;
        switch (tier) {
            case NOT_INSTALLED: decision = decision(null, LaunchGateTest.RELEASE, devInterop); break;
            case ANDROID_RELEASE_APK:
                decision = decision(new LaunchGate.Installed(12825, LaunchGateTest.ADAPTED,
                        Set.of(LaunchGateTest.PUBLISHER_SIGNER), true), LaunchGateTest.RELEASE, devInterop);
                break;
            case OFFLINE_NO_CACHE: decision = decision(installed(12825, true), null, devInterop); break;
            case NORMAL: decision = decision(installed(12825, true), LaunchGateTest.RELEASE, devInterop); break;
            case NEWER_WAITING: decision = decision(installed(12900, false), LaunchGateTest.RELEASE, devInterop); break;
            case OLDER: decision = decision(installed(12000, false), LaunchGateTest.RELEASE, devInterop); break;
            default: throw new AssertionError(tier);
        }
        assertEquals(tier, decision.tier);
        return decision;
    }

    static LauncherScreen.Facts facts(Tier tier, boolean devInterop, boolean gameInstalled, boolean runtimeMissing) {
        return new LauncherScreen.Facts(decision(tier, devInterop), gameInstalled ? "1.0.12825" : null, "1.0.12825",
                false, false, runtimeMissing, null, true, true);
    }

    @Test
    public void thePrimaryActionMatrix() {
        int cells = 0;
        List<String> wrong = new ArrayList<>();
        for (boolean devInterop : new boolean[] {false, true}) {
            EnumSet<Tier> covered = EnumSet.noneOf(Tier.class);
            for (Row row : PRIMARY) {
                if (row.devInterop != devInterop) continue;
                assertTrue(row.tier + " appears once", covered.add(row.tier));
                int column = 0;
                for (boolean gameInstalled : new boolean[] {true, false}) {
                    for (boolean runtimeMissing : new boolean[] {false, true}) {
                        LauncherScreen.Facts facts = facts(row.tier, devInterop, gameInstalled, runtimeMissing);
                        LauncherScreen screen = LauncherScreen.ready(facts);
                        if (gameInstalled && !runtimeMissing) {
                            assertEquals("devInterop=" + devInterop + " " + row.tier + " offers Play exactly when the gate allows it",
                                    facts.decision.bppLaunch(), screen.primary == Action.PLAY);
                        }
                        if (row.primaries[column] != screen.primary) {
                            wrong.add("devInterop=" + devInterop + " " + row.tier + " installed=" + gameInstalled
                                    + " runtimeMissing=" + runtimeMissing + ": expected " + row.primaries[column]
                                    + ", was " + screen.primary);
                        }
                        column++;
                        cells++;
                    }
                }
            }
            assertEquals("every tier has a row, devInterop=" + devInterop, EnumSet.allOf(Tier.class), covered);
        }
        assertEquals(2 * Tier.values().length * 2 * 2, cells);
        assertEquals(String.join("\n", wrong), List.of(), wrong);
    }

    @Test
    public void aDevelopmentInteropDoesNotPlayAnAndroidReleaseApk() {
        LauncherScreen.Facts facts = facts(Tier.ANDROID_RELEASE_APK, true, true, false);
        assertFalse(facts.decision.bppLaunch());
        LauncherScreen screen = LauncherScreen.ready(facts);
        assertEquals(Status.REPLACE, screen.status);
        assertEquals(Action.INSTALL_FROM_PLAY, screen.primary);
        assertEquals("the refused Development interop is not in use, so it has no note",
                List.of(Note.REPLACE_GAME), screen.notes);
        assertEquals("the official game cannot open, so the publisher is the source row",
                Action.DOWNLOAD_FROM_PUBLISHER, screen.source);

        LauncherScreen without = LauncherScreen.ready(facts(Tier.ANDROID_RELEASE_APK, false, true, false));
        assertEquals("the same screen as without a Development interop", without.status, screen.status);
        assertEquals(without.primary, screen.primary);
        assertEquals(without.notes, screen.notes);
        assertEquals(without.source, screen.source);
    }

    @Test
    public void aDevelopmentInteropPlaysOfflineAsTheGateAllows() {
        LauncherScreen.Facts facts = facts(Tier.OFFLINE_NO_CACHE, true, true, false);
        assertTrue(facts.decision.bppLaunch());
        LauncherScreen screen = LauncherScreen.ready(facts);
        assertEquals(Status.READY, screen.status);
        assertEquals(Action.PLAY, screen.primary);
        assertEquals("the release-unavailable note is gone", List.of(Note.DEV_INTEROP), screen.notes);
        assertEquals(Action.OPEN_OFFICIAL, screen.source);
    }

    @Test
    public void theAdaptedGamePlaysWithTheOfficialGameBesideIt() {
        LauncherScreen screen = LauncherScreen.ready(facts(decision(installed(12825, true), LaunchGateTest.RELEASE)));
        assertEquals(Status.READY, screen.status);
        assertEquals(Action.PLAY, screen.primary);
        assertEquals(Action.OPEN_OFFICIAL, screen.source);
        assertTrue(screen.notes.isEmpty());
        assertFalse(screen.busy);
    }

    @Test
    public void everyTierHasAStatusAndOneSourceRowAtMost() {
        List<LaunchGate.Decision> decisions = new ArrayList<>();
        for (boolean devInterop : new boolean[] {false, true}) {
            for (Tier tier : Tier.values()) decisions.add(decision(tier, devInterop));
        }
        EnumSet<Tier> covered = EnumSet.noneOf(Tier.class);
        for (LaunchGate.Decision decision : decisions) {
            covered.add(decision.tier);
            for (boolean play : new boolean[] {true, false}) {
                LauncherScreen screen = LauncherScreen.ready(facts(decision, play, play));
                assertTrue(decision + " has a status", screen.status != null);
                assertFalse(decision + " repeats its primary", screen.source != null && screen.source == screen.primary);
                assertEquals(decision + " offers the official game exactly when it can open",
                        decision.nativeLaunch(), screen.source == Action.OPEN_OFFICIAL);
                assertEquals(decision + " devInterop=" + decision.developmentInterop
                        + " offers Play exactly when the gate allows it", decision.bppLaunch(), screen.primary == Action.PLAY);
                if (!play) {
                    assertFalse(decision + " sends nobody to a missing Play Store",
                            screen.primary == Action.INSTALL_FROM_PLAY || screen.primary == Action.UPDATE_FROM_PLAY);
                }
            }
        }
        assertEquals(EnumSet.allOf(Tier.class), covered);
    }

    @Test
    public void aNewerGameWaitsWithOnlyTheOfficialGame() {
        LauncherScreen waiting = LauncherScreen.ready(facts(decision(installed(12900, false), LaunchGateTest.RELEASE)));
        assertEquals(Status.WAITING, waiting.status);
        assertNull(waiting.primary);
        assertEquals(Action.OPEN_OFFICIAL, waiting.source);
        assertEquals(List.of(Note.GAME_NOT_ADAPTED), waiting.notes);
    }

    @Test
    public void installsComeFromPlayWhenItIsThereAndFromThePublisherOtherwise() {
        LaunchGate.Decision missing = decision(null, LaunchGateTest.RELEASE);
        LauncherScreen withPlay = LauncherScreen.ready(facts(missing, true, false));
        assertEquals(Status.NOT_INSTALLED, withPlay.status);
        assertEquals(Action.INSTALL_FROM_PLAY, withPlay.primary);
        assertEquals(Action.DOWNLOAD_FROM_PUBLISHER, withPlay.source);

        LauncherScreen withoutPlay = LauncherScreen.ready(facts(missing, false, false));
        assertEquals(Action.DOWNLOAD_FROM_PUBLISHER, withoutPlay.primary);
        assertNull("the publisher is already the primary", withoutPlay.source);

        LaunchGate.Decision replace = decision(new LaunchGate.Installed(12825, LaunchGateTest.ADAPTED,
                Set.of(LaunchGateTest.PUBLISHER_SIGNER), true), LaunchGateTest.RELEASE);
        assertEquals(Action.INSTALL_FROM_PLAY, LauncherScreen.ready(facts(replace, true, false)).primary);
        assertEquals(Action.DOWNLOAD_FROM_PUBLISHER, LauncherScreen.ready(facts(replace, false, false)).primary);
    }

    @Test
    public void anUpdateGoesBackToTheGamesSource() {
        LaunchGate.Decision older = decision(LaunchGateTest.installed(13000, LaunchGateTest.OTHER,
                Set.of(LaunchGateTest.PLAY_SIGNER)), LaunchGateTest.RELEASE);
        LauncherScreen fromPlay = LauncherScreen.ready(facts(older, true, true));
        assertEquals(Status.GAME_UPDATE, fromPlay.status);
        assertEquals(Action.UPDATE_FROM_PLAY, fromPlay.primary);
        assertEquals(Action.OPEN_OFFICIAL, fromPlay.source);
        assertEquals(List.of(Note.UPDATE_GAME), fromPlay.notes);

        assertEquals("a publisher game updates from the publisher", Action.DOWNLOAD_FROM_PUBLISHER,
                LauncherScreen.ready(facts(older, true, false)).primary);
        assertEquals(Action.DOWNLOAD_FROM_PUBLISHER, LauncherScreen.ready(facts(older, false, true)).primary);
    }

    @Test
    public void aNewerAppWithADifferentRuntimeReplacesPlayExceptForDevelopmentInterop() {
        String own = "a".repeat(64);
        String other = "b".repeat(64);
        assertNull(LauncherScreen.appUpdate(own, 6020000, other, 6020000, "6.2.0", null));
        assertNull(LauncherScreen.appUpdate(own, 6030000, other, 6020000, "6.2.0", null));
        assertEquals("6.3.0", LauncherScreen.appUpdate(own, 6020000, other, 6030000, "6.3.0", null).version);
        assertNull("a release with the same runtime changes only the launcher",
                LauncherScreen.appUpdate(own, 6020000, own, 6030000, "6.3.0", null));
        assertNull(LauncherScreen.appUpdate(null, 1, other, 6030000, "6.3.0", null));

        LauncherScreen.AppUpdate update = LauncherScreen.appUpdate(own, 6020000, other, 6030000, "6.3.0", "https://x");
        LauncherScreen screen = LauncherScreen.ready(new LauncherScreen.Facts(decision(Tier.NORMAL, false),
                "1.0.12825", "1.0.12825", true, true, false, update, true, true));
        assertEquals(Status.APP_UPDATE, screen.status);
        assertEquals(Action.UPDATE_APP, screen.primary);
        assertEquals(Action.OPEN_OFFICIAL, screen.source);
        assertEquals(List.of(Note.UPDATE_APP, Note.FROM_CACHE), screen.notes);
        assertEquals("6.3.0", screen.appUpdate.version);

        LauncherScreen development = LauncherScreen.ready(new LauncherScreen.Facts(decision(Tier.NORMAL, true),
                "1.0.12825", "1.0.12825", false, true, false, update, true, true));
        assertEquals(Status.READY, development.status);
        assertEquals(Action.PLAY, development.primary);
        assertEquals(List.of(Note.DEV_INTEROP), development.notes);
    }

    @Test
    public void a69xAppEncounteringA700ReleaseWithChangedUpdaterDigestRequiresAppUpdate() {
        String v6UpdaterDigest = "6".repeat(64);
        String v7UpdaterDigest = "7".repeat(64);
        LauncherScreen.AppUpdate update700 = LauncherScreen.appUpdate(
                v6UpdaterDigest, 6009009, v7UpdaterDigest, 7000000, "7.0.0",
                "https://cdn.example/7.0.0/android-aarch64/app/BazaarPlusPlus.apk");
        LauncherScreen screen = LauncherScreen.ready(new LauncherScreen.Facts(decision(Tier.NORMAL, false),
                "1.0.12825", "1.0.12825", false, false, false, update700, true, true));
        assertEquals(Status.APP_UPDATE, screen.status);
        assertEquals(Action.UPDATE_APP, screen.primary);
        assertEquals(Action.OPEN_OFFICIAL, screen.source);
        assertEquals(List.of(Note.UPDATE_APP), screen.notes);
        assertEquals("7.0.0", screen.appUpdate.version);
    }

    @Test
    public void aBuildWithoutRuntimeHidesPlayAndSaysWhy() {
        LaunchGate.Decision decision = decision(installed(12825, true), LaunchGateTest.RELEASE);
        LauncherScreen screen = LauncherScreen.ready(new LauncherScreen.Facts(decision, "1.0.12825", "1.0.12825", true,
                true, true, null, true, true));
        assertNull(screen.primary);
        assertEquals(List.of(Note.LAST_INSTALL_FAILED, Note.RUNTIME_MISSING, Note.FROM_CACHE), screen.notes);
    }

    @Test
    public void aDevelopmentInteropPlaysWithoutTheStagingNote() {
        LaunchGate.Decision decision = decision(installed(12900, false), null, true);
        LauncherScreen screen = LauncherScreen.ready(new LauncherScreen.Facts(decision, "1.0.12900", null, false, true,
                false, null, true, true));
        assertEquals(Status.READY, screen.status);
        assertEquals(Action.PLAY, screen.primary);
        assertEquals(List.of(Note.DEV_INTEROP), screen.notes);
    }

    @Test
    public void busyScreensOfferNothingAndKeepTheStats() {
        LauncherScreen.Facts facts = facts(decision(installed(12825, true), LaunchGateTest.RELEASE));
        LauncherScreen downloading = LauncherScreen.launching(facts, new LauncherScreen.Progress(LauncherScreen.Progress.Kind.PLUGIN, 25, 100));
        assertEquals(Status.DOWNLOADING, downloading.status);
        assertTrue(downloading.busy);
        assertNull(downloading.primary);
        assertEquals("the source row stays in place", Action.OPEN_OFFICIAL, downloading.source);
        assertEquals(25, downloading.progress.percent());
        assertEquals("1.0.12825", downloading.gameVersion);
        assertEquals(Status.DOWNLOADING, LauncherScreen.launching(facts,
                new LauncherScreen.Progress(LauncherScreen.Progress.Kind.INTEROP, 1, 2)).status);
        LauncherScreen unpacking = LauncherScreen.launching(facts,
                new LauncherScreen.Progress(LauncherScreen.Progress.Kind.UNPACK, 40, 100));
        assertEquals(Status.UNPACKING, unpacking.status);
        assertEquals(40, unpacking.progress.percent());
        assertTrue(unpacking.busy);

        assertEquals(Status.PREPARING, LauncherScreen.launching(facts, null).status);
        LauncherScreen checking = LauncherScreen.checking(facts);
        assertEquals(Status.CHECKING, checking.status);
        assertEquals("1.0.12825", checking.adaptedVersion);
        assertTrue(LauncherScreen.checking(null).busy);
    }

    @Test
    public void failuresOfferRetry() {
        LauncherScreen check = LauncherScreen.checkFailed("disk", true);
        assertNull(check.status);
        assertEquals(Action.RETRY, check.primary);
        assertEquals(Action.OPEN_OFFICIAL, check.source);
        assertFalse(check.failure.launch);
        assertNull("no official game to open", LauncherScreen.checkFailed("disk", false).source);

        LauncherScreen.Facts facts = facts(decision(installed(12825, true), LaunchGateTest.RELEASE));
        LauncherScreen launch = LauncherScreen.launchFailed(facts, "network");
        assertEquals(Status.READY, launch.status);
        assertEquals(Action.RETRY, launch.primary);
        assertEquals(Action.OPEN_OFFICIAL, launch.source);
        assertTrue(launch.failure.launch);
        assertEquals("network", launch.failure.message);
    }
}
