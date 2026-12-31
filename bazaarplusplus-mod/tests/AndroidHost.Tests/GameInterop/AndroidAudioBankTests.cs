using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Audio;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidAudioBankTests
{
    [Fact]
    public void OnlyConsecutiveIdleLobbyTicksConfirmASweep()
    {
        var supervisor = new AndroidAudioBankSupervisor();
        Assert.False(supervisor.ConfirmIdle(true));
        Assert.False(supervisor.ConfirmIdle(false));
        Assert.False(supervisor.ConfirmIdle(true));
        Assert.True(supervisor.ConfirmIdle(true));
        Assert.False(supervisor.ConfirmIdle(false));
    }

    [Fact]
    public void SweepExcludesPendingAndProtectedBanksAndDeduplicates()
    {
        Assert.Equal(
            ["Track.assets"],
            FmodBankPolicy.SelectMusicBanksForFullSweep(
                [
                    "Master",
                    " menu.assets ",
                    "Common",
                    "UI",
                    "SFX",
                    "Custom",
                    "Track",
                    "Track.assets",
                    "Track.assets",
                ],
                ["custom"],
                ["Track"]
            )
        );
    }

    [Fact]
    public async Task SoundtrackRegistryPreventsStaleSequenceAndM1M2M1HandleReleaseAndGatesActivation()
    {
        var registry = new AndroidSoundtrackSessionRegistry();
        AndroidSoundtrackPatchGate.Disable();
        try
        {
            Assert.False(AndroidSoundtrackPatchGate.IsActive);
            AndroidSoundtrackPatchGate.SetInstalled(true);
            Assert.True(AndroidSoundtrackPatchGate.IsActive);
            AndroidSoundtrackPatchGate.Disable();
            Assert.False(AndroidSoundtrackPatchGate.IsActive);

            // Queued stale unload/menu/play sequences are rejected after a newer synchronous lifecycle call,
            // while two queued loads still execute in order (internal unload does not advance sequence).
            var managerA = new nint(0x1000);
            var managerB = new nint(0x2000);
            var staleUnloadSeq = registry.NextSequence();
            var stalePlaySeq = registry.NextSequence();
            var queuedLoad1 = registry.NextSequence();
            var queuedLoad2 = registry.NextSequence();
            Assert.True(
                registry.TryAcceptLoadSequence(queuedLoad1, managerA, deferForCombat: false)
            );
            Assert.False(registry.TryAcceptUnloadOrMenuSequence(staleUnloadSeq, managerA));
            Assert.False(registry.TryAdvancePlaySequence(stalePlaySeq, managerA));
            Assert.True(
                registry.TryAcceptLoadSequence(queuedLoad2, managerA, deferForCombat: false)
            );
            var freshPlaySeq = registry.NextSequence();
            Assert.True(registry.TryAdvancePlaySequence(freshPlaySeq, managerA));
            Assert.False(registry.TryAdvancePlaySequence(queuedLoad2, managerA));

            // Active M1 coexisting with unknown M2: an unload/menu for M2 records M2's watermark
            // without side effects on M1, so an earlier queued Load(M2) is rejected when dequeued.
            var m1Active = registry.BeginStateForManager(managerA, manager: new object());
            Assert.True(registry.IsActiveEntry(m1Active));
            var queuedOlderM2Load = registry.NextSequence();
            var newerM2Unload = registry.NextSequence();
            Assert.False(registry.TryAcceptUnloadOrMenuSequence(newerM2Unload, managerB));
            Assert.True(registry.IsActiveEntry(m1Active));
            Assert.False(
                registry.TryAcceptLoadSequence(queuedOlderM2Load, managerB, deferForCombat: false)
            );
            Assert.True(registry.IsActiveEntry(m1Active));

            // Active M1 coexisting with combat-deferred M2:
            // (1) M1's unload cleans up M1 without cancelling M2's deferred load;
            // (2) Two consecutive deferred loads on M2 let the expired first finally call ClearDeferredLoad
            //     without wiping the second, so an external Unload(M2) still cancels the second cleanly.
            var deferredM2First = registry.NextSequence();
            Assert.True(
                registry.TryAcceptLoadSequence(deferredM2First, managerB, deferForCombat: true)
            );
            Assert.True(registry.IsDeferredLoadCurrent(managerB, deferredM2First));
            var m1UnloadWhileM2Deferred = registry.NextSequence();
            Assert.True(registry.TryAcceptUnloadOrMenuSequence(m1UnloadWhileM2Deferred, managerA));
            Assert.True(registry.IsDeferredLoadCurrent(managerB, deferredM2First));

            var deferredM2Second = registry.NextSequence();
            Assert.True(
                registry.TryAcceptLoadSequence(deferredM2Second, managerB, deferForCombat: true)
            );
            Assert.False(registry.IsDeferredLoadCurrent(managerB, deferredM2First));
            Assert.True(registry.IsDeferredLoadCurrent(managerB, deferredM2Second));
            registry.ClearDeferredLoad(managerB, deferredM2First);
            Assert.True(registry.IsDeferredLoadCurrent(managerB, deferredM2Second));

            var m2UnloadCancelsSecond = registry.NextSequence();
            Assert.True(registry.TryAcceptUnloadOrMenuSequence(m2UnloadCancelsSecond, managerB));
            Assert.False(registry.IsDeferredLoadCurrent(managerB, deferredM2Second));
            Assert.False(registry.TryConsumeDeferredLoad(managerB, deferredM2Second));

            // A third deferred load on M2 consumes atomically when combat ends.
            var deferredM2Third = registry.NextSequence();
            Assert.True(
                registry.TryAcceptLoadSequence(deferredM2Third, managerB, deferForCombat: true)
            );
            Assert.True(registry.TryConsumeDeferredLoad(managerB, deferredM2Third));
            Assert.False(registry.TryConsumeDeferredLoad(managerB, deferredM2Third));

            // M1 -> M2 -> M1: replacing M1 releases M1's old handle once, and M1's stale entry
            // can never release the re-created M1 entry's handle.
            var m1HandleReleases = 0;
            var m1First = registry.BeginStateForManager(
                new nint(0x1000),
                manager: new object(),
                releaseHandle: () => m1HandleReleases++,
                canReleaseReplacedHandleOnCurrentThread: true
            );
            var m1Session1 = m1First.Ownership.BeginSoundtrackSession();
            m1First.Ownership.RegisterPlaylistHandle(m1Session1);
            var m1Token1 = m1First.BeginSessionCts();

            var m2HandleReleases = 0;
            var m2 = registry.BeginStateForManager(
                new nint(0x2000),
                manager: new object(),
                releaseHandle: () => m2HandleReleases++,
                canReleaseReplacedHandleOnCurrentThread: true
            );
            Assert.Equal(1, m1HandleReleases);
            Assert.True(m1Token1.IsCancellationRequested);
            Assert.False(registry.IsActiveEntry(m1First));
            Assert.Null(registry.TryGetState(new nint(0x1000)));
            Assert.Null(registry.TryGetOrAdoptState(new nint(0x1000)));

            var m2Session = m2.Ownership.BeginSoundtrackSession();
            m2.Ownership.RegisterPlaylistHandle(m2Session);

            // Re-enter M1 with a brand new entry; M2's handle releases once on replacement.
            var m1Reentered = registry.BeginStateForManager(
                new nint(0x1000),
                manager: new object(),
                releaseHandle: () => m1HandleReleases++,
                canReleaseReplacedHandleOnCurrentThread: true
            );
            Assert.Equal(1, m2HandleReleases);
            Assert.NotSame(m1First, m1Reentered);
            var m1Session2 = m1Reentered.Ownership.BeginSoundtrackSession();
            m1Reentered.Ownership.RegisterPlaylistHandle(m1Session2);
            var m1Token2 = m1Reentered.BeginSessionCts();

            // Stale M1 continuation from m1First cannot claim release against m1Reentered.
            Assert.False(registry.TryClaimActivePlaylistHandleRelease(m1First, m1Session1));
            Assert.False(registry.TryClaimActiveAnyPlaylistHandleRelease(m1First));
            Assert.Equal(1, m1HandleReleases);

            // Stale M1 reconcile merges active M1's pending/preloaded backup track C (both while
            // pending and after promotion to preloaded), while still allowing unowned banks to unload.
            var trackA = new BankPair("TrackA", "TrackA.assets");
            var trackB = new BankPair("TrackB", "TrackB.assets");
            var trackC = new BankPair("TrackC", "TrackC.assets");
            var staleLoaded = new[]
            {
                new LoadedBankSnapshot("TrackA", BankCategory.Music),
                new LoadedBankSnapshot("TrackA.assets", BankCategory.Music),
                new LoadedBankSnapshot("TrackC", BankCategory.Music),
                new LoadedBankSnapshot("TrackC.assets", BankCategory.Music),
            };
            var (_, m1WindowGen2) = m1Reentered.Ownership.BeginMusicWindow();
            var preloadGate = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var preloadTask = SoundtrackWindowPolicy.PreloadNextTrackWithFallbackAsync(
                m1Reentered.Ownership,
                m1Session2,
                m1WindowGen2,
                [new PreloadCandidate(2, trackC)],
                new StubPreloadAdapter(preloadGate.Task)
            );
            var pendingMergedBefore =
                AndroidSoundtrackWindowController.CollectReconcilePendingBanks(
                    m1First.Ownership,
                    m1Reentered.Ownership
                );
            var keepBefore = SoundtrackWindowPolicy.BuildMusicKeepSet(
                [trackA, trackB, trackC],
                0,
                m1Reentered.Ownership.GetPreloadedTrackPair()
            );
            Assert.Empty(
                SoundtrackWindowPolicy.SelectHalfBanksToUnloadOnReconcile(
                    trackC,
                    staleLoaded,
                    keepBefore,
                    pendingMergedBefore,
                    []
                )
            );
            preloadGate.SetResult(true);
            await preloadTask;
            var pendingMergedAfter = AndroidSoundtrackWindowController.CollectReconcilePendingBanks(
                m1First.Ownership,
                m1Reentered.Ownership
            );
            var keepAfter = SoundtrackWindowPolicy.BuildMusicKeepSet(
                [trackA, trackB, trackC],
                0,
                m1Reentered.Ownership.GetPreloadedTrackPair()
            );
            Assert.Empty(
                SoundtrackWindowPolicy.SelectHalfBanksToUnloadOnReconcile(
                    trackC,
                    staleLoaded,
                    keepAfter,
                    pendingMergedAfter,
                    []
                )
            );
            var trackD = new BankPair("TrackD", "TrackD.assets");
            Assert.Equal(
                ["TrackD", "TrackD.assets"],
                SoundtrackWindowPolicy.SelectHalfBanksToUnloadOnReconcile(
                    trackD,
                    [
                        new LoadedBankSnapshot("TrackD", BankCategory.Music),
                        new LoadedBankSnapshot("TrackD.assets", BankCategory.Music),
                    ],
                    keepAfter,
                    pendingMergedAfter,
                    []
                )
            );

            // External PvE music bank leases are isolated per manager and preserve ownership
            // across both FIFO and LIFO releases without leaking unload authority across managers.
            registry.ProtectExternalMusicBankPair(managerA, "PvE", "PvE.assets");
            registry.ProtectExternalMusicBankPair(managerA, "PvE", "PvE.assets");
            registry.ProtectExternalMusicBankPair(managerB, "PvE", "PvE.assets");
            Assert.True(registry.IsExternalBankProtected(managerA, "PvE"));
            Assert.True(registry.IsExternalBankProtected(managerB, "PvE"));
            Assert.False(
                registry.ReleaseExternalMusicBankPair(
                    managerA,
                    "PvE",
                    "PvE.assets",
                    unloadIfUnused: true
                )
            );
            Assert.True(
                registry.ReleaseExternalMusicBankPair(
                    managerA,
                    "PvE",
                    "PvE.assets",
                    unloadIfUnused: false
                )
            );
            Assert.False(registry.IsExternalBankProtected(managerA, "PvE"));
            // managerB's borrowed lease stays protected and does not inherit managerA's unload flag.
            Assert.True(registry.IsExternalBankProtected(managerB, "PvE"));
            Assert.False(
                registry.ReleaseExternalMusicBankPair(
                    managerB,
                    "PvE",
                    "PvE.assets",
                    unloadIfUnused: false
                )
            );
            Assert.False(registry.IsExternalBankProtected(managerB, "PvE"));

            // LIFO release order on same manager also preserves unload ownership.
            registry.ProtectExternalMusicBankPair(managerA, "PvELifo", "PvELifo.assets");
            registry.ProtectExternalMusicBankPair(managerA, "PvELifo", "PvELifo.assets");
            Assert.False(
                registry.ReleaseExternalMusicBankPair(
                    managerA,
                    "PvELifo",
                    "PvELifo.assets",
                    unloadIfUnused: false
                )
            );
            Assert.True(
                registry.ReleaseExternalMusicBankPair(
                    managerA,
                    "PvELifo",
                    "PvELifo.assets",
                    unloadIfUnused: true
                )
            );

            // Non-owning duplicate external leases never claim unload on release.
            registry.ProtectExternalMusicBankPair(managerA, "Shared", "Shared.assets");
            registry.ProtectExternalMusicBankPair(managerA, "Shared", "Shared.assets");
            Assert.False(
                registry.ReleaseExternalMusicBankPair(
                    managerA,
                    "Shared",
                    "Shared.assets",
                    unloadIfUnused: false
                )
            );
            Assert.False(
                registry.ReleaseExternalMusicBankPair(
                    managerA,
                    "Shared",
                    "Shared.assets",
                    unloadIfUnused: false
                )
            );

            // Reset cancels active CTS, invalidates pending/deferred sequences, and releases handle once.
            var preResetDeferred = registry.NextSequence();
            Assert.True(
                registry.TryAcceptLoadSequence(preResetDeferred, managerB, deferForCombat: true)
            );
            registry.Reset(canReleaseHandleOnCurrentThread: true);
            Assert.True(m1Token2.IsCancellationRequested);
            Assert.False(registry.IsDeferredLoadCurrent(managerB, preResetDeferred));
            Assert.False(registry.TryAcceptUnloadOrMenuSequence(preResetDeferred, managerB));
            Assert.Equal(2, m1HandleReleases);
            Assert.Empty(registry.SnapshotPendingMusicBanks(new nint(0x1000)));
            Assert.NotNull(registry.TryGetOrAdoptState(new nint(0x3000)));
        }
        finally
        {
            AndroidSoundtrackPatchGate.Disable();
        }
    }

    private sealed class StubPreloadAdapter(Task<bool> loadTask) : ISoundtrackPreloadAdapter
    {
        public Task<bool> LoadBankPairAsync(BankPair pair) => loadTask;

        public void ReconcileMusicPair(BankPair pair) { }

        public bool IsWindowStillValid() => true;

        public void OnPreloaded(PreloadCandidate candidate, long elapsedMs) { }

        public void LogException(Exception exception) { }
    }
}
