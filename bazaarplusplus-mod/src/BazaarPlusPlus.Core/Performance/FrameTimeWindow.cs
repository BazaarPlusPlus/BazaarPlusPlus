namespace BazaarPlusPlus.Core.Performance;

/// <summary>Frame time statistics of one closed <see cref="FrameTimeWindow"/>.</summary>
public readonly record struct FrameTimeSummary(
    int Frames,
    double Seconds,
    double Fps,
    double RenderedFps,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double WorstMs,
    int SlowFrames,
    int Hitches
);

/// <summary>
/// Collects player-loop frame times and summarizes them each time the window fills. Adding a frame
/// allocates nothing, so measuring does not cause the collections it looks for.
/// </summary>
public sealed class FrameTimeWindow
{
    /// <summary>One 30 FPS frame is 33.3 ms; the margin keeps its jitter from counting as slow.</summary>
    public const double SlowFrameMs = 35;
    public const double HitchMs = 100;

    private readonly double _windowMs;
    private readonly double[] _samples;
    private int _count;
    private int _rendered;
    private double _elapsedMs;
    private bool _skipNext;

    public FrameTimeWindow(double windowSeconds = 5, int capacity = 2048)
    {
        if (!(windowSeconds > 0))
            throw new ArgumentOutOfRangeException(nameof(windowSeconds));
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _windowMs = windowSeconds * 1000;
        _samples = new double[capacity];
    }

    /// <summary>
    /// Adds one frame. Returns true with a summary when the frame closes the window, by time or
    /// because the buffer is full, and starts the next window.
    /// </summary>
    public bool Add(double deltaSeconds, bool rendered, out FrameTimeSummary summary)
    {
        summary = default;
        if (_skipNext)
        {
            _skipNext = false;
            return false;
        }
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            return false;

        var ms = deltaSeconds * 1000;
        _samples[_count++] = ms;
        _elapsedMs += ms;
        if (rendered)
            _rendered++;
        if (_elapsedMs < _windowMs && _count < _samples.Length)
            return false;

        summary = Summarize();
        Clear();
        return true;
    }

    /// <summary>
    /// Drops the open window and the next frame, whose delta spans the time the app was suspended.
    /// </summary>
    public void Discard()
    {
        Clear();
        _skipNext = true;
    }

    private void Clear()
    {
        _count = 0;
        _rendered = 0;
        _elapsedMs = 0;
    }

    private FrameTimeSummary Summarize()
    {
        Array.Sort(_samples, 0, _count);
        var slow = 0;
        var hitches = 0;
        for (var i = _count - 1; i >= 0 && _samples[i] > SlowFrameMs; i--)
        {
            slow++;
            if (_samples[i] > HitchMs)
                hitches++;
        }
        var seconds = _elapsedMs / 1000;
        return new FrameTimeSummary(
            _count,
            seconds,
            _count / seconds,
            _rendered / seconds,
            Percentile(50),
            Percentile(95),
            Percentile(99),
            _samples[_count - 1],
            slow,
            hitches
        );
    }

    // Nearest rank in integers: 0.95 * 20 in floating point can land just above 19.
    private double Percentile(int percent) => _samples[(_count * percent + 99) / 100 - 1];
}
