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
    public void SoundtrackRegistryPreventsStaleSequenceAndM1M2M1HandleReleaseAndGatesActivation()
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
            // while two queued loads still execute in order (internal unload does not advance sequence)
            // and unrelated stale managers cannot advance the active/deferred manager's sequence.
            var managerA = new nint(0x1000);
            var managerB = new nint(0x2000);
            var staleUnloadSeq = registry.NextSequence();
            var stalePlaySeq = registry.NextSequence();
            var queuedLoad1 = registry.NextSequence();
            var queuedLoad2 = registry.NextSequence();
            Assert.True(
                registry.TryAdvanceLifecycleSequence(
                    queuedLoad1,
                    managerA,
                    requireKnownManager: false
                )
            );
            Assert.False(
                registry.TryAdvanceLifecycleSequence(
                    staleUnloadSeq,
                    managerA,
                    requireKnownManager: true
                )
            );
            Assert.False(registry.TryAdvancePlaySequence(stalePlaySeq, managerA));
            Assert.True(
                registry.TryAdvanceLifecycleSequence(
                    queuedLoad2,
                    managerA,
                    requireKnownManager: false
                )
            );
            var freshPlaySeq = registry.NextSequence();
            Assert.True(registry.TryAdvancePlaySequence(freshPlaySeq, managerA));
            Assert.False(registry.TryAdvancePlaySequence(queuedLoad2, managerA));

            // Deferred combat load on managerB cannot be invalidated by a stray unload from managerA.
            var deferredLoadSeq = registry.NextSequence();
            Assert.True(
                registry.TryAdvanceLifecycleSequence(
                    deferredLoadSeq,
                    managerB,
                    requireKnownManager: false
                )
            );
            registry.RegisterDeferredManager(managerB);
            var strayManagerAUnloadSeq = registry.NextSequence();
            Assert.False(
                registry.TryAdvanceLifecycleSequence(
                    strayManagerAUnloadSeq,
                    managerA,
                    requireKnownManager: true
                )
            );
            Assert.True(registry.IsLifecycleSequenceCurrent(deferredLoadSeq));
            registry.ClearDeferredManager(managerB);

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

            // Refcounted external PvE music bank protection survives duplicate protects until balanced.
            registry.ProtectExternalMusicBankPair("PvE", "PvE.assets");
            registry.ProtectExternalMusicBankPair("PvE", "PvE.assets");
            Assert.True(registry.IsExternalBankProtected("PvE"));
            registry.ReleaseExternalMusicBankPair("PvE", "PvE.assets");
            Assert.True(registry.IsExternalBankProtected("PvE"));
            registry.ReleaseExternalMusicBankPair("PvE", "PvE.assets");
            Assert.False(registry.IsExternalBankProtected("PvE"));

            // Reset cancels active CTS, invalidates lifecycle sequence, and releases m1Reentered's handle once.
            registry.Reset(canReleaseHandleOnCurrentThread: true);
            Assert.True(m1Token2.IsCancellationRequested);
            Assert.False(registry.IsLifecycleSequenceCurrent(deferredLoadSeq));
            Assert.Equal(2, m1HandleReleases);
            Assert.Empty(registry.SnapshotPendingMusicBanks(new nint(0x1000)));
            Assert.NotNull(registry.TryGetOrAdoptState(new nint(0x3000)));
        }
        finally
        {
            AndroidSoundtrackPatchGate.Disable();
        }
    }
}
