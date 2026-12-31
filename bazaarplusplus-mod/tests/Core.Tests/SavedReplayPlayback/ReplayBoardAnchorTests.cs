using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using Xunit;

public sealed class ReplayBoardAnchorTests
{
    [Theory]
    [InlineData(1600, 900, 327, 1272, 225, 410, 1288.67, 404.45, 204.45)]
    [InlineData(1920, 1080, 393, 1527, 270, 492, 1547, 485.34, 245.34)]
    [InlineData(2560, 1080, 713, 1847, 270, 492, 1867, 485.34, 245.34)]
    public void CardFollowsTray(
        float width,
        float height,
        float left,
        float right,
        float bottom,
        float top,
        float expectedLeft,
        float expectedTop,
        float expectedBottom
    )
    {
        var dock = FullRunDock.Place(
            0,
            0,
            width,
            height,
            240,
            board: new(left, bottom, right, top)
        );
        Assert.Equal(expectedLeft, dock.Left, 2);
        Assert.Equal(expectedTop, dock.Bottom + dock.Height, 2);
        Assert.Equal(expectedBottom, dock.Bottom, 2);
    }

    [Theory]
    [InlineData(1280, 960, 1077)]
    [InlineData(1600, 1000, 1341)]
    public void NarrowViewportKeepsRightMargin(float width, float height, float right)
    {
        var dock = FullRunDock.Place(37, 19, width, height, 240, board: new(123, 251, right, 465));
        Assert.Equal(37 + width - width / 240, dock.Left + dock.Width, 2);
    }

    [Fact]
    public void GridGrowsDownToFloorAndTabStaysOnEdge()
    {
        PlayerBoardBounds board = new(641, 267, 1775, 492);
        var grid = FullRunDock.Place(33, 17, 2560, 1080, 450, board: board);
        Assert.Equal(485.25f, grid.Bottom + grid.Height);
        var tall = FullRunDock.Place(33, 17, 2560, 1080, 631, board: board);
        Assert.Equal(29, tall.Bottom);
        var tab = FullRunDock.Place(33, 17, 2560, 1080, 460, true, board);
        Assert.Equal(2593, tab.Left + tab.Width);
        Assert.Equal(379.5f, tab.Bottom + tab.Height / 2);
    }

    [Fact]
    public void InvalidBoardUsesViewport()
    {
        var fallback = FullRunDock.Place(39, 27, 1920, 1080, 246);
        Assert.Equal(1607, fallback.Left);
        Assert.Equal(572.4f, fallback.Bottom + fallback.Height, 2);
        foreach (
            var invalid in new PlayerBoardBounds[]
            {
                new(99, 251, 93, 432),
                new(123, 420, 1502, 420),
                new(float.NaN, 13, 1531, 454),
                new(119, 254, 1462, float.PositiveInfinity),
            }
        )
            Assert.Equal(fallback, FullRunDock.Place(39, 27, 1920, 1080, 246, board: invalid));
    }

    [Fact]
    public void PhoneUsesTrayAndIgnoresVaultToItsLeft()
    {
        var m = TouchMetrics.From(2340, 1080, 320, 1080, 37, 21, 2240, 1024);
        TouchRect board = new(551, 527, 1134, 225);
        var hud = TouchHudLayout.FullRunReplay(m, null, null, new(1462, 651, 238, 161), 273, board);
        Assert.Equal(new TouchRect(1705, 533.75f, 536, 273), hud.Card);
        Assert.Equal(2277, hud.CollapsedTab.Right);
        Assert.Equal(639.5f, hud.CollapsedTab.CenterY);
        var fallback = TouchHudLayout.FullRunReplay(m, null, null);
        Assert.Equal(2261, fallback.Card.Right);
        Assert.Equal(495.8f, fallback.Card.Top, 2);
        Assert.Equal(
            fallback,
            TouchHudLayout.FullRunReplay(m, null, null, board: board with { Width = float.NaN })
        );
    }

    [Theory]
    [InlineData(685, 731, 669)]
    [InlineData(762, 716, 700)]
    public void TabletAvoidsBothObstaclesAtClampedPosition(
        float clockTop,
        float vaultTop,
        float bottom
    )
    {
        var m = TouchMetrics.From(1440, 1080, 320, 1080, 53, 17, 1350, 1022);
        var hud = TouchHudLayout.FullRunReplay(
            m,
            null,
            new(867, clockTop, 173, 98),
            new(1123, vaultTop, 232, 147),
            287,
            new(141, 542, 1134, 225)
        );
        Assert.Equal(1387, hud.Card.Right);
        Assert.Equal(bottom, hud.Card.Bottom);
    }

    [Fact]
    public void LayoutKeyTracksWholePixelBoardChanges()
    {
        TouchRect tray = new(421, 519, 1034, 211);
        var key = FullRunReplayHudKey.Create("phone", null, null, tray);
        Assert.Equal(
            key,
            FullRunReplayHudKey.Create("phone", null, null, tray with { Top = 519.3f })
        );
        Assert.NotEqual(
            key,
            FullRunReplayHudKey.Create("phone", null, null, tray with { Width = 1035 })
        );
        Assert.NotEqual(key, FullRunReplayHudKey.Create("phone", null, null));
    }
}
