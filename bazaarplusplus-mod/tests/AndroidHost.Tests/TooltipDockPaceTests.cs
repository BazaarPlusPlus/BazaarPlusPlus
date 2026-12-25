#nullable enable
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Mobile.Previews;
using Xunit;

namespace AndroidHost.Tests;

/// <summary>
/// The position safety net must stay cheap: these tests pin how often a frame actually reaches the
/// native read, because that is the whole reason the pace exists.
/// </summary>
public sealed class TooltipDockPaceTests
{
    [Fact]
    public void A_settled_panel_is_only_checked_on_the_slow_poll()
    {
        var pace = new TooltipDockPace();
        var polls = 0;
        for (var frame = 0; frame < TooltipDockPace.PollEveryFrames * 4; frame++)
        {
            if (!pace.Advance(everyEntryHooked: true, out var poll))
                continue;
            Assert.True(poll);
            polls++;
        }

        // Four passes over sixty frames instead of sixty.
        Assert.Equal(4, polls);
    }

    [Fact]
    public void A_placement_opens_a_per_frame_window()
    {
        var pace = new TooltipDockPace();
        pace.Arm();

        for (var frame = 0; frame < TooltipDockPace.SettleFrames; frame++)
        {
            Assert.True(pace.Advance(everyEntryHooked: true, out var poll));
            Assert.False(poll);
        }

        Assert.False(pace.Settling);
        Assert.False(pace.Advance(everyEntryHooked: true, out _));
    }

    [Fact]
    public void A_window_rearmed_while_open_starts_over()
    {
        var pace = new TooltipDockPace();
        pace.Arm();
        for (var frame = 0; frame < TooltipDockPace.SettleFrames - 1; frame++)
            pace.Advance(everyEntryHooked: true, out _);
        Assert.True(pace.Settling);

        pace.Arm();
        for (var frame = 0; frame < TooltipDockPace.SettleFrames; frame++)
            Assert.True(pace.Advance(everyEntryHooked: true, out _));
        Assert.False(pace.Settling);
    }

    [Fact]
    public void A_missing_entry_point_falls_back_to_every_frame()
    {
        var pace = new TooltipDockPace();
        for (var frame = 0; frame < 120; frame++)
        {
            Assert.True(pace.Advance(everyEntryHooked: false, out var poll));
            Assert.False(poll);
        }
    }

    [Fact]
    public void Disarming_closes_the_window_immediately()
    {
        var pace = new TooltipDockPace();
        pace.Arm();
        pace.Advance(everyEntryHooked: true, out _);
        Assert.True(pace.Settling);

        pace.Disarm();
        Assert.False(pace.Settling);
        Assert.False(pace.Advance(everyEntryHooked: true, out _));
    }

    [Fact]
    public void A_fresh_pace_does_not_check_the_first_frame()
    {
        // The first tick happens before any placement was seen; only the poll cadence governs it.
        var pace = new TooltipDockPace();
        Assert.False(pace.Advance(everyEntryHooked: true, out var poll));
        Assert.False(poll);
        Assert.False(pace.Settling);
    }

    [Fact]
    public void Mirror_follows_open_animation_then_polls_settled_descendants()
    {
        var pace = new MirrorLayoutPace();
        for (int i = 0; i < 3; i++)
            Assert.True(pace.Measure(default, true));
        for (int i = 1; i < TooltipDockPace.PollEveryFrames; i++)
            Assert.False(pace.Measure(default, false));
        Assert.True(pace.Measure(default, false));
    }
}
