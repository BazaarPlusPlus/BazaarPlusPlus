#nullable enable
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Mobile.Previews;
using Xunit;

namespace AndroidHost.Tests;

public sealed class TouchTooltipPositionTests
{
    [Fact]
    public void Released_event_tap_beats_stale_anchor_until_next_selection()
    {
        var tap = new TooltipTap();
        Assert.True(double.IsNaN(tap.Recent(0)));
        tap.Record(2180, 1);
        var opening = tap.Recent(1.12);
        tap.Record(300, 2); // scroll on the mirrored panel, no new show
        Assert.Equal(2180, TooltipTap.Resolve(opening, 980));
        Assert.Equal(2180, TooltipTap.Resolve(opening, double.NaN));
        Assert.True(double.IsNaN(tap.Recent(2.4)));
        tap.Record(1000, 3);
        Assert.Equal(1000, TooltipTap.Resolve(tap.Recent(3.1), 2180));
        Assert.Equal(2180, TooltipTap.Resolve(tap.Recent(4), 2180));
    }

    [Theory]
    [InlineData(false, 3744, 3077, 3374, false)]
    [InlineData(true, 3744, 3077, 3374, false)]
    [InlineData(true, 608, -59, 238, false)]
    [InlineData(true, 669, 2, 299, true)]
    [InlineData(true, 600, 3120, 3280, false)]
    [InlineData(false, 2600, 3120, 3280, false)]
    [InlineData(true, 600, 2000, 2160, false)]
    [InlineData(true, 2600, 20, 180, false)]
    [InlineData(true, 600, 20, 180, true)]
    [InlineData(false, 2600, 2000, 2160, true)]
    public void Clock_waits_for_the_column_and_full_bounds(
        bool left,
        int column,
        int min,
        int max,
        bool ready
    )
    {
        Assert.Equal(ready, TouchTooltipPosition.ClockReady(left, column, min, max, 3200));
    }

    [Theory]
    [InlineData(2130, 1329, true)]
    [InlineData(1100, 2431, false)]
    public void Variant_picker_keeps_the_locked_selection(double original, double picker, bool left)
    {
        var x = TooltipTap.Resolve(original, picker);
        Assert.Equal(left, TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Auto, x, 3200));
        Assert.Equal(picker, TooltipTap.Resolve(double.NaN, picker));
    }

    [Fact]
    public void Raised_card_centers_in_free_space()
    {
        Assert.Equal(2206, TouchTooltipPosition.LockCenter(true, 3200, 1088, 124));
        Assert.Equal(1056, TouchTooltipPosition.LockCenter(false, 3200, 1088, 0));
        Assert.True(double.IsNaN(TouchTooltipPosition.LockCenter(true, 1088, 1088, 0)));
    }

    [Theory]
    [InlineData(1900, 2206)]
    [InlineData(1420, 1056)]
    [InlineData(2700, 2206)]
    public void Flight_reaches_center_without_a_second_move(double start, double end)
    {
        double At(double frame) => TouchTooltipPosition.FlightPosition(start, end, frame, 20);
        Assert.Equal(start, At(0));
        Assert.Equal((start + end) / 2, At(10));
        for (var frame = 1; frame <= 20; frame++)
            Assert.True(Math.Abs(At(frame) - end) <= Math.Abs(At(frame - 1) - end));
        Assert.True(Math.Abs(At(19) - end) < 4);
        Assert.Equal(end, At(20));
        Assert.Equal(end, At(21));
        Assert.Equal(end, TouchTooltipPosition.FlightPosition(start, end, 0, 0));
    }

    [Fact]
    public void Both_axes_stay_on_the_line_to_the_free_center()
    {
        for (var frame = 0; frame <= 20; frame++)
        {
            var x = TouchTooltipPosition.FlightPosition(2500, 2206, frame, 20);
            var y = TouchTooltipPosition.FlightPosition(500, 1068, frame, 20);
            Assert.Equal((x - 2500) / -294, (y - 500) / 568, 10);
        }
    }

    [Theory]
    [InlineData(1588, 1600, false)]
    [InlineData(1608, 1600, false)]
    [InlineData(1437, 1599, false)]
    [InlineData(1737, 1601, false)]
    [InlineData(1846, 1850, true)]
    [InlineData(2200, 1600, true)]
    public void Event_center_decides_the_side(double tap, double center, bool left)
    {
        var x = TooltipTap.SelectionX(tap, center, 3200);
        Assert.Equal(left, TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Auto, x, 3200));
    }

    private const double ScreenWidth = 1080;

    [Fact]
    public void Auto_keeps_the_native_right_column_while_the_tap_is_on_the_left_half()
    {
        // Tapped card at 20% / 49% of the width: the right-pinned column is not in the way.
        Assert.False(Docks(TooltipPositionPreset.Auto, 0.2));
        Assert.False(Docks(TooltipPositionPreset.Auto, 0.49));
    }

    [Fact]
    public void Auto_mirrors_the_column_once_the_tap_reaches_the_middle_or_the_right_half()
    {
        // Four or more encounter choices fill the width, so the middle column is covered too.
        Assert.True(Docks(TooltipPositionPreset.Auto, 0.5));
        Assert.True(Docks(TooltipPositionPreset.Auto, 0.62));
        Assert.True(Docks(TooltipPositionPreset.Auto, 0.9));
    }

    [Fact]
    public void Auto_picks_the_half_the_card_is_not_in()
    {
        // The card is the anchor, wherever the game currently draws it: a card on the left half
        // keeps the native right edge, a card on the right half mirrors the column. Overlap is not
        // a third state -- a column already on the left that covers a card parked there has to
        // come back right, so it can never be a reason to stay left.
        Assert.False(Docks(TooltipPositionPreset.Auto, 0.3));
        Assert.True(Docks(TooltipPositionPreset.Auto, 0.7));
    }

    [Fact]
    public void An_explicit_preset_ignores_where_the_tap_landed()
    {
        Assert.False(Docks(TooltipPositionPreset.Right, 0.9));
        Assert.False(Docks(TooltipPositionPreset.Right, 0.1));
        Assert.True(Docks(TooltipPositionPreset.Left, 0.1));
        Assert.True(Docks(TooltipPositionPreset.Left, 0.9));
    }

    [Fact]
    public void An_unknown_tap_position_keeps_the_native_column()
    {
        // Without the tapped transform there is no way to tell, so the game default stays.
        Assert.False(
            TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Auto, double.NaN, ScreenWidth)
        );
        Assert.False(
            TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Right, double.NaN, ScreenWidth)
        );
        Assert.True(
            TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Left, double.NaN, ScreenWidth)
        );
    }

    [Fact]
    public void A_zero_screen_width_never_moves_the_panel()
    {
        // Before the first layout pass Screen.width is 0; mirroring then would park the column
        // off screen for a frame.
        Assert.False(TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Auto, 0d, 0d));
    }

    [Fact]
    public void The_setting_defaults_to_auto_docking()
    {
        var setting = TouchTooltipPosition.Bind(new MemoryStore());

        Assert.Equal(TooltipPositionPreset.Auto, setting.Value);
        // Auto with a right-side tap mirrors the column, which is the behaviour players asked for.
        Assert.True(TouchTooltipPosition.DocksLeft(setting.Value, 900d, ScreenWidth));
        // Auto with a left-side tap leaves the native column alone.
        Assert.False(TouchTooltipPosition.DocksLeft(setting.Value, 120d, ScreenWidth));
    }

    [Fact]
    public void Changing_the_setting_changes_the_applied_dock()
    {
        var setting = TouchTooltipPosition.Bind(new MemoryStore());

        setting.Value = TooltipPositionPreset.Right;

        Assert.False(TouchTooltipPosition.DocksLeft(setting.Value, 900d, ScreenWidth));

        setting.Value = TooltipPositionPreset.Left;

        Assert.True(TouchTooltipPosition.DocksLeft(setting.Value, 60d, ScreenWidth));
    }

    private static bool Docks(TooltipPositionPreset preset, double fraction) =>
        TouchTooltipPosition.DocksLeft(preset, fraction * ScreenWidth, ScreenWidth);

    [Fact]
    public void MirrorDelta_moves_a_right_edge_column_to_the_same_margin_on_the_left()
    {
        // A 480px column with a 24px right margin: the mirror is a 24px left margin.
        var delta = TouchTooltipPosition.MirrorDelta(ScreenWidth, 576, 1056);

        Assert.Equal(24 - 576, delta, 3);
    }

    [Fact]
    public void MirrorDelta_is_zero_when_the_column_is_already_on_the_left_half()
    {
        // The game itself put it on the left; mirroring it again would push it off screen.
        Assert.Equal(0, TouchTooltipPosition.MirrorDelta(ScreenWidth, 24, 504));
    }

    [Fact]
    public void MirrorDelta_is_zero_for_an_empty_screen_or_an_inverted_rect()
    {
        Assert.Equal(0, TouchTooltipPosition.MirrorDelta(0, 576, 1056));
        Assert.Equal(0, TouchTooltipPosition.MirrorDelta(ScreenWidth, 900, 600));
    }

    [Fact]
    public void MirrorDelta_never_asks_for_a_sub_pixel_move()
    {
        // A column already at the left margin produces no write at all, so repeat passes are cheap.
        Assert.Equal(0, TouchTooltipPosition.MirrorDelta(ScreenWidth, 24.4, 1056));
    }

    [Fact]
    public void SolveProbes_uses_an_axis_aligned_response_directly()
    {
        // A column whose plane matches the screen: one probe moves it horizontally, one vertically.
        var (a, b) = TouchTooltipPosition.SolveProbes(100, 0, 0, 100, -300);

        Assert.Equal(-3, a, 6);
        Assert.Equal(0, b, 6);
    }

    [Fact]
    public void SolveProbes_cancels_the_vertical_response_of_a_tilted_plane()
    {
        // The regression this guards: a probe along local +X also dragged the column downwards by
        // 40px, which is what put the mirrored column below-right instead of straight left.
        var (a, b) = TouchTooltipPosition.SolveProbes(100, -40, 40, 100, -300);

        var movedX = a * 100 + b * 40;
        var movedY = a * -40 + b * 100;
        Assert.Equal(-300, movedX, 6);
        Assert.Equal(0, movedY, 6);
    }

    [Fact]
    public void SolveProbes_falls_back_to_the_sideways_probe_when_both_probes_agree()
    {
        // Collinear responses carry no vertical information, so the stronger sideways probe is used
        // alone rather than a huge pair of factors that cancel each other out.
        var (a, b) = TouchTooltipPosition.SolveProbes(100, 0, 200, 0, -300);

        Assert.Equal(-300, a * 100 + b * 200, 6);
        Assert.True(a == 0 || b == 0);
    }

    [Fact]
    public void SolveProbes_refuses_a_column_that_did_not_move()
    {
        // A read-only or clamped column reports no response at all; writing an offset for it would
        // be pure guesswork, so nothing is asked for.
        Assert.Equal((0d, 0d), TouchTooltipPosition.SolveProbes(0, 0, 0, 0, -300));
    }

    [Fact]
    public void SolveProbes_refuses_non_finite_measurements()
    {
        Assert.Equal((0d, 0d), TouchTooltipPosition.SolveProbes(double.NaN, 0, 0, 100, -300));
        Assert.Equal(
            (0d, 0d),
            TouchTooltipPosition.SolveProbes(100, 0, 0, 100, double.PositiveInfinity)
        );
    }

    [Fact]
    public void DockInsetPixels_uses_the_measured_overhang_when_it_beats_the_floor()
    {
        // A ring hanging 30px out on a 1080 wide screen: the floor (21.6) is smaller, so the
        // measurement wins and the ring is fully visible.
        Assert.Equal(32, TouchTooltipPosition.DockInsetPixels(32, ScreenWidth, 0.02, 0.12), 3);
    }

    [Fact]
    public void DockInsetPixels_keeps_a_floor_when_nothing_measures_yet()
    {
        // Content that has not been laid out yet measures nothing; a flush column is still the one
        // place where that is visible, so a small margin is kept.
        Assert.Equal(
            ScreenWidth * 0.02,
            TouchTooltipPosition.DockInsetPixels(0, ScreenWidth, 0.02, 0.12),
            3
        );
    }

    [Fact]
    public void DockInsetPixels_stays_under_the_ceiling()
    {
        Assert.Equal(
            ScreenWidth * 0.12,
            TouchTooltipPosition.DockInsetPixels(4000, ScreenWidth, 0.02, 0.12),
            3
        );
    }

    [Fact]
    public void DockInsetPixels_is_zero_without_a_screen()
    {
        Assert.Equal(0, TouchTooltipPosition.DockInsetPixels(20, 0, 0.02, 0.12), 3);
        Assert.Equal(
            0,
            TouchTooltipPosition.DockInsetPixels(double.NaN, ScreenWidth, 0.02, 0.12),
            3
        );
    }

    private sealed class MemoryStore : IBppSettingsStore
    {
        private readonly Dictionary<(string, string), object> _bound = new();

        public ISetting<T> Bind<T>(
            string section,
            string key,
            T defaultValue,
            string description,
            SettingRange<T>? acceptableRange = null
        )
            where T : IComparable
        {
            var setting = new Setting<T> { Value = defaultValue };
            _bound[(section, key)] = setting;
            return setting;
        }

        public ISetting<bool> Bool(string section, string key) =>
            (ISetting<bool>)_bound[(section, key)];

        public ISetting<int> Int(string section, string key) =>
            (ISetting<int>)_bound[(section, key)];

        private sealed class Setting<T> : ISetting<T>
        {
            public T Value { get; set; } = default!;
        }
    }

    [Fact]
    public void Monster_board_refinements_keep_the_original_horizontal_home()
    {
        var shift = default(MonsterBoardShift).Move(-100, 350);
        shift = shift.Move(350, 360);
        Assert.True(shift.Owns(360));
        Assert.Equal(-100, shift.HomeX);
    }

    [Fact]
    public void Monster_board_does_not_restore_over_a_native_relayout()
    {
        var shift = default(MonsterBoardShift).Move(10, 300);
        Assert.False(shift.Owns(25));
        Assert.Equal(25, shift.Move(25, 310).HomeX);
    }

    [Theory]
    [InlineData(true, 3200, 2136, 1060, 120)]
    [InlineData(false, 3200, 2136, 1060, 0)]
    [InlineData(true, 2400, 1080, 780, 40)]
    public void Monster_portrait_clears_the_right_hud_and_item_row(
        bool left,
        double width,
        double height,
        double column,
        double inset
    )
    {
        var center = TouchTooltipPosition.LockCenter(left, width, column, inset);
        var free = width - column - inset;
        var portrait = TouchTooltipPosition.MonsterCenter(center, free, height);
        Assert.InRange(portrait.X, center - free * .15, center - free * .05);
        Assert.InRange(portrait.Y, height * .60, height * .68);
    }

    [Fact]
    public void Variant_panel_and_screen_changes_remeasure_immediately()
    {
        var pace = new MirrorLayoutPace();
        var input = new MirrorInput(default, default, 1, 0, 2400, 1080);
        Assert.True(pace.Measure(input, false));
        Assert.False(pace.Measure(input, false));
        input = input with { Panel = 5 };
        Assert.True(pace.Measure(input, false));
        Assert.True(pace.Measure(input with { Height = 1200 }, false));
    }
}
