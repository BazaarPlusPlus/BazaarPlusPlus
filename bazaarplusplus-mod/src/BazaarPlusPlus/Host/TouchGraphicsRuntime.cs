using System.Reflection;
using BazaarPlusPlus.GameInterop.GraphicsUpscaling;
using BazaarPlusPlus.Host.Ios;
using TheBazaar;
using TheBazaar.DataManagement;
using TheBazaar.QualityFramework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace BazaarPlusPlus.Host;

/// <summary>
/// Probes <see cref="DataDownloader"/> for active downloads without relying on compile-time
/// inlining of its private <c>MaxConcurrentDownloads</c> constant.
/// </summary>
internal sealed class TouchDownloadProbe
{
    private static readonly Lazy<int?> ReflectedMaxConcurrent = new(ReadMaxConcurrentDownloads);

    private readonly Func<int?> _readCurrentCount;
    private readonly int? _reflectedMax;
    private int _maxObserved;

    internal TouchDownloadProbe()
        : this(ReadCurrentDownloadSemaphoreCount, ReflectedMaxConcurrent.Value) { }

    internal TouchDownloadProbe(Func<int?> readCurrentCount, int? reflectedMax)
    {
        _readCurrentCount = readCurrentCount;
        _reflectedMax = reflectedMax;
    }

    internal bool IsDownloading()
    {
        try
        {
            if (_readCurrentCount() is not { } current || current < 0)
                return false;
            if (current > _maxObserved)
                _maxObserved = current;
            var max = Math.Max(_reflectedMax ?? 0, _maxObserved);
            return max > 0 && current < max;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static int? ReadMaxConcurrentDownloads()
    {
        try
        {
            var field = typeof(DataDownloader).GetField(
                "MaxConcurrentDownloads",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public
            );
            var raw =
                field?.IsLiteral == true ? field.GetRawConstantValue() : field?.GetValue(null);
            return raw is int value && value > 0 ? value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int? ReadCurrentDownloadSemaphoreCount()
    {
        try
        {
            return DataDownloader.DownloadSemaphore?.CurrentCount;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

internal sealed class TouchGraphicsSignalCache
{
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

    internal int ReadRefreshRate(
        float now,
        int screenWidth,
        int screenHeight,
        bool preferencesChanged,
        Func<int> readRefreshRate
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
            _refreshRate = readRefreshRate();
            _refreshWidth = screenWidth;
            _refreshHeight = screenHeight;
            _lastRefreshRateAt = now;
            _nextRefreshRateAt = now + RefreshIntervalSeconds;
            _hasRefreshRate = true;
        }
        return _refreshRate;
    }

    internal bool ReadIsDownloading(float now, Func<bool> readIsDownloading)
    {
        if (!_hasDownloadState || now >= _nextDownloadAt || now < _lastDownloadAt)
        {
            _isDownloading = readIsDownloading();
            _lastDownloadAt = now;
            _nextDownloadAt = now + RefreshIntervalSeconds;
            _hasDownloadState = true;
        }
        return _isDownloading;
    }
}

// Only change URP's camera scale. Screen space stays native for UI layout and input.
internal sealed class TouchGraphics(TouchGraphicsSettings settings) : IDisposable
{
    private readonly int _originalRate = Application.targetFrameRate;
    private readonly TouchPowerGovernor? _powerGovernor = HostPlatformKey.IsIos
        ? new TouchPowerGovernor()
        : null;
    private readonly IosQualityOverrides? _qualityOverrides = HostPlatformKey.IsIos
        ? new IosQualityOverrides()
        : null;
    private readonly TouchAdaptiveFrameRate _adaptiveFps = new();
    private readonly TouchDownloadProbe _downloadProbe = new();
    private readonly TouchGraphicsSignalCache _signalCache = new();
    private Func<bool>? _readIsDownloading;
    private UrpUpscalingAdapter.UrpAssetSurface? _asset;
    private float _originalScale;
    private UrpUpscalingFilter _originalFilter;
    private bool _upscalingModified;
    private readonly TouchRenderSchedule _schedule = new();
    private float _lastTickTime;
    private bool _hasLastTickTime;
    private readonly int _originalSleep = Screen.sleepTimeout;
    private float _sinceInput;
    private Scene _scene;
    private AppState? _state;
    private string? _initialQualityLog;
    private string? _initialUrpLog;
    private bool _thermalScaleCapApplied;
    private PerformanceController? _controller;
    private float? _originalFrameTime;
    private readonly List<HeldQualitySetting> _held = new();
    private (int TargetFramerate, bool VideoSynchronization)? _lastObservedGameRate;

    private readonly record struct HeldQualitySetting(
        QualitySettingsSO.QualitySettings Settings,
        bool DynamicFrameCapping,
        bool DynamicScaleResolution
    );

    private int ReadGamePreferredFrameRateAndSync(float now)
    {
        try
        {
            var prefs = PlayerPreferences.Data;
            if (prefs == null)
                return 60;
            var current = (prefs.TargetFramerate, prefs.VideoSynchronization);
            var preferencesChanged = _lastObservedGameRate is { } previous && previous != current;
            if (preferencesChanged)
                settings.SetFrameRateMode(
                    TouchGraphicsSettings.ModeForGamePreference(
                        current.TargetFramerate,
                        current.VideoSynchronization
                    )
                );
            _lastObservedGameRate = current;
            var refreshRate = _signalCache.ReadRefreshRate(
                now,
                Screen.width,
                Screen.height,
                preferencesChanged,
                static () =>
                    Mathf.RoundToInt((float)Screen.currentResolution.refreshRateRatio.value)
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
        var deltaTime = _hasLastTickTime ? Mathf.Clamp(now - _lastTickTime, 0f, 1f) : 0f;
        _lastTickTime = now;
        _hasLastTickTime = true;

        var gameTargetFps = ReadGamePreferredFrameRateAndSync(now);
        var mode = settings.FrameRateMode;
        var input = HasInput();
        _sinceInput = input ? 0f : _sinceInput + deltaTime;
        var state = AppState.CurrentState;
        var playing = MobilePowerSignals.IsPlayingCombatOrReplay(state);
        var policyChanged = false;
        var interval = 1;
        int targetFps;
        if (_powerGovernor != null)
        {
            policyChanged = _powerGovernor.PollThermal(
                deltaTime,
                TheBazaar.Utilities.MobileThermalBridge.GetThermalState,
                IosNativeThermalReader.GetLowPowerMode
            );
            MobilePowerSignals.Update(_powerGovernor, playing);
            if (policyChanged)
            {
                MobileRenderSettings.SetThermalRenderScaleCap(
                    _powerGovernor.ResolveRenderScale(null) ?? 1f
                );
                _thermalScaleCapApplied = true;
            }
            targetFps = _powerGovernor.ResolveTargetFrameRate(
                mode,
                deltaTime,
                input,
                gameTargetFps
            );
            var scene = SceneManager.GetActiveScene();
            var changed = _scene != scene || !ReferenceEquals(_state, state);
            _scene = scene;
            _state = state;
            interval = _powerGovernor.TickIdleFrameInterval(
                deltaTime,
                !playing && !changed,
                input,
                targetFps,
                mode,
                MobilePerformancePolicy.IsIdleRenderState(state)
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
            _signalCache.ReadIsDownloading(
                now,
                _readIsDownloading ??= _downloadProbe.IsDownloading
            ),
            MobilePowerSignals.LowPowerMode
        );
        var sleep = keepAwake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
        if (Screen.sleepTimeout != sleep)
            Screen.sleepTimeout = sleep;

        var (intervalToApply, qualityCheckDue) = _schedule.Tick(
            now,
            policyChanged,
            interval,
            _powerGovernor == null ? 1 : OnDemandRendering.renderFrameInterval
        );
        if (intervalToApply is { } value)
            OnDemandRendering.renderFrameInterval = value;
        if (_schedule.ShouldApplyFrameRateNow(targetFps, qualityCheckDue))
            ApplyFrameRate(targetFps);

        if (!qualityCheckDue)
        {
            if (
                _powerGovernor != null
                && !IosQualityProbe.Logged
                && _scene.isLoaded
                && _initialUrpLog != null
            )
            {
                IosQualityProbe.TryLog(
                    IosQualityOverrides.ResolveActiveRenderPipeline(),
                    _initialQualityLog,
                    _initialUrpLog
                );
            }
            return;
        }

        var current = IosQualityOverrides.ResolveActiveRenderPipeline();
        if (_qualityOverrides != null && _powerGovernor != null)
        {
            _initialQualityLog ??= IosQualityProbe.FormatQuality();
            if (_initialUrpLog == null && current != null)
                _initialUrpLog = IosQualityProbe.FormatUrp(current);
            _qualityOverrides.Apply(
                _powerGovernor.LowPowerMode,
                _powerGovernor.ThermalTier,
                current
            );
            if (!IosQualityProbe.Logged && _scene.isLoaded)
                IosQualityProbe.TryLog(current, _initialQualityLog, _initialUrpLog);
        }

        var configuredScale =
            _powerGovernor != null
                ? ResolvePairedIosRenderScale(
                    settings.RenderScale,
                    settings.IsDefaultIosRenderScale,
                    IosBackbufferScale.GetScaleRatio()
                )
                : settings.RenderScale;
        var targetScale =
            _powerGovernor != null
                ? _powerGovernor.ResolveRenderScale(configuredScale)
                : configuredScale;
        if (targetScale is not { } target)
        {
            RestoreScale();
            return;
        }
        if (
            _asset == null
            || !_asset.IsAlive
            || current == null
            || _asset.InstanceId != current.GetInstanceID()
        )
        {
            RestoreScale();
            _asset = UrpUpscalingAdapter.UrpAssetSurface.TryCreate(current);
            if (_asset == null)
                return;
            _originalScale = _asset.RenderScale;
            _originalFilter = _asset.Filter;
            _upscalingModified = false;
        }
        if (!Mathf.Approximately(_asset.RenderScale, target))
            _asset.RenderScale = target;
        if (_powerGovernor != null && ResolveIosUpscalingFilter(target) is { } iosFilter)
        {
            if (_asset.Filter != iosFilter)
            {
                _asset.Filter = iosFilter;
                _upscalingModified = true;
            }
        }
        else if (_upscalingModified)
        {
            _asset.Filter = _originalFilter;
            _upscalingModified = false;
        }
    }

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

    private static bool HasInput()
    {
        if (Keyboard.current is { anyKey.isPressed: true } or { anyKey.wasPressedThisFrame: true })
            return true;
        if (Touchscreen.current is { } touchscreen)
        {
            if (
                touchscreen.primaryTouch.press.isPressed
                || touchscreen.primaryTouch.press.wasPressedThisFrame
            )
                return true;
            var touches = touchscreen.touches;
            for (var i = 0; i < touches.Count; i++)
            {
                var press = touches[i].press;
                if (press.isPressed || press.wasPressedThisFrame)
                    return true;
            }
        }
        if (
            Mouse.current is { } mouse
            && (
                mouse.leftButton.isPressed
                || mouse.leftButton.wasPressedThisFrame
                || mouse.rightButton.isPressed
                || mouse.rightButton.wasPressedThisFrame
                || mouse.middleButton.isPressed
                || mouse.middleButton.wasPressedThisFrame
                || mouse.scroll.ReadValue() != Vector2.zero
            )
        )
            return true;
        return UnityEngine.InputSystem.Pointer.current is { } pointer
            && (
                pointer.press.isPressed
                || pointer.press.wasPressedThisFrame
                || pointer.delta.ReadValue() != Vector2.zero
            );
    }

    private void ApplyFrameRate(int fps)
    {
        if (_controller == null)
        {
            _controller = UnityEngine.Object.FindFirstObjectByType<PerformanceController>();
            _originalFrameTime = null;
        }
        // Hold both DynamicFrameCapping (which overrides targetFrameRate) and
        // DynamicScaleResolution on iOS (which calls ScalableBufferManager.ResizeBuffers on Metal
        // every 4s and conflicts with BPP's URP renderScale + thermal caps, causing frame hitches).
        if (
            _controller != null
            && _controller._isInitialized
            && !_controller._adaptivePerformanceIsActive
        )
        {
            _originalFrameTime ??= _controller._targetFrameTimeing;
            if (_controller._currentQualitySetting is { } quality)
            {
                var holdFrameCap = quality.DynamicFrameCapping;
                var holdDynamicRes = _powerGovernor != null && quality.DynamicScaleResolution;
                if (holdFrameCap || holdDynamicRes)
                {
                    if (!_held.Any(entry => ReferenceEquals(entry.Settings, quality)))
                    {
                        _held.Add(
                            new HeldQualitySetting(
                                quality,
                                quality.DynamicFrameCapping,
                                quality.DynamicScaleResolution
                            )
                        );
                    }
                    quality.DynamicFrameCapping = false;
                    if (_powerGovernor != null)
                        quality.DynamicScaleResolution = false;
                    _controller.ApplySettings();
                }
            }
            _controller._targetFrameTimeing = 1000f / fps;
        }
        if (Application.targetFrameRate != fps)
            Application.targetFrameRate = fps;
    }

    private void RestoreScale()
    {
        if (_asset is { IsAlive: true })
        {
            _asset.RenderScale = _originalScale;
            if (_upscalingModified)
                _asset.Filter = _originalFilter;
        }
        _asset = null;
        _upscalingModified = false;
    }

    public void Dispose()
    {
        MobilePowerSignals.Reset();
        if (Screen.sleepTimeout != _originalSleep)
            Screen.sleepTimeout = _originalSleep;
        if (_powerGovernor != null && OnDemandRendering.renderFrameInterval != 1)
            OnDemandRendering.renderFrameInterval = 1;
        if (_thermalScaleCapApplied)
        {
            MobileRenderSettings.SetThermalRenderScaleCap(1f);
            _thermalScaleCapApplied = false;
        }
        RestoreScale();
        _qualityOverrides?.Dispose();
        foreach (var entry in _held)
        {
            entry.Settings.DynamicFrameCapping = entry.DynamicFrameCapping;
            entry.Settings.DynamicScaleResolution = entry.DynamicScaleResolution;
        }
        if (_controller != null && _held.Count != 0)
            _controller.ApplySettings();
        if (_controller != null && _originalFrameTime is { } original)
            _controller._targetFrameTimeing = original;
        Application.targetFrameRate = _originalRate;
    }
}
