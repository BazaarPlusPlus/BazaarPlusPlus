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
}
