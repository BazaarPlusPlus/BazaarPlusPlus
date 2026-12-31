using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Performance;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;
using UnityEngine.Rendering;

namespace BazaarPlusPlus.Android.Host;

/// <summary>
/// Developer measurement, off by default: logs frame times every five seconds. It runs in every
/// patch mode, so an Enabled run can be compared with a Disabled one.
/// </summary>
internal sealed class AndroidFrameStats
{
    private readonly FrameTimeWindow _window = new();
    private int _gc0 = GC.CollectionCount(0);
    private int _gc1 = GC.CollectionCount(1);
    private int _gc2 = GC.CollectionCount(2);
    private TimeSpan _gcPause = GC.GetTotalPauseDuration();
    private long _allocBytes = GC.GetTotalAllocatedBytes(false);

    public static AndroidFrameStats? Create(IBppSettingsStore? store) =>
        store != null && Bind(store).Value ? new AndroidFrameStats() : null;

    internal static ISetting<bool> Bind(IBppSettingsStore store) =>
        store.Bind(
            "AndroidDev",
            "FrameStats",
            false,
            "Developer testing only. Logs frame rate and frame time percentiles every five seconds. Read at startup."
        );

    public void Tick()
    {
        var interval = Math.Max(1, OnDemandRendering.renderFrameInterval);
        // The rule behind OnDemandRendering.willCurrentFrameRender.
        var rendered = Time.frameCount % interval == 0;
        if (!_window.Add(Time.unscaledDeltaTime, rendered, out var stats))
            return;
        var gc0 = GC.CollectionCount(0);
        var gc1 = GC.CollectionCount(1);
        var gc2 = GC.CollectionCount(2);
        var gcPause = GC.GetTotalPauseDuration();
        var allocBytes = GC.GetTotalAllocatedBytes(false);
        var dGc0 = gc0 - _gc0;
        var dGc1 = gc1 - _gc1;
        var dGc2 = gc2 - _gc2;
        var dPauseMs = Math.Round((gcPause - _gcPause).TotalMilliseconds, 2);
        var dAllocMb = Math.Round((allocBytes - _allocBytes) / (1024.0 * 1024.0), 2);
        var heapMb = Math.Round(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 1);
        _gc0 = gc0;
        _gc1 = gc1;
        _gc2 = gc2;
        _gcPause = gcPause;
        _allocBytes = allocBytes;
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.frame.stats"),
            ("fps", Math.Round(stats.Fps, 1)),
            ("rendered_fps", Math.Round(stats.RenderedFps, 1)),
            ("render_interval", interval),
            ("target_fps", Application.targetFrameRate),
            ("p50_ms", Math.Round(stats.P50Ms, 1)),
            ("p95_ms", Math.Round(stats.P95Ms, 1)),
            ("p99_ms", Math.Round(stats.P99Ms, 1)),
            ("worst_ms", Math.Round(stats.WorstMs, 1)),
            ("slow_frames", stats.SlowFrames),
            ("hitches", stats.Hitches),
            ("frames", stats.Frames),
            ("gc0", dGc0),
            ("gc1", dGc1),
            ("gc2", dGc2),
            ("gc_pause_ms", dPauseMs),
            ("alloc_mb", dAllocMb),
            ("heap_mb", heapMb)
        );
    }

    public void Discard()
    {
        _window.Discard();
        _gc0 = GC.CollectionCount(0);
        _gc1 = GC.CollectionCount(1);
        _gc2 = GC.CollectionCount(2);
        _gcPause = GC.GetTotalPauseDuration();
        _allocBytes = GC.GetTotalAllocatedBytes(false);
    }
}
