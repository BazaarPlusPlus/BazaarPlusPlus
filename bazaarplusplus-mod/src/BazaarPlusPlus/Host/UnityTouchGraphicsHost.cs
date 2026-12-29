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

internal sealed class UnityTouchGraphicsHost(bool isIos) : ITouchGraphicsHost
{
    private readonly int _originalRate = Application.targetFrameRate;
    private readonly int _originalSleep = Screen.sleepTimeout;
    private readonly IosQualityOverrides? _qualityOverrides = isIos ? new() : null;
    private readonly TouchDownloadProbe _downloadProbe = new();
    private UrpAssetScaleSession? _scaleSession;
    private Scene _scene;
    private AppState? _state;
    private string? _initialQualityLog;
    private string? _initialUrpLog;
    private bool _thermalScaleCapApplied;
    private PerformanceController? _controller;
    private float? _originalFrameTime;
    private readonly List<HeldQualitySetting> _held = new();

    private readonly record struct HeldQualitySetting(
        QualitySettingsSO.QualitySettings Settings,
        bool DynamicFrameCapping,
        bool DynamicScaleResolution
    );

    public TouchGraphicsFrameInput ReadFrameInput()
    {
        (int, bool)? preference = null;
        try
        {
            if (PlayerPreferences.Data is { } prefs)
                preference = (prefs.TargetFramerate, prefs.VideoSynchronization);
        }
        catch (Exception)
        { /* Preferences may be unavailable during startup. */
        }
        var state = AppState.CurrentState;
        var changed = false;
        if (isIos)
        {
            var scene = SceneManager.GetActiveScene();
            changed = _scene != scene || !ReferenceEquals(_state, state);
            _scene = scene;
            _state = state;
        }
        return new(
            preference,
            Screen.width,
            Screen.height,
            HasInput(),
            MobilePowerSignals.IsPlayingCombatOrReplay(state),
            isIos && MobilePerformancePolicy.IsIdleRenderState(state),
            changed,
            isIos && _scene.isLoaded,
            isIos ? OnDemandRendering.renderFrameInterval : 1
        );
    }

    public int ReadRefreshRate() =>
        Mathf.RoundToInt((float)Screen.currentResolution.refreshRateRatio.value);

    public bool ReadIsDownloading() => _downloadProbe.IsDownloading();

    public int ReadThermalState() => TheBazaar.Utilities.MobileThermalBridge.GetThermalState();

    public bool ReadLowPowerMode() => IosNativeThermalReader.GetLowPowerMode() == 1;

    public float ReadBackbufferScaleRatio() => IosBackbufferScale.GetScaleRatio();

    public void PublishPowerSignals(TouchPowerGovernor governor, bool playing) =>
        MobilePowerSignals.Update(governor, playing);

    public void SetThermalRenderScaleCap(float cap)
    {
        MobileRenderSettings.SetThermalRenderScaleCap(cap);
        _thermalScaleCapApplied = true;
    }

    public void SetSleepTimeout(bool keepAwake)
    {
        var sleep = keepAwake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
        if (Screen.sleepTimeout != sleep)
            Screen.sleepTimeout = sleep;
    }

    public void SetRenderFrameInterval(int interval) =>
        OnDemandRendering.renderFrameInterval = interval;

    public void TryLogPendingQuality()
    {
        if (!IosQualityProbe.Logged && _initialUrpLog != null)
            IosQualityProbe.TryLog(
                IosQualityOverrides.ResolveActiveRenderPipeline(),
                _initialQualityLog,
                _initialUrpLog
            );
    }

    public void ApplyQualityAndScale(
        float? targetScale,
        UrpUpscalingFilter? filter,
        bool sceneLoaded
    )
    {
        var current = IosQualityOverrides.ResolveActiveRenderPipeline();
        if (_qualityOverrides != null)
        {
            _initialQualityLog ??= IosQualityProbe.FormatQuality();
            if (_initialUrpLog == null && current != null)
                _initialUrpLog = IosQualityProbe.FormatUrp(current);
            _qualityOverrides.Apply(current);
            if (!IosQualityProbe.Logged && sceneLoaded)
                IosQualityProbe.TryLog(current, _initialQualityLog, _initialUrpLog);
        }

        if (targetScale is not { } target)
        {
            RestoreScale();
            return;
        }
        if (
            _scaleSession?.Asset is not { IsAlive: true } asset
            || current == null
            || asset.InstanceId != current.GetInstanceID()
        )
        {
            RestoreScale();
            if (UrpAssetSurface.TryCreate(current) is not { } next)
                return;
            asset = next;
            _scaleSession = new UrpAssetScaleSession(asset);
        }
        if (!Mathf.Approximately(asset.RenderScale, target))
            asset.RenderScale = target;

        _scaleSession.SetFilter(filter);
    }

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

    public void ApplyFrameRate(int fps, bool holdDynamicScaleResolution)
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
                var holdDynamicRes = holdDynamicScaleResolution && quality.DynamicScaleResolution;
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
                    if (holdDynamicScaleResolution)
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
        _scaleSession?.Dispose();
        _scaleSession = null;
    }

    public void RestoreOnDispose()
    {
        MobilePowerSignals.Reset();
        if (Screen.sleepTimeout != _originalSleep)
            Screen.sleepTimeout = _originalSleep;
        if (isIos && OnDemandRendering.renderFrameInterval != 1)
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
