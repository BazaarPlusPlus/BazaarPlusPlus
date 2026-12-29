using BazaarPlusPlus.GameInterop.GraphicsUpscaling;
using BazaarPlusPlus.Host.Ios;

namespace BazaarPlusPlus.Host;

internal readonly record struct TouchGraphicsFrameInput(
    (int TargetFramerate, bool VideoSynchronization)? GamePreference,
    int ScreenWidth,
    int ScreenHeight,
    bool HasInput,
    bool IsPlayingCombatOrReplay,
    bool IsIdleRenderState,
    bool SceneOrStateChanged,
    bool SceneLoaded,
    int CurrentRenderFrameInterval
);

internal interface ITouchGraphicsHost
{
    TouchGraphicsFrameInput ReadFrameInput();
    int ReadRefreshRate();
    bool ReadIsDownloading();
    int ReadThermalState();
    bool ReadLowPowerMode();
    float ReadBackbufferScaleRatio();
    void PublishPowerSignals(TouchPowerGovernor governor, bool playing);
    void SetThermalRenderScaleCap(float cap);
    void SetSleepTimeout(bool keepAwake);
    void SetRenderFrameInterval(int interval);
    void ApplyFrameRate(int fps, bool holdDynamicScaleResolution);
    void ApplyQualityAndScale(float? targetScale, UrpUpscalingFilter? filter, bool sceneLoaded);
    void TryLogPendingQuality();
    void RestoreOnDispose();
}

internal sealed class TouchGraphics(
    TouchGraphicsSettings settings,
    ITouchGraphicsHost host,
    bool isIos
) : IDisposable
{
    public TouchGraphics(TouchGraphicsSettings settings)
        : this(settings, new UnityTouchGraphicsHost(HostPlatformKey.IsIos), HostPlatformKey.IsIos)
    { }

    private readonly TouchPowerGovernor? _powerGovernor = isIos ? new() : null;
    private readonly Func<int> _readThermal = host.ReadThermalState;
    private readonly Func<int> _readLowPower = () => host.ReadLowPowerMode() ? 1 : 0;
    private readonly TouchAdaptiveFrameRate _adaptiveFps = new();
    private float _lastTickTime;
    private bool _hasLastTickTime;
    private float _sinceInput;
    private (int TargetFramerate, bool VideoSynchronization)? _lastObservedGameRate;

    private const float RefreshIntervalSeconds = 1f;

    private bool _hasRefreshRate;
    private int _refreshRate = 60;
    private int _refreshWidth;
    private int _refreshHeight;
    private float _lastRefreshRateAt;
    private float _nextRefreshRateAt;

    private bool _hasDownloadState;
    private bool _isDownloading;
    private float _lastDownloadAt;
    private float _nextDownloadAt;

    private int ReadRefreshRate(
        float now,
        int screenWidth,
        int screenHeight,
        bool preferencesChanged
    )
    {
        if (
            !_hasRefreshRate
            || preferencesChanged
            || screenWidth != _refreshWidth
            || screenHeight != _refreshHeight
            || now >= _nextRefreshRateAt
            || now < _lastRefreshRateAt
        )
        {
            _refreshRate = host.ReadRefreshRate();
            _refreshWidth = screenWidth;
            _refreshHeight = screenHeight;
            _lastRefreshRateAt = now;
            _nextRefreshRateAt = now + RefreshIntervalSeconds;
            _hasRefreshRate = true;
        }
        return _refreshRate;
    }

    private bool ReadIsDownloading(float now)
    {
        if (!_hasDownloadState || now >= _nextDownloadAt || now < _lastDownloadAt)
        {
            _isDownloading = host.ReadIsDownloading();
            _lastDownloadAt = now;
            _nextDownloadAt = now + RefreshIntervalSeconds;
            _hasDownloadState = true;
        }
        return _isDownloading;
    }

    private float _nextCheck;
    private int _lastDesiredFps;

    private int ReadGamePreferredFrameRateAndSync(float now, TouchGraphicsFrameInput frame)
    {
        try
        {
            if (frame.GamePreference is not { } current)
                return 60;
            var preferencesChanged = _lastObservedGameRate is { } previous && previous != current;
            if (preferencesChanged)
                settings.SetFrameRateMode(
                    TouchGraphicsSettings.ModeForGamePreference(
                        current.TargetFramerate,
                        current.VideoSynchronization
                    )
                );
            _lastObservedGameRate = current;

            var refreshRate = ReadRefreshRate(
                now,
                frame.ScreenWidth,
                frame.ScreenHeight,
                preferencesChanged
            );
            return TouchGraphicsSettings.ResolveGamePreferredFrameRate(
                current.TargetFramerate,
                current.VideoSynchronization,
                refreshRate
            );
        }
        catch (Exception)
        {
            return 60;
        }
    }

    public void Tick(float now)
    {
        var deltaTime = _hasLastTickTime ? Math.Clamp(now - _lastTickTime, 0f, 1f) : 0f;
        _lastTickTime = now;
        _hasLastTickTime = true;

        var frame = host.ReadFrameInput();
        var gameTargetFps = ReadGamePreferredFrameRateAndSync(now, frame);
        var mode = settings.FrameRateMode;
        var input = frame.HasInput;
        _sinceInput = input ? 0f : _sinceInput + deltaTime;
        var playing = frame.IsPlayingCombatOrReplay;
        var policyChanged = false;
        var interval = 1;
        int targetFps;
        if (_powerGovernor != null)
        {
            policyChanged = _powerGovernor.PollThermal(deltaTime, _readThermal, _readLowPower);
            host.PublishPowerSignals(_powerGovernor, playing);
            if (policyChanged)
                host.SetThermalRenderScaleCap(_powerGovernor.ResolveRenderScale(null) ?? 1f);
            targetFps = _powerGovernor.ResolveTargetFrameRate(
                mode,
                deltaTime,
                input,
                gameTargetFps
            );
            interval = _powerGovernor.TickIdleFrameInterval(
                deltaTime,
                !playing && !frame.SceneOrStateChanged,
                input,
                targetFps,
                mode,
                frame.IsIdleRenderState
            );
        }
        else
        {
            targetFps = _adaptiveFps.Tick(mode, deltaTime, input, gameTargetFps);
        }

        var keepAwake = TouchPowerGovernor.ShouldKeepAwake(
            _sinceInput,
            settings.KeepScreenAwake,
            playing,
            ReadIsDownloading(now),
            _powerGovernor?.LowPowerMode ?? false
        );
        host.SetSleepTimeout(keepAwake);
        if (_powerGovernor != null && interval != frame.CurrentRenderFrameInterval)
            host.SetRenderFrameInterval(interval);
        var qualityCheckDue = policyChanged || now >= _nextCheck;
        if (qualityCheckDue)
            _nextCheck = now + 1f;
        if (qualityCheckDue || targetFps != _lastDesiredFps)
        {
            _lastDesiredFps = targetFps;
            host.ApplyFrameRate(targetFps, _powerGovernor != null);
        }
        if (!qualityCheckDue)
        {
            if (_powerGovernor != null && frame.SceneLoaded)
                host.TryLogPendingQuality();
            return;
        }
        var configuredScale =
            _powerGovernor != null
                ? ResolvePairedIosRenderScale(
                    settings.RenderScale,
                    settings.IsDefaultIosRenderScale,
                    host.ReadBackbufferScaleRatio()
                )
                : settings.RenderScale;
        var targetScale =
            _powerGovernor != null
                ? _powerGovernor.ResolveRenderScale(configuredScale)
                : configuredScale;

        host.ApplyQualityAndScale(
            targetScale,
            _powerGovernor != null && targetScale is { } scale
                ? ResolveIosUpscalingFilter(scale)
                : null,
            frame.SceneLoaded
        );
    }

    public void Dispose() => host.RestoreOnDispose();

    internal const float MaxPairedIosDefaultRenderScale = 0.75f;

    internal static float? ResolvePairedIosRenderScale(
        float? configuredScale,
        bool isDefaultIosScale,
        float backbufferScaleRatio
    )
    {
        if (configuredScale is not { } scale)
            return null;
        if (!isDefaultIosScale)
            return scale;
        var ratio = IosBackbufferScale.Sanitize(backbufferScaleRatio);
        if (ratio >= 0.999f)
            return scale;
        return Math.Clamp(scale / ratio, scale, MaxPairedIosDefaultRenderScale);
    }

    internal static UrpUpscalingFilter? ResolveIosUpscalingFilter(float targetScale) =>
        targetScale < 0.999f ? UrpUpscalingFilter.Linear : null;
}
