using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.GameInterop.GraphicsUpscaling;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile;
using TheBazaar;
using TheBazaar.DataManagement;
using TheBazaar.QualityFramework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace BazaarPlusPlus.Host;

internal sealed class TouchGraphicsSettings(IBppSettingsStore store)
{
    private static readonly LocalizedTextSet KeepAwake = new(
        "Keep Screen Awake",
        "保持屏幕常亮",
        "保持螢幕常亮"
    );
    private static readonly LocalizedTextSet FrameRate = new("Frame rate", "帧率", "幀率");
    private static readonly LocalizedTextSet Battery = new(
        "30 FPS · Battery saver",
        "30 帧 · 省电",
        "30 幀 · 省電"
    );
    private static readonly LocalizedTextSet Smooth = new(
        "60 FPS · Smooth",
        "60 帧 · 流畅",
        "60 幀 · 流暢"
    );
    private readonly ISetting<bool> _smooth = store.Bind(
        "Graphics",
        "FrameRatePriority",
        false,
        "Use 60 FPS for smoother motion or 30 FPS to reduce power consumption."
    );
    private readonly ISetting<int> _renderScale = TouchRenderScaleSetting.Bind(
        store,
        HostPlatformKey.IsIos
            ? TouchRenderScaleSetting.IosDefaultPercent
            : TouchRenderScaleSetting.NativePercent
    );

    internal int TargetFrameRate => _smooth.Value ? 60 : 30;
    internal float? RenderScale =>
        _renderScale.Value == TouchRenderScaleSetting.NativePercent
            ? null
            : _renderScale.Value / 100f;

    internal void Register(SettingsDockEntryRegistry registry)
    {
        registry.Register(
            new CyclingSettingsDockEntry<bool>(
                BppSettingsDockOrder.FrameRatePriority,
                "FrameRatePriority",
                language => FrameRate.Resolve(language, L.CurrentMode),
                [false, true],
                _ => _smooth.Value,
                (_, enabled) => _smooth.Value = enabled,
                enabled => enabled,
                (enabled, language) => (enabled ? Smooth : Battery).Resolve(language, L.CurrentMode)
            )
        );
        registry.Register(TouchRenderScaleSetting.DockEntry(_renderScale));
        registry.Register(
            CyclingSettingsDockEntry<bool>.Toggle(
                BppSettingsDockOrder.KeepScreenAwake,
                "KeepScreenAwake",
                language => KeepAwake.Resolve(language, L.CurrentMode),
                config => config.KeepScreenAwakeConfig!.Value,
                (config, enabled) => config.KeepScreenAwakeConfig!.Value = enabled
            )
        );
    }
}

/// <summary>
/// Cooperates with Tempo's <see cref="MobileThermalGovernor"/> and
/// <see cref="MobilePerformancePolicy"/> on iOS so user 30/60 FPS and RenderScale choices remain
/// authoritative while thermal throttling, Low Power Mode, and idle frame pacing save battery.
/// </summary>
internal sealed class TouchPowerGovernor
{
    private readonly MobileThermalGovernor _thermalGovernor = new();
    private float _idleSeconds;
    private float _thermalElapsed;
    private bool _hasPolledThermal;

    internal int ThermalTier => _thermalGovernor.Tier;
    internal bool LowPowerMode { get; private set; }

    internal bool PollThermal(
        float deltaTime,
        Func<int> readThermalState,
        Func<int> readLowPowerMode
    )
    {
        var elapsed = Math.Max(0f, deltaTime);
        _thermalElapsed += elapsed;
        if (
            _hasPolledThermal
            && _thermalElapsed < MobilePerformancePolicy.ThermalCheckIntervalSeconds
        )
            return false;

        var reportElapsed = _hasPolledThermal ? _thermalElapsed : 0f;
        _hasPolledThermal = true;
        _thermalElapsed = 0f;

        var changed = false;
        var thermalState = readThermalState();
        if (thermalState >= 0)
            changed |= _thermalGovernor.Report(thermalState, reportElapsed);

        var lowPower = readLowPowerMode() == 1;
        if (lowPower != LowPowerMode)
        {
            LowPowerMode = lowPower;
            changed = true;
        }
        return changed;
    }

    internal int ResolveTargetFrameRate(int userTargetFps) =>
        ResolveTargetFrameRate(userTargetFps, _thermalGovernor.Tier, LowPowerMode);

    internal static int ResolveTargetFrameRate(
        int userTargetFps,
        int thermalTier,
        bool lowPowerMode
    )
    {
        var thermalCap = MobilePerformancePolicy.ThermalFrameRateCap(thermalTier);
        var effective = MobilePerformancePolicy.ResolveUncappedTargetFrameRate(
            userTargetFps,
            thermalCap
        );
        if (lowPowerMode && effective > MobilePerformancePolicy.IdleRenderRate)
            effective = MobilePerformancePolicy.IdleRenderRate;
        return effective;
    }

    internal float? ResolveRenderScale(float? userRenderScale) =>
        ResolveRenderScale(userRenderScale, _thermalGovernor.Tier, LowPowerMode);

    internal static float? ResolveRenderScale(
        float? userRenderScale,
        int thermalTier,
        bool lowPowerMode = false
    )
    {
        var thermalCap = MobilePerformancePolicy.ThermalRenderScaleCap(thermalTier);
        if (lowPowerMode)
            thermalCap = Mathf.Min(thermalCap, 0.5f);
        if (userRenderScale is null)
            return thermalCap < 0.999f ? thermalCap : null;
        return Mathf.Min(userRenderScale.Value, thermalCap);
    }

    internal int TickIdleFrameInterval(
        float unscaledDeltaTime,
        bool isIdleState,
        bool pointerActive,
        int effectiveTargetFps
    )
    {
        _idleSeconds = isIdleState && !pointerActive ? _idleSeconds + unscaledDeltaTime : 0f;
        if (_idleSeconds < 2.5f || effectiveTargetFps < 30)
            return 1;
        if (LowPowerMode)
            return 3;
        if (_idleSeconds < 20f)
            return 2;
        return effectiveTargetFps == 60 ? 4 : 3;
    }

    internal static int SleepPolicy(
        float sinceInput,
        bool keepAwake,
        bool playing,
        bool downloading,
        bool lowPower
    ) =>
        keepAwake || playing || downloading || sinceInput < (lowPower ? 60f : 150f)
            ? SleepTimeout.NeverSleep
            : SleepTimeout.SystemSetting;
}

internal sealed class TouchRenderSchedule
{
    private float _nextCheck;

    // The interval is reconciled every frame, even when the quality check isn't due.
    internal bool ApplyIntervalAndCheckQuality(
        float now,
        bool policyChanged,
        int desired,
        int actual,
        Action<int> write
    )
    {
        if (desired != actual)
            write(desired);
        if (!policyChanged && now < _nextCheck)
            return false;
        _nextCheck = now + 1f;
        return true;
    }
}

// Only change URP's camera scale. Screen space stays native for UI layout and input.
internal sealed class TouchGraphics(TouchGraphicsSettings settings, BppSettings config)
    : IDisposable
{
    private readonly int _originalRate = Application.targetFrameRate;
    private readonly TouchPowerGovernor? _powerGovernor = HostPlatformKey.IsIos
        ? new TouchPowerGovernor()
        : null;
    private UrpUpscalingAdapter.UrpAssetSurface? _asset;
    private float _originalScale;
    private readonly TouchRenderSchedule _schedule = new();
    private float _lastTickTime;
    private bool _hasLastTickTime;
    private readonly int _originalSleep = Screen.sleepTimeout;
    private float _sinceInput;
    private Scene _scene;
    private AppState? _state;
    internal static bool LowPowerMode { get; private set; }
    private bool _thermalScaleCapApplied;
    private PerformanceController? _controller;
    private float? _originalFrameTime;
    private readonly List<QualitySettingsSO.QualitySettings> _held = new();

    public void Tick(float now)
    {
        var deltaTime = _hasLastTickTime ? Mathf.Clamp(now - _lastTickTime, 0f, 1f) : 0f;
        _lastTickTime = now;
        _hasLastTickTime = true;

        var input = HasInput();
        _sinceInput = input ? 0f : _sinceInput + deltaTime;
        var state = AppState.CurrentState;
        var playing = Data.IsInCombat || state is ReplayState or PVPCombatState;
        var policyChanged = false;
        var interval = 1;
        if (_powerGovernor != null)
        {
            policyChanged = _powerGovernor.PollThermal(
                deltaTime,
                TheBazaar.Utilities.MobileThermalBridge.GetThermalState,
                IosNativeThermalReader.GetLowPowerMode
            );
            LowPowerMode = _powerGovernor.LowPowerMode;
            if (policyChanged)
            {
                MobileRenderSettings.SetThermalRenderScaleCap(
                    _powerGovernor.ResolveRenderScale(null) ?? 1f
                );
                _thermalScaleCapApplied = true;
            }
            var effectiveFpsForIdle = _powerGovernor.ResolveTargetFrameRate(
                settings.TargetFrameRate
            );
            var scene = SceneManager.GetActiveScene();
            var changed = _scene != scene || !ReferenceEquals(_state, state);
            _scene = scene;
            _state = state;
            interval = _powerGovernor.TickIdleFrameInterval(
                deltaTime,
                !playing && !changed,
                input,
                effectiveFpsForIdle
            );
        }
        var sleep = TouchPowerGovernor.SleepPolicy(
            _sinceInput,
            config.KeepScreenAwakeConfig?.Value == true,
            playing,
            DataDownloader.DownloadSemaphore.CurrentCount < DataDownloader.MaxConcurrentDownloads,
            LowPowerMode
        );
        if (Screen.sleepTimeout != sleep)
            Screen.sleepTimeout = sleep;

        if (_powerGovernor != null && !IosQualityProbe.Logged && _scene.isLoaded)
        {
            IosQualityProbe.TryLog(GraphicsSettings.currentRenderPipeline);
        }

        if (
            !_schedule.ApplyIntervalAndCheckQuality(
                now,
                policyChanged,
                interval,
                _powerGovernor == null ? 1 : OnDemandRendering.renderFrameInterval,
                static value => OnDemandRendering.renderFrameInterval = value
            )
        )
            return;

        var targetFps =
            _powerGovernor?.ResolveTargetFrameRate(settings.TargetFrameRate)
            ?? settings.TargetFrameRate;
        ApplyFrameRate(targetFps);

        var targetScale =
            _powerGovernor != null
                ? _powerGovernor.ResolveRenderScale(settings.RenderScale)
                : settings.RenderScale;
        if (targetScale is not { } target)
        {
            RestoreScale();
            return;
        }
        var current = GraphicsSettings.currentRenderPipeline;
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
        }
        if (!Mathf.Approximately(_asset.RenderScale, target))
            _asset.RenderScale = target;
    }

    private static bool HasInput()
    {
        if (
            Input.touchCount > 0
            || Input.anyKey
            || Keyboard.current
                is { anyKey.isPressed: true }
                    or { anyKey.wasPressedThisFrame: true }
        )
            return true;
        if (Touchscreen.current is { primaryTouch.press.isPressed: true })
            return true;
        if (Mouse.current is { } mouse && mouse.scroll.ReadValue() != Vector2.zero)
            return true;
        return Pointer.current is { } pointer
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
        // The game's frame scaler writes targetFrameRate under load. Leave its resolution
        // scaler running, with the frame budget of the selected 30 or 60 FPS mode.
        if (
            _controller != null
            && _controller._isInitialized
            && !_controller._adaptivePerformanceIsActive
        )
        {
            _originalFrameTime ??= _controller._targetFrameTimeing;
            if (_controller._currentQualitySetting is { DynamicFrameCapping: true } quality)
            {
                quality.DynamicFrameCapping = false;
                if (!_held.Contains(quality))
                    _held.Add(quality);
                _controller.ApplySettings();
            }
            _controller._targetFrameTimeing = 1000f / fps;
        }
        if (Application.targetFrameRate != fps)
            Application.targetFrameRate = fps;
    }

    private void RestoreScale()
    {
        if (_asset is { IsAlive: true })
            _asset.RenderScale = _originalScale;
        _asset = null;
    }

    public void Dispose()
    {
        LowPowerMode = false;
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
        foreach (var quality in _held)
            quality.DynamicFrameCapping = true;
        if (_controller != null && _held.Count != 0)
            _controller.ApplySettings();
        if (_controller != null && _originalFrameTime is { } original)
            _controller._targetFrameTimeing = original;
        Application.targetFrameRate = _originalRate;
    }
}
