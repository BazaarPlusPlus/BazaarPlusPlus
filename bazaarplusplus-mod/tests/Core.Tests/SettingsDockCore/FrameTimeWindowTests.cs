using BazaarPlusPlus.Core.Performance;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class FrameTimeWindowTests
{
    [Fact]
    public void Percentiles_use_the_nearest_rank_of_unsorted_frames()
    {
        // 20 frames of 1..20 ms in shuffled order total 210 ms.
        int[] order = [13, 2, 20, 7, 1, 18, 5, 11, 16, 3, 9, 14, 6, 19, 10, 4, 17, 8, 15, 12];
        var window = new FrameTimeWindow(windowSeconds: 0.2095);

        var summary = Fill(window, order.Select(ms => (double)ms));

        Assert.Equal(20, summary.Frames);
        Assert.Equal(10, summary.P50Ms, 6);
        Assert.Equal(19, summary.P95Ms, 6);
        Assert.Equal(20, summary.P99Ms, 6);
        Assert.Equal(20, summary.WorstMs, 6);
        Assert.Equal(0.210, summary.Seconds, 6);
        Assert.Equal(95.238095, summary.Fps, 5);
    }

    [Fact]
    public void Slow_frames_and_hitches_count_only_above_their_limits()
    {
        // 33.3 and 34.9 are normal 30 FPS frames; 36 and 99 are slow; 101 and 250 are also hitches.
        double[] frames = [33.3, 250, 36, 34.9, 101, 99, 16.6];
        var window = new FrameTimeWindow(windowSeconds: 0.57);

        var summary = Fill(window, frames);

        Assert.Equal(7, summary.Frames);
        Assert.Equal(4, summary.SlowFrames);
        Assert.Equal(2, summary.Hitches);
        Assert.Equal(250, summary.WorstMs, 6);
    }

    [Fact]
    public void Rendered_rate_is_separate_from_the_loop_rate()
    {
        var window = new FrameTimeWindow(windowSeconds: 1.995);
        FrameTimeSummary summary = default;
        var closed = 0;
        for (var frame = 0; frame < 80; frame++)
            if (window.Add(0.025, rendered: frame % 4 == 0, out var result))
            {
                closed++;
                summary = result;
            }

        Assert.Equal(1, closed);
        Assert.Equal(40, summary.Fps, 3);
        Assert.Equal(10, summary.RenderedFps, 3);
    }

    [Fact]
    public void Each_window_starts_empty()
    {
        var window = new FrameTimeWindow(windowSeconds: 0.1);
        Assert.True(window.Add(0.4, true, out var first));
        Assert.Equal(1, first.Hitches);

        var second = Fill(window, [30, 30, 41]);

        Assert.Equal(3, second.Frames);
        Assert.Equal(41, second.WorstMs, 6);
        Assert.Equal(1, second.SlowFrames);
        Assert.Equal(0, second.Hitches);
        Assert.Equal(0.101, second.Seconds, 6);
        Assert.Equal(29.70297, second.RenderedFps, 4);
    }

    [Fact]
    public void A_full_buffer_closes_the_window_early()
    {
        var window = new FrameTimeWindow(windowSeconds: 5, capacity: 3);

        Assert.False(window.Add(0.004, true, out _));
        Assert.False(window.Add(0.006, true, out _));
        Assert.True(window.Add(0.005, true, out var summary));

        Assert.Equal(3, summary.Frames);
        Assert.Equal(5, summary.P50Ms, 6);
        Assert.False(window.Add(0.007, true, out _));
    }

    [Fact]
    public void Discard_drops_the_open_window_and_the_suspended_frame()
    {
        var window = new FrameTimeWindow(windowSeconds: 0.05);
        Assert.False(window.Add(0.045, true, out _));

        window.Discard();
        Assert.False(window.Add(90, true, out _));

        var summary = Fill(window, [20, 31]);
        Assert.Equal(2, summary.Frames);
        Assert.Equal(31, summary.WorstMs, 6);
        Assert.Equal(0, summary.Hitches);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.2)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Unusable_deltas_are_ignored(double delta)
    {
        var window = new FrameTimeWindow(windowSeconds: 0.05);

        Assert.False(window.Add(delta, true, out _));

        var summary = Fill(window, [20, 32]);
        Assert.Equal(2, summary.Frames);
        Assert.Equal(20, summary.P50Ms, 6);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(-1, 4)]
    [InlineData(double.NaN, 4)]
    [InlineData(5, 0)]
    public void Empty_windows_are_rejected(double seconds, int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameTimeWindow(seconds, capacity));

    [Fact]
    public void Adding_frames_does_not_allocate()
    {
        var window = new FrameTimeWindow(windowSeconds: 0.5);
        for (var i = 0; i < 200; i++)
            window.Add(0.016, true, out _);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var closed = 0;
        for (var i = 0; i < 1000; i++)
            if (window.Add(0.016, true, out _))
                closed++;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(closed > 10);
        Assert.Equal(0, allocated);
    }

    // Requires the last frame, and no earlier one, to close the window.
    private static FrameTimeSummary Fill(FrameTimeWindow window, IEnumerable<double> milliseconds)
    {
        var frames = milliseconds.ToArray();
        for (var i = 0; i < frames.Length - 1; i++)
            Assert.False(window.Add(frames[i] / 1000, true, out _));
        Assert.True(window.Add(frames[^1] / 1000, true, out var summary));
        return summary;
    }
}
