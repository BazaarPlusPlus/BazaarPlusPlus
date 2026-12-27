#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Ui;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class TouchVoiceSubtitleLayoutTests
{
    public static TheoryData<string> Screens
    {
        get
        {
            var screens = TouchHudLayoutTests.Screens;
            screens.Add("2048x1536@264");
            return screens;
        }
    }

    private static TouchMetrics Metrics(string name) =>
        name == "2048x1536@264"
            ? TouchMetrics.From(2048, 1536, 264, 1080, 0, 0, 2048, 1536)
            : TouchHudLayoutTests.Metrics(name);

    [Theory]
    [MemberData(nameof(Screens))]
    public void All_anchors_clear_both_shortcuts_and_the_gear_at_maximum_size(string name)
    {
        var metrics = Metrics(name);
        var safe = metrics.SafeArea;
        var gap = metrics.Dp(8);
        foreach (var gear in TouchHudLayoutTests.Gears(metrics))
        foreach (var position in Enum.GetValues<SubtitlePosition>())
        foreach (var measured in new TouchRect?[] { gear, null })
        {
            var layout = TouchVoiceSubtitleLayout.For(
                metrics,
                position,
                2.5f,
                2.5f,
                true,
                measured
            );
            var box = layout.Bounds;
            Assert.True(safe.Inset(gap).Contains(box));
            Assert.True(box.Width > 0 && box.Height > layout.EnglishFont + layout.ChineseFont);
            Assert.Equal(safe.Top + gap, box.Top, .01f);
            Assert.True(box.Right <= gear.Left - gap + .01f);
            var collection = TouchHudLayout.Shortcut(metrics, gear, 0, inRun: true);
            var builds = TouchHudLayout.Shortcut(metrics, gear, 1, inRun: true);
            var wallClockLeft = TouchHudLayout.WallClockLeft(metrics, gear);
            var rightObstacle = Math.Min(wallClockLeft, Math.Min(collection.Left, builds.Left));
            Assert.True(box.Right <= rightObstacle - gap + .01f);
            if (position == SubtitlePosition.TopCenter)
                Assert.Equal(safe.CenterX, box.CenterX, .01f);
            if (position == SubtitlePosition.TopLeft)
                Assert.Equal(safe.Left + gap, box.Left, .01f);
            if (position == SubtitlePosition.TopRight && measured != null)
                Assert.Equal(rightObstacle - gap, box.Right, .01f);
        }
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void Independent_sizes_clamp_and_only_equal_bilingual_sizes_get_compensation(string name)
    {
        var metrics = Metrics(name);
        TouchVoiceSubtitleLayout Layout(float english, float chinese, bool both) =>
            TouchVoiceSubtitleLayout.For(
                metrics,
                SubtitlePosition.TopCenter,
                english,
                chinese,
                both
            );
        var independent = Layout(1.25f, 2f, true);
        Assert.Equal(metrics.Sp(17.5f), independent.EnglishFont);
        Assert.Equal(metrics.Sp(28), independent.ChineseFont);
        Assert.Equal(metrics.Sp(14), Layout(-2, 3, true).EnglishFont);
        Assert.Equal(metrics.Sp(35), Layout(-2, 3, true).ChineseFont);
        Assert.Equal(metrics.Sp(35), Layout(2.5f, 2.5f, true).ChineseFont);
        Assert.Equal(metrics.Sp(14), Layout(1, 1, false).ChineseFont);
        Assert.Equal(metrics.Sp(14 * 1.08f), Layout(1, 1, true).ChineseFont, .01f);

        var large = Layout(2.5f, 2f, true);
        Assert.Equal(large, large.FitHeight(large.Bounds.Height, metrics.BodyText));
        var fit = large.FitHeight(large.Bounds.Height * 2, metrics.BodyText);
        Assert.Equal(metrics.Sp(17.5f), fit.EnglishFont);
        Assert.Equal(metrics.Sp(14), fit.ChineseFont);
        var floor = large.FitHeight(large.Bounds.Height * 4, metrics.BodyText);
        Assert.Equal(metrics.BodyText, floor.EnglishFont);
        Assert.Equal(metrics.BodyText, floor.ChineseFont);
    }

    [Fact]
    public void Centered_clock_above_the_board_moves_the_cue_below_its_panel()
    {
        var metrics = TouchMetrics.From(2480, 2248, 420, 1080, 0, 0, 2480, 2248);
        var clock = TouchHudLayout.Playback(metrics, new(985, 880, 180, 180), 190);
        var box = TouchVoiceSubtitleLayout
            .For(metrics, SubtitlePosition.TopCenter, 1, 1, true, clock: clock.Panel)
            .Bounds;
        Assert.True(metrics.SafeArea.Contains(box));
        Assert.True(box.Top >= clock.Panel.Bottom + metrics.Dp(8));
        Assert.Equal(metrics.SafeArea.CenterX, box.CenterX, .01f);
    }
}
