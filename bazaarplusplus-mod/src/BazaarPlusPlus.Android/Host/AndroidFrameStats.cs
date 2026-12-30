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
            ("frames", stats.Frames)
        );
    }

    public void Discard() => _window.Discard();
}
