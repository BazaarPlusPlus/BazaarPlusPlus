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
    public void SoundtrackControllerStateTracksPerPointerSessionsAndCancelsOnReplacementOrReset()
    {
        AndroidSoundtrackWindowController.Reset();
        try
        {
            var first = AndroidSoundtrackWindowController.GetOrCreateState(new nint(0x1000));
            Assert.Same(
                first,
                AndroidSoundtrackWindowController.GetOrCreateState(new nint(0x1000))
            );

            var firstToken = first.BeginSessionCts();
            Assert.False(firstToken.IsCancellationRequested);
            Assert.Equal(firstToken, first.CurrentSessionToken);

            var secondToken = first.BeginSessionCts();
            Assert.True(firstToken.IsCancellationRequested);
            Assert.False(secondToken.IsCancellationRequested);

            var replaced = AndroidSoundtrackWindowController.GetOrCreateState(new nint(0x2000));
            Assert.NotSame(first, replaced);
            Assert.True(secondToken.IsCancellationRequested);

            var replacedToken = replaced.BeginSessionCts();
            Assert.False(replacedToken.IsCancellationRequested);

            AndroidSoundtrackWindowController.Reset();
            Assert.True(replacedToken.IsCancellationRequested);
            Assert.Empty(
                AndroidSoundtrackWindowController.SnapshotPendingMusicBanks(new nint(0x2000))
            );
        }
        finally
        {
            AndroidSoundtrackWindowController.Reset();
        }
    }
}
