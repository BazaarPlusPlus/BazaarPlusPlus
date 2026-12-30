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
    public void SoundtrackRegistryIsolatesStaleManagersProtectsExternalPairsReleasesOnResetAndGatesActivation()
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

            var firstReleases = 0;
            var first = registry.BeginStateForManager(new nint(0x1000), () => firstReleases++);
            Assert.Same(first, registry.TryGetState(new nint(0x1000)));
            Assert.Null(registry.TryGetState(new nint(0x9999)));
            Assert.Null(registry.TryGetOrAdoptState(new nint(0x9999)));

            var firstSession = first.Ownership.BeginSoundtrackSession();
            first.Ownership.RegisterPlaylistHandle(firstSession);
            var firstToken = first.BeginSessionCts();
            Assert.False(firstToken.IsCancellationRequested);
            Assert.Equal(firstToken, first.CurrentSessionToken);

            var secondToken = first.BeginSessionCts();
            Assert.True(firstToken.IsCancellationRequested);
            Assert.False(secondToken.IsCancellationRequested);

            var secondReleases = 0;
            var replaced = registry.BeginStateForManager(new nint(0x2000), () => secondReleases++);
            Assert.NotSame(first, replaced);
            Assert.True(secondToken.IsCancellationRequested);
            Assert.False(first.Ownership.IsCurrentSession(firstSession));
            Assert.Null(registry.TryGetState(new nint(0x1000)));
            Assert.Null(registry.TryGetOrAdoptState(new nint(0x1000)));

            var replacedSession = replaced.Ownership.BeginSoundtrackSession();
            replaced.Ownership.RegisterPlaylistHandle(replacedSession);
            var replacedToken = replaced.BeginSessionCts();
            Assert.False(replacedToken.IsCancellationRequested);

            registry.ProtectExternalMusicBankPair("PvE", "PvE.assets");
            registry.ProtectExternalMusicBankPair("PvE", "PvE.assets");
            Assert.Contains("PvE", registry.SnapshotExternalProtectedMusicBanks());
            registry.ReleaseExternalMusicBankPair("PvE", "PvE.assets");
            Assert.Contains("PvE", registry.SnapshotExternalProtectedMusicBanks());
            registry.ReleaseExternalMusicBankPair("PvE", "PvE.assets");
            Assert.Empty(registry.SnapshotExternalProtectedMusicBanks());

            registry.Reset(canReleaseHandleOnCurrentThread: true);
            Assert.True(replacedToken.IsCancellationRequested);
            Assert.Equal(0, firstReleases);
            Assert.Equal(1, secondReleases);
            Assert.Empty(registry.SnapshotPendingMusicBanks(new nint(0x2000)));
            Assert.NotNull(registry.TryGetOrAdoptState(new nint(0x3000)));
        }
        finally
        {
            AndroidSoundtrackPatchGate.Disable();
        }
    }
}
