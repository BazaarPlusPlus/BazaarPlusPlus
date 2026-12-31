#nullable enable
using BazaarPlusPlus.Core.Ui;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class TouchHudLayoutTests
{
    private const float Reference = 1080f;

    // Unity reports safe area origins in pixels from the lower-left corner.
    private static readonly Dictionary<
        string,
        (float Width, float Height, float Dpi, float X, float Y, float SafeWidth, float SafeHeight)
    > Devices = new()
    {
        ["2400x1080@420 cutouts"] = (2400f, 1080f, 420f, 136f, 0f, 2128f, 1080f),
        ["2622x1206@460 cutouts"] = (2622f, 1206f, 460f, 186f, 0f, 2250f, 1206f),
        ["2400x1080@420"] = (2400f, 1080f, 420f, 0f, 0f, 2400f, 1080f),
        ["2560x1600@420 top inset"] = (2560f, 1600f, 420f, 0f, 0f, 2560f, 1509f),
        ["2560x1600@420"] = (2560f, 1600f, 420f, 0f, 0f, 2560f, 1600f),
        ["1920x1080@420"] = (1920f, 1080f, 420f, 0f, 0f, 1920f, 1080f),
        ["2400x1080 unknown dpi"] = (2400f, 1080f, 0f, 0f, 0f, 2400f, 1080f),
    };

    public static TheoryData<string> Screens => new(Devices.Keys);

    public static TouchMetrics Metrics(string name)
    {
        var device = Devices[name];
        return TouchMetrics.From(
            device.Width,
            device.Height,
            device.Dpi,
            Reference,
            device.X,
            device.Y,
            device.SafeWidth,
            device.SafeHeight
        );
    }

    // The offsets model the native bank on a height-scaled, centered board.
    private static TouchRect Bank(TouchMetrics metrics)
    {
        var height = metrics.CanvasHeight;
        return new(
            metrics.CanvasWidth / 2 + height * .378f,
            height * .761f,
            height * .212f,
            height * .217f
        );
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void Hud_controls_fit_safe_area_and_keep_full_touch_targets(string name)
    {
        var metrics = Metrics(name);
        var safe = metrics.SafeArea;
        foreach (var gear in Gears(metrics))
        {
            var below = TouchHudLayout.ShortcutBelow(metrics, gear);
            var secondBelow = TouchHudLayout.ShortcutBelow(metrics, gear, 1);
            Assert.Equal(below, TouchHudLayout.ShortcutBelow(metrics, gear, 0));
            foreach (var target in new[] { below, secondBelow })
            {
                Assert.True(safe.Contains(target));
                AssertFitsShortcut(metrics, gear, target);
                Assert.False(target.Overlaps(gear));
            }
            Assert.False(below.Overlaps(secondBelow));
            Assert.True(below.Top >= gear.Bottom);
            Assert.True(secondBelow.Top >= below.Bottom);
            Assert.Equal(below.Left, secondBelow.Left, 0.01f);
        }
        var vault = Bank(metrics);
        Assert.True(TouchHudLayout.FitsBesideVault(metrics, vault));
        var clock = TouchHudLayout.Playback(metrics, vault);
        Assert.True(safe.Contains(clock.Panel));
        Assert.True(clock.Panel.Left >= vault.Right);
        Assert.Equal(Math.Max(vault.Top, safe.Top), clock.Panel.Top, 0.01f);
        Assert.Equal(Math.Min(vault.Bottom, safe.Bottom), clock.Panel.Bottom, 0.01f);
        Assert.True(clock.Panel.Contains(clock.Time) && clock.Panel.Contains(clock.Controls));
        Assert.False(clock.Time.Overlaps(clock.Controls));
        Assert.True(clock.Time.Height > clock.Controls.Height);
        foreach (var target in new[] { clock.Speed, clock.Pause })
        {
            Assert.True(safe.Contains(target));
            Assert.True(target.Left >= vault.Right);
            Assert.True(target.Width >= metrics.MinTarget && target.Height >= metrics.MinTarget);
            Assert.True(target.Top <= clock.Controls.Top && target.Bottom >= clock.Controls.Bottom);
        }
        Assert.False(clock.Speed.Overlaps(clock.Pause));
        Assert.True(clock.Speed.Right <= clock.Pause.Left);
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void Shortcuts_in_a_row_line_up_left_of_the_gear(string name)
    {
        var metrics = Metrics(name);
        var safe = metrics.SafeArea;
        foreach (var gear in Gears(metrics))
        {
            var first = TouchHudLayout.ShortcutInRow(metrics, gear, 0);
            var second = TouchHudLayout.ShortcutInRow(metrics, gear, 1);
            var wallClockLeft = TouchHudLayout.WallClockLeft(metrics, gear);
            foreach (var target in new[] { first, second })
            {
                Assert.True(safe.Contains(target));
                AssertFitsShortcut(metrics, gear, target);
                Assert.False(target.Overlaps(gear));
                Assert.Equal(
                    Math.Max(safe.Top, gear.CenterY - target.Height / 2),
                    target.Top,
                    0.01f
                );
            }
            Assert.True(second.Right < first.Left);
            Assert.True(first.Right < wallClockLeft);
            Assert.True(first.Right < gear.Left);
        }
    }

    [Fact]
    public void Shortcuts_make_a_row_only_in_a_run_on_a_screen_that_gathers_the_hud_above()
    {
        var square = TouchMetrics.From(2048f, 1536f, 264f, Reference, 0f, 0f, 2048f, 1536f);
        foreach (
            var (metrics, row) in new[]
            {
                (square, true),
                (Metrics("2560x1600@420"), false),
                (Metrics("2400x1080@420"), false),
            }
        )
        foreach (var gear in Gears(metrics))
        {
            Assert.Equal(
                TouchHudLayout.ShortcutBelow(metrics, gear, 0),
                TouchHudLayout.Shortcut(metrics, gear, 0, inRun: false)
            );
            Assert.Equal(
                TouchHudLayout.ShortcutBelow(metrics, gear, 1),
                TouchHudLayout.Shortcut(metrics, gear, 1, inRun: false)
            );
            for (var index = 0; index < 2; index++)
                Assert.Equal(
                    row
                        ? TouchHudLayout.ShortcutInRow(metrics, gear, index)
                        : TouchHudLayout.ShortcutBelow(metrics, gear, index),
                    TouchHudLayout.Shortcut(metrics, gear, index, inRun: true)
                );
        }
    }

    internal static TouchRect[] Gears(TouchMetrics metrics)
    {
        var safe = metrics.SafeArea;
        var large = metrics.MinTarget * 1.5f;
        return
        [
            new TouchRect(safe.Right - 80, safe.Top + 20, 60, 60),
            new TouchRect(safe.Right - large - 20, safe.Top + 20, large, large),
        ];
    }

    private static void AssertFitsShortcut(TouchMetrics metrics, TouchRect gear, TouchRect target)
    {
        Assert.True(target.Height >= metrics.MinTarget && target.Width >= metrics.MinTarget);
        Assert.True(target.Width >= gear.Width && target.Height >= gear.Height);
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void Clock_follows_the_vault_wherever_the_board_puts_it(string name)
    {
        var metrics = Metrics(name);
        var bank = Bank(metrics);
        var vault = new TouchRect(bank.Left + 30, bank.Top - 40, bank.Width - 60, bank.Height - 20);
        Assert.True(TouchHudLayout.FitsBesideVault(metrics, vault));
        var clock = TouchHudLayout.Playback(metrics, vault);
        Assert.True(metrics.SafeArea.Contains(clock.Panel));
        Assert.Equal(vault.Right + metrics.Dp(4), clock.Panel.Left, 0.01f);
        Assert.Equal(Math.Max(vault.Top, metrics.SafeArea.Top), clock.Panel.Top, 0.01f);
        Assert.Equal(Math.Min(vault.Bottom, metrics.SafeArea.Bottom), clock.Panel.Bottom, 0.01f);
        Assert.False(clock.Row);
    }

    // The emulator's nearly square display scales the board by width,
    // leaving the band below the vault.
    [Fact]
    public void Clock_sits_under_the_vault_on_a_nearly_square_screen()
    {
        var metrics = TouchMetrics.From(2480f, 2248f, 420f, Reference, 0f, 0f, 2480f, 2248f);
        var safe = metrics.SafeArea;
        var vault = new TouchRect(875f, 735f, 163f, 163f);
        Assert.True(TouchHudLayout.FitsBesideVault(metrics, vault));
        var clock = TouchHudLayout.Playback(metrics, vault);
        Assert.True(safe.Contains(clock.Panel));
        Assert.False(clock.Panel.Overlaps(vault));
        Assert.True(clock.Panel.Top >= vault.Bottom);
        Assert.Equal(vault.CenterX, clock.Panel.CenterX, 0.01f);
        Assert.True(clock.Row);
        Assert.True(clock.Panel.Height <= metrics.Dp(TouchHudLayout.RowHeightDp) + 0.01f);
        Assert.True(clock.Panel.Contains(clock.Time) && clock.Panel.Contains(clock.Controls));
        Assert.True(clock.Time.Right <= clock.Controls.Left + 0.01f);
        foreach (var target in new[] { clock.Speed, clock.Pause })
        {
            Assert.True(safe.Contains(target));
            Assert.True(target.Width >= metrics.MinTarget && target.Height >= metrics.MinTarget);
            Assert.True(target.Top <= clock.Controls.Top && target.Bottom >= clock.Controls.Bottom);
        }
        Assert.Equal(clock.Speed.Right, clock.Pause.Left, 0.01f);
        Assert.Equal(clock.Controls.CenterX, clock.Speed.Right, 0.01f);
    }

    [Fact]
    public void Clock_sits_in_the_band_above_a_lowered_board()
    {
        var metrics = TouchMetrics.From(2480f, 2248f, 420f, Reference, 0f, 0f, 2480f, 2248f);
        var safe = metrics.SafeArea;
        var vault = new TouchRect(985f, 880f, 180f, 180f);
        const float boardTop = 190f;
        var clock = TouchHudLayout.Playback(metrics, vault, boardTop);
        Assert.True(clock.Row);
        Assert.True(safe.Contains(clock.Panel));
        Assert.True(clock.Panel.Bottom <= boardTop);
        Assert.Equal(metrics.CanvasWidth / 2, clock.Panel.CenterX, 0.01f);
        foreach (var target in new[] { clock.Speed, clock.Pause })
        {
            Assert.True(safe.Contains(target));
            Assert.True(target.Width >= metrics.MinTarget && target.Height >= metrics.MinTarget);
            Assert.True(target.Bottom <= boardTop);
        }
        Assert.Equal(clock.Speed.Right, clock.Pause.Left, 0.01f);
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void Full_run_replay_hud_fits_safe_area_and_clears_settings_exit_bar(string name)
    {
        var metrics = Metrics(name);
        var safe = metrics.SafeArea;
        foreach (var gear in Gears(metrics))
        {
            var vault = Bank(metrics);
            var clock = TouchHudLayout.Playback(metrics, vault);
            var anchored = TouchHudLayout.FullRunReplay(metrics, gear, clock.Panel, vault);
            CheckReplayRows(metrics, anchored, clock.Panel);
            foreach (var area in new[] { anchored.Plaque, anchored.Action, anchored.Drawer })
            {
                Assert.False(area.Overlaps(vault));
                Assert.False(area.Overlaps(gear));
                Assert.False(area.Overlaps(anchored.ExitButton));
            }
            Assert.True(anchored.ExitAnchoredToGear);
            Assert.True(safe.Contains(anchored.Plaque));
            Assert.True(safe.Contains(anchored.Drawer));
            Assert.True(safe.Contains(anchored.ExitButton));
            Assert.True(
                anchored.Plaque.Width <= metrics.Dp(TouchHudLayout.FullRunPlaqueMaxWidthDp) + 0.01f
            );
            Assert.True(anchored.Plaque.Height >= metrics.MinTarget);
            Assert.True(anchored.ExitButton.Width >= metrics.MinTarget);
            Assert.True(anchored.ExitButton.Height >= metrics.MinTarget);
            Assert.False(anchored.ExitButton.Overlaps(gear));
            Assert.False(anchored.Plaque.Overlaps(anchored.ExitButton));
            Assert.False(anchored.Plaque.Overlaps(gear));
            Assert.Equal(safe.Bottom, anchored.Plaque.Bottom, .01f);
            Assert.True(anchored.Plaque.Right < clock.Panel.Left);
            foreach (var target in new[] { clock.Panel, clock.Speed, clock.Pause })
            {
                Assert.True(safe.Contains(target));
                Assert.False(anchored.Plaque.Overlaps(target));
                Assert.False(anchored.Drawer.Overlaps(target));
            }
            Assert.True(anchored.Drawer.Bottom < anchored.Plaque.Top);
            Assert.True(anchored.Plaque.Width >= metrics.Dp(390));
            Assert.Equal(anchored.Plaque.Left, anchored.Drawer.Left, 0.01f);
            Assert.Equal(anchored.Plaque.Width, anchored.Drawer.Width, 0.01f);
        }

        var fallback = TouchHudLayout.FullRunReplay(metrics, null, null);
        Assert.False(fallback.ExitAnchoredToGear);
        Assert.True(safe.Contains(fallback.Plaque));
        Assert.True(safe.Contains(fallback.Drawer));
        Assert.True(safe.Contains(fallback.ExitButton));
        Assert.True(fallback.ExitButton.Width >= metrics.MinTarget);
        Assert.True(fallback.ExitButton.Height >= metrics.MinTarget);
        Assert.False(fallback.Plaque.Overlaps(fallback.ExitButton));
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void ReplayWithoutAVaultLeavesRoomForTheClockAndBothHitTargets(string name)
    {
        var metrics = Metrics(name);
        var clock = TouchHudLayout.FullRunClock(metrics);
        var hud = TouchHudLayout.FullRunReplay(metrics, null, clock.Panel);
        CheckReplayRows(metrics, hud, clock.Panel);
        Assert.True(hud.Plaque.Left > clock.Panel.Right);
        Assert.Equal(clock.Panel.Bottom, hud.Plaque.Bottom, .01f);
        Assert.True(hud.Plaque.Width >= metrics.Dp(390) - .01f);
        Assert.True(metrics.SafeArea.Contains(hud.Plaque));
        Assert.True(metrics.SafeArea.Contains(hud.Drawer));
        foreach (var target in new[] { clock.Speed, clock.Pause })
        {
            Assert.True(metrics.SafeArea.Contains(target));
            Assert.True(target.Width >= metrics.MinTarget && target.Height >= metrics.MinTarget);
            Assert.False(hud.Plaque.Overlaps(target));
        }
    }

    private static void CheckReplayRows(
        TouchMetrics metrics,
        FullRunReplayHudLayout hud,
        TouchRect clock
    )
    {
        var plaque = hud.Plaque;
        foreach (var area in new[] { plaque, hud.Action, hud.Drawer })
        {
            Assert.True(metrics.SafeArea.Contains(area));
            Assert.Equal(plaque.Left, area.Left);
            Assert.Equal(plaque.Right, area.Right);
            Assert.False(area.Overlaps(clock));
        }
        Assert.True(hud.Action.Height >= metrics.MinTarget);
        Assert.Equal(hud.Drawer.Bottom, hud.Action.Bottom, .01f);
        Assert.True(hud.Action.Bottom < plaque.Top);
        Assert.True(hud.Drawer.Height >= metrics.MinTarget);
        var row = TouchHudLayout.FullRunRow(metrics, plaque);
        var bounds = plaque with { Left = 0, Top = 0 };
        foreach (var target in new[] { row.Toggle, row.Previous, row.Next })
        {
            Assert.True(bounds.Contains(target));
            Assert.True(target.Width >= metrics.MinTarget && target.Height >= metrics.MinTarget);
        }
        Assert.True(row.Progress.Width > 0);
        Assert.True(row.Toggle.Right < row.Progress.Left);
        Assert.True(row.Progress.Right < row.Count.Left);
        Assert.True(row.Count.Right < row.Previous.Left);
        Assert.True(row.Previous.Right < row.Next.Left);
    }

    [Theory]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    [InlineData(1440, 900)]
    [InlineData(1200, 900)]
    [InlineData(3440, 1440)]
    public void TouchReplayKeepsBothRowsAlignedAroundACenteredClock(float width, float height)
    {
        var metrics = TouchMetrics.From(width, height, 160, height, 0, 0, width, height);
        var clock = new TouchRect(width / 2 - 110, height - 48, 220, 48);
        var hud = TouchHudLayout.FullRunReplay(metrics, null, clock);
        CheckReplayRows(metrics, hud, clock);
        Assert.Equal(clock.Bottom, hud.Plaque.Bottom);
        Assert.True(clock.Right < hud.Plaque.Left);
    }

    [Theory]
    [InlineData(1600, true)]
    [InlineData(720, false)]
    public void CenteredClockStaysPutAndNarrowScreensStackWithoutShrinkingTargets(
        float width,
        bool fits
    )
    {
        var metrics = TouchMetrics.From(width, 400, 160, 400, 0, 0, width, 400);
        var clock = new TouchRect(width / 2 - 100, 348, 200, 52);
        var hud = TouchHudLayout.FullRunReplay(metrics, null, clock);
        CheckReplayRows(metrics, hud, clock);
        Assert.Equal(fits, hud.Plaque.Left > clock.Right);
        if (!fits)
            Assert.True(hud.Plaque.Bottom < clock.Top);
        Assert.Equal(hud.Plaque.Width, hud.Drawer.Width);
        Assert.True(hud.Drawer.Bottom < hud.Plaque.Top);
        foreach (var area in new[] { hud.Plaque, hud.Drawer })
        {
            Assert.True(metrics.SafeArea.Contains(area));
            Assert.True(area.Height >= metrics.MinTarget);
            Assert.False(area.Overlaps(clock));
        }
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void No_clock_beside_a_vault_read_it_cannot_sit_beside(string name)
    {
        var metrics = Metrics(name);
        var bank = Bank(metrics);
        foreach (
            var read in new[]
            {
                bank with
                {
                    Top = metrics.CanvasHeight - 10,
                },
                bank with
                {
                    Left = 10,
                },
                bank with
                {
                    Height = metrics.MinTarget / 2,
                },
                bank with
                {
                    Width = float.NaN,
                },
            }
        )
            Assert.False(TouchHudLayout.FitsBesideVault(metrics, read));
    }

    [Fact]
    public void FullRunHudKeyChangesOnlyWithTheScreenOrAWholePixelOfAnAnchor()
    {
        TouchRect gear = new(1801.4f, 22.6f, 96.2f, 48.2f);
        TouchRect vault = new(1500, 900, 200, 120);
        var key = FullRunReplayHudKey.Create("landscape", gear, vault);
        Assert.Equal(
            key,
            FullRunReplayHudKey.Create("landscape", new(1801.2f, 23.4f, 96.4f, 47.8f), vault)
        );
        Assert.NotEqual(key, FullRunReplayHudKey.Create("portrait", gear, vault));
        Assert.NotEqual(key, FullRunReplayHudKey.Create("landscape", null, vault));
        Assert.NotEqual(key, FullRunReplayHudKey.Create("landscape", gear, null));
        // A quarter turn swaps the sides around the same corner.
        Assert.NotEqual(
            key,
            FullRunReplayHudKey.Create(
                "landscape",
                gear with
                {
                    Width = gear.Height,
                    Height = gear.Width,
                },
                vault
            )
        );
        Assert.NotEqual(
            FullRunReplayHudKey.Create("landscape", gear, null),
            FullRunReplayHudKey.Create("landscape", null, gear)
        );
        // A missing anchor is not one measured at the origin.
        Assert.NotEqual(
            FullRunReplayHudKey.Create("landscape", null, null),
            FullRunReplayHudKey.Create("landscape", new(0, 0, 0, 0), null)
        );
    }
}
