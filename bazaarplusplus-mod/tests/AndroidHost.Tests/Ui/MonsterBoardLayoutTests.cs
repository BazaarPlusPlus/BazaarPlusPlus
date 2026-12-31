using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Core.Mobile.Previews;
using BazaarPlusPlus.Mobile.Previews;
using Xunit;

namespace AndroidHost.Tests;

public sealed class MonsterBoardLayoutTests
{
    [Theory]
    [InlineData(528, 120, 1880, 420)]
    [InlineData(1080, 120, 1880, 508)]
    [InlineData(528, 120, 2360, 28)]
    [InlineData(528, 120, 2540, -152)]
    [InlineData(528, 540, 2388, 0)]
    public void Board_clears_the_live_column_until_the_rightmost_skill_reaches_the_margin(
        float column,
        float min,
        float max,
        float expected
    )
    {
        var delta = MonsterBoardLayout.Offset(2400, column, min, max);
        Assert.Equal(expected, delta);
        Assert.True(max + delta <= 2388);
        Assert.Equal(0, MonsterBoardLayout.Offset(2400, column, min + delta, max + delta));
    }

    [Theory]
    [InlineData(0, 528, 100, 900)]
    [InlineData(2400, float.NaN, 100, 900)]
    [InlineData(2400, 0, 100, 900)]
    [InlineData(2400, 528, float.PositiveInfinity, float.NegativeInfinity)]
    [InlineData(2400, 528, 100, float.PositiveInfinity)]
    [InlineData(2400, 528, 100, 100)]
    public void Missing_or_invalid_measurements_cannot_move_the_board(
        float width,
        float edge,
        float min,
        float max
    )
    {
        Assert.Equal(0, MonsterBoardLayout.Offset(width, edge, min, max));
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(1900, true)]
    public void A_monster_child_inherits_the_encounter_side_across_taps(double opening, bool left)
    {
        foreach (var tap in new[] { 500d, 1800, 900, 1900 })
        {
            var x = TooltipTap.BoardSelection(opening, tap, !left, 2400);
            Assert.Equal(opening, x);
            Assert.Equal(opening, TooltipTap.BoardSelection(double.NaN, opening, !left, 2400));
            Assert.Equal(
                left,
                TouchTooltipPosition.DocksLeft(
                    TooltipPositionPreset.Auto,
                    TooltipTap.BoardSelection(double.NaN, double.NaN, left, 2400),
                    2400
                )
            );
            Assert.Equal(left, TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Auto, x, 2400));
            Assert.True(TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Left, x, 2400));
            Assert.False(TouchTooltipPosition.DocksLeft(TooltipPositionPreset.Right, x, 2400));
        }
    }

    [Theory]
    [InlineData(40, 528, true)]
    [InlineData(40, 380, true)]
    [InlineData(-700, -50, false)]
    [InlineData(0, 2400, false)]
    [InlineData(2000, 2390, false)]
    [InlineData(0, 0, false)]
    [InlineData(float.NaN, 520, false)]
    public void Only_a_live_left_dock_is_a_column(float min, float max, bool expected)
    {
        Assert.Equal(expected, MonsterBoardLayout.IsLeftColumn(2400, min, max));
    }

    [Fact]
    public void A_relink_holds_the_shift_but_a_closed_board_restores_before_reuse()
    {
        Assert.False(MonsterBoardLayout.ShouldRestore(true, 0.05f));
        Assert.True(MonsterBoardLayout.ShouldRestore(true, 0.61f));
        Assert.True(MonsterBoardLayout.ShouldRestore(false, 0.01f));
    }

    [Fact]
    public void Repeated_layout_and_native_resets_do_not_accumulate_displacement()
    {
        var shift = default(MonsterBoardShift);
        var x = -100f;
        for (var i = 0; i < 100; i++)
        {
            if (i % 10 == 0)
                x = -100;
            var pixels = (x + 100) * 2;
            var delta = MonsterBoardLayout.Offset(2400, 528, 120 + pixels, 2150 + pixels);
            shift = shift.Move(x, x + delta / 2);
            x = shift.AppliedX;
            Assert.Equal(19, x);
            Assert.Equal(-100, shift.HomeX);
        }
        Assert.True(shift.Owns(x));
        Assert.False(shift.Owns(0));
    }

    [Fact]
    public void Board_remeasures_changed_column_bounds_or_card()
    {
        var pace = new MirrorLayoutPace();
        var column = new MirrorColumn(1, 2, 0, 0, 500, 900, false);
        var input = new MirrorInput(column, default, 0, 0, 2400, 1080);
        Assert.True(pace.Measure(input, false));
        Assert.False(pace.Measure(input, false));
        Assert.True(pace.Measure(input with { Primary = column with { Width = 550 } }, false));
        Assert.True(
            pace.Measure(input with { Primary = column with { Width = 550, Card = 3 } }, false)
        );
    }
}
