using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.PvpBattles.Persistence;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Mobile.FullRunReplay;
using UnityEngine.EventSystems;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed partial class CombatReplayStagingCompatibilityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MonoReplayHudFollowsPlatformAndLiveClock(bool isMobile)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var catalog = new SavedReplayCatalog(
            new PvpBattleCatalog(new PvpBattleSqliteStore(Path.Combine(path, "runs.db"))),
            new CombatReplayPayloadStore(path)
        );
        using var gate = new ReplayPayloadOperationGate();
        TouchRect? panel = null;
        using var runtime = new DesktopFullRunReplayRuntime(
            Path.Combine(path, "history.db"),
            catalog,
            gate,
            isMobile,
            () => isMobile ? panel : throw new InvalidOperationException("Desktop read touch clock")
        );
        if (!isMobile)
        {
            Assert.IsType<DesktopFullRunReplayHud>(runtime.Hud);
            return;
        }

        var hud = Assert.IsType<TouchFullRunReplayHud>(runtime.Hud);
        Assert.Null(hud.ClockPanel);
        panel = new TouchRect(17, 29, 131, 43);
        Assert.Equal(panel, hud.ClockPanel);
        panel = null;
        Assert.Null(hud.ClockPanel);
    }

    [Fact]
    public void MonoReplayHudRecognizesReplayOutsideNativeReplayState()
    {
        Assert.Equal(
            new TouchPlayState(false, false, true),
            TouchMobilePlatform.PlayStateFor(false, false, true)
        );
        using (FullRunReplayGuard.Begin("ios-run"))
        {
            var play = TouchMobilePlatform.PlayStateFor(false, false, true);
            Assert.Equal(new TouchPlayState(false, true, true), play);
            Assert.False(play.OffersEnchantments);
            Assert.False(play.PreviewsUpgrade);
        }
        Assert.False(TouchMobilePlatform.PlayStateFor(true, false, false).InReplay);
        Assert.Equal(
            new TouchPlayState(true, true, false),
            TouchMobilePlatform.PlayStateFor(true, true, false)
        );
    }

    [Theory]
    [InlineData(0, PointerEventData.InputButton.Right, true)]
    [InlineData(7, PointerEventData.InputButton.Middle, true)]
    [InlineData(12, PointerEventData.InputButton.Left, true)]
    [InlineData(-1, PointerEventData.InputButton.Left, true)]
    [InlineData(-2, PointerEventData.InputButton.Right, false)]
    [InlineData(-3, PointerEventData.InputButton.Middle, false)]
    public void MonoReplayHudScrubAcceptsFingersAndPrimaryMouseOnly(
        int id,
        PointerEventData.InputButton button,
        bool expected
    ) => Assert.Equal(expected, DesktopScrub.AcceptsPointer(id, button));
}
