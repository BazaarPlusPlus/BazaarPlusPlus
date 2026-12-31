#nullable enable
using BazaarPlusPlus.Core.Ui;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class ScreenFillTests
{
    [Theory]
    [InlineData(2400, 1080)] // 20:9
    [InlineData(1920, 1080)] // 16:9
    [InlineData(2560, 1600)] // 16:10
    public void A_screen_16_10_or_wider_is_left_as_the_game_draws_it(int width, int height)
    {
        var aspect = ScreenFill.Aspect(width, height);
        Assert.False(ScreenFill.Fills(aspect));
        Assert.False(ScreenFill.GathersHudAbove(aspect));
        Assert.Equal(60f, ScreenFill.WidenedFieldOfView(60f, aspect));
        Assert.Equal(0.7f, ScreenFill.GameCanvasMatch(aspect, 0.7f));
    }

    [Theory]
    [InlineData(2400, 1600, false)] // 3:2: the board keeps the 16:10 framing
    [InlineData(2560, 1920, true)] // 4:3
    [InlineData(2266, 1488, false)] // about 1.52:1
    [InlineData(2420, 1668, false)] // about 1.45:1
    [InlineData(2752, 2064, true)] // 4:3 at another size
    [InlineData(2480, 2248, true)] // the foldable's inner display
    public void Only_a_screen_near_4_3_or_squarer_gathers_the_hud_above_the_board(
        int width,
        int height,
        bool above
    )
    {
        var aspect = ScreenFill.Aspect(width, height);
        Assert.True(ScreenFill.Fills(aspect));
        Assert.Equal(above, ScreenFill.GathersHudAbove(aspect));
    }

    [Fact]
    public void The_band_starts_below_about_1_36_to_1()
    {
        Assert.True(ScreenFill.GathersHudAbove(1.35f));
        Assert.False(ScreenFill.GathersHudAbove(1.37f));
        Assert.False(ScreenFill.GathersHudAbove(0f));
    }

    [Theory]
    [InlineData(2400, 1600)]
    [InlineData(2560, 1920)]
    [InlineData(2480, 2248)]
    public void A_narrow_screen_shows_at_least_the_16_10_width_of_the_board_or_a_zoom_of_it(
        int width,
        int height
    )
    {
        const float fieldOfView = 30f;
        var aspect = ScreenFill.Aspect(width, height);
        var widened = ScreenFill.WidenedFieldOfView(fieldOfView, aspect);
        var horizontal = Math.Tan(widened * Math.PI / 360) * aspect;
        var reference = Math.Tan(fieldOfView * Math.PI / 360) * ScreenFill.ReferenceAspect;
        Assert.True(widened > fieldOfView);
        if (ScreenFill.GathersHudAbove(aspect))
            Assert.InRange(horizontal / reference, 1 / 1.3 - 1e-4, 1.0);
        else
            Assert.Equal(1.0, horizontal / reference, 4);
    }

    [Fact]
    public void Near_4_3_the_band_sets_the_stretch()
    {
        var aspect = 4f / 3f;
        var widened = ScreenFill.WidenedFieldOfView(30f, aspect);
        Assert.Equal(1.12, ScreenFill.ViewStretch(30f, widened), 4);
    }

    [Fact]
    public void An_unchanged_lens_has_no_stretch()
    {
        Assert.Equal(1f, ScreenFill.ViewStretch(30f, 30f), 5);
        Assert.Equal(1f, ScreenFill.ViewStretch(0f, 30f));
    }

    [Fact]
    public void The_board_drops_to_a_margin_above_the_safe_bottom()
    {
        var drop = ScreenFill.BoardDrop(1536f, 20f, vaultBottomFromTop: 1300f);
        Assert.Equal(1536f - 20f - 1536f * 0.012f - 1300f, drop, 3);
        Assert.True(ScreenFill.BoardDrop(1536f, 0f, vaultBottomFromTop: 1530f) < 0f);
    }

    [Fact]
    public void A_pixel_spans_the_view_height_over_the_screen_height()
    {
        Assert.Equal(20f / 1000f, ScreenFill.WorldUnitsPerPixel(10f, 90f, 1000f), 5);
        Assert.Equal(0f, ScreenFill.WorldUnitsPerPixel(10f, 90f, 0f));
    }

    [Fact]
    public void The_board_corner_mirrors_the_vault_through_its_centre()
    {
        var (x, y) = ScreenFill.BoardTopLeft(
            1000f,
            700f,
            vaultRight: 1700f,
            vaultBottomFromTop: 1300f
        );
        Assert.Equal(300f, x);
        Assert.Equal(100f, y);
    }

    [Fact]
    public void The_day_clock_shrinks_into_the_band_left_aligned_with_the_board()
    {
        var clock = new ScreenBox(XMin: 40f, YMin: 1100f, Width: 200f, Height: 250f);
        var placement = ScreenFill.PlaceDayClock(
            1536f,
            safeAreaXMin: 0f,
            safeAreaYMax: 1536f,
            boardLeft: 400f,
            boardTopFromTop: 300f,
            clock,
            pivotX: clock.CenterX,
            pivotY: clock.CenterY
        );
        Assert.NotNull(placement);
        Assert.Equal(0.8f, placement!.Value.Scale, 4);
        Assert.Equal(400f + 200f * 0.8f / 2f, placement.Value.PivotX, 3);
        Assert.Equal(1536f - 300f + 150f, placement.Value.PivotY, 3);
    }

    [Fact]
    public void A_band_too_short_leaves_the_clock_where_the_game_put_it()
    {
        var clock = new ScreenBox(40f, 1100f, 200f, 250f);
        Assert.Null(ScreenFill.PlaceDayClock(1536f, 0f, 1536f, 400f, 100f, clock, 140f, 1225f));
    }

    [Theory]
    [InlineData(2480, 2248)] // OPPO Find N6, inner display
    [InlineData(2176, 1812)]
    [InlineData(2560, 1920)] // 4:3
    [InlineData(2400, 1600)] // 3:2
    public void A_narrow_screen_gets_a_canvas_as_wide_as_16_10(int width, int height)
    {
        var match = ScreenFill.CanvasMatch((float)width / height);
        var scale = Math.Exp(
            (1 - match) * Math.Log(width / 3840.0) + match * Math.Log(height / 2160.0)
        );
        Assert.InRange(match, 0f, 1f);
        Assert.Equal(2160.0 * 16 / 10, width / scale, 0);
    }

    [Fact]
    public void At_16_10_the_canvas_follows_the_height_as_the_game_set_it()
    {
        Assert.Equal(1f, ScreenFill.CanvasMatch(16f / 10f), 3);
    }

    [Theory]
    [InlineData(3840f, 2160f, 1f, "MainCanvas", true)]
    [InlineData(3840f, 2160f, 1f, "Tooltip_Mobile_P", false)]
    [InlineData(3840f, 2160f, 0.5f, "MainCanvas", false)]
    [InlineData(1920f, 1080f, 1f, "BPP.Overlay", false)]
    public void Screen_fill_takes_only_the_game_canvases_that_follow_the_height(
        float width,
        float height,
        float match,
        string name,
        bool taken
    ) => Assert.Equal(taken, ScreenFill.TakesCanvas(width, height, match, name));

    [Fact]
    public void Canvas_cadence_applies_on_first_frame_settles_then_returns_to_steady_interval()
    {
        var cadence = new ScreenFillCanvasCadence();

        Assert.True(cadence.ShouldApply(2480, 2248, 10f, out var reset));
        Assert.True(reset);

        Assert.False(cadence.ShouldApply(2480, 2248, 10.05f, out reset));
        Assert.False(reset);

        Assert.True(cadence.ShouldApply(2480, 2248, 10.15f, out reset));
        Assert.True(reset);

        // After the 2s settle window expires, steady state keeps the exact 30-frame cadence without
        // resetting the host probe.
        var now = 12.1f;
        for (var i = 1; i < ScreenFillCanvasCadence.SteadyIntervalFrames; i++)
        {
            Assert.False(cadence.ShouldApply(2480, 2248, now, out reset));
            Assert.False(reset);
            now += 0.016f;
        }
        Assert.True(cadence.ShouldApply(2480, 2248, now, out reset));
        Assert.False(reset);
    }

    [Fact]
    public void Canvas_cadence_applies_immediately_on_resize_and_transition()
    {
        var cadence = new ScreenFillCanvasCadence();
        Assert.True(cadence.ShouldApply(2480, 2248, 0f, out _));

        // In steady state, normal frame is skipped.
        Assert.False(cadence.ShouldApply(2480, 2248, 5f, out _));

        // Viewport resize (e.g. fold/unfold) triggers immediate apply and probe reset.
        Assert.True(cadence.ShouldApply(1080, 2480, 5.016f, out var reset));
        Assert.True(reset);

        // Later in steady state, an explicit transition triggers immediate apply and fresh settle.
        Assert.False(cadence.ShouldApply(1080, 2480, 10f, out _));
        cadence.NotifyTransition(10.016f);
        Assert.True(cadence.ShouldApply(1080, 2480, 10.016f, out reset));
        Assert.True(reset);
        Assert.True(cadence.ShouldApply(1080, 2480, 10.17f, out reset));
        Assert.True(reset);
    }

    [Fact]
    public void Canvas_cadence_ignores_invalid_sizes_and_recovers_from_clock_reset()
    {
        var cadence = new ScreenFillCanvasCadence();

        Assert.False(cadence.ShouldApply(0, 2248, 1f, out var reset));
        Assert.False(reset);
        Assert.False(cadence.ShouldApply(2480, -1, 1f, out reset));
        Assert.False(reset);

        Assert.True(cadence.ShouldApply(2480, 2248, 100f, out reset));
        Assert.True(reset);

        // A backward clock jump clears stale settle windows instead of trapping them forever.
        Assert.False(cadence.ShouldApply(2480, 2248, 1f, out reset));
        Assert.False(reset);

        // Non-finite timestamps do not poison future steady ticks.
        cadence.NotifyTransition(float.NaN);
        Assert.True(cadence.ShouldApply(2480, 2248, float.NaN, out reset));
        Assert.True(reset);
        Assert.False(cadence.ShouldApply(2480, 2248, 2f, out reset));
    }
}
