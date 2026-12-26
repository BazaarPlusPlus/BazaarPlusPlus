#nullable enable
namespace BazaarPlusPlus.Game.Settings;

internal sealed class BppDockLayoutSyncTracker
{
    private static readonly float[] DelayedProbeSeconds = [0.25f, 0.5f, 1f, 2f, 4f, 8f];
    private bool _dimensionsChanged;

    internal void MarkDimensionsChanged() => _dimensionsChanged = true;

    private float _interval = 2f;
    private (
        float X,
        float Y,
        bool Available,
        bool Live,
        (float X, float Y)? LivePosition
    )? _layout;

    internal void ObserveLayout(
        float x,
        float y,
        bool available,
        bool live,
        float now,
        (float X, float Y)? livePosition
    )
    {
        var layout = (x, y, available, live, livePosition);
        if (_layout == layout)
            return;
        _layout = layout;
        _interval = 2f;
        if (_nextDelayedProbe >= DelayedProbeSeconds.Length)
            _nextSteadyStateProbeAtSeconds = now + _interval;
    }

    private readonly int _immediateSyncFrameCount;
    private string? _lastSceneName;
    private int _pendingImmediateSyncFrames;
    private int _nextDelayedProbe;
    private float _sceneChangedAtSeconds;
    private float _nextSteadyStateProbeAtSeconds;

    internal BppDockLayoutSyncTracker(int immediateSyncFrameCount)
    {
        _immediateSyncFrameCount = immediateSyncFrameCount > 0 ? immediateSyncFrameCount : 1;
    }

    internal bool ShouldSync(string sceneName, float realtimeSeconds)
    {
        var shouldProbe = _dimensionsChanged;
        _dimensionsChanged = false;
        if (!string.Equals(sceneName, _lastSceneName, StringComparison.Ordinal))
        {
            _lastSceneName = sceneName;
            _layout = null;
            _interval = 2f;
            _pendingImmediateSyncFrames = _immediateSyncFrameCount;
            _nextDelayedProbe = 0;
            _sceneChangedAtSeconds = realtimeSeconds;
            _nextSteadyStateProbeAtSeconds = realtimeSeconds + DelayedProbeSeconds[^1] + _interval;
        }

        if (_pendingImmediateSyncFrames > 0)
        {
            _pendingImmediateSyncFrames--;
            return true;
        }

        while (
            _nextDelayedProbe < DelayedProbeSeconds.Length
            && realtimeSeconds >= _sceneChangedAtSeconds + DelayedProbeSeconds[_nextDelayedProbe]
        )
        {
            _nextDelayedProbe++;
            shouldProbe = true;
        }

        if (
            _nextDelayedProbe >= DelayedProbeSeconds.Length
            && realtimeSeconds >= _nextSteadyStateProbeAtSeconds
        )
        {
            _interval = Math.Min(8f, _interval * 2);
            _nextSteadyStateProbeAtSeconds = realtimeSeconds + _interval;

            shouldProbe = true;
        }

        return shouldProbe;
    }
}
