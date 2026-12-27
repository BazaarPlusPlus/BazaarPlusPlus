using System.Reflection;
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

internal enum TouchFrameRateMode
{
    Battery30,
    Auto,
    Smooth60,
    Game,
}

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
    private static readonly LocalizedTextSet Auto = new(
        "Auto · Adaptive",
        "自动 · 自适应",
        "自動 · 自適應"
    );
    private static readonly LocalizedTextSet Smooth = new(
        "60 FPS · Smooth",
        "60 帧 · 流畅",
        "60 幀 · 流暢"
    );
    private static readonly LocalizedTextSet Game = new("Follow game", "跟随游戏", "跟隨遊戲");
    private static readonly TouchFrameRateMode[] FrameRateLadder =
    [
        TouchFrameRateMode.Battery30,
        TouchFrameRateMode.Auto,
        TouchFrameRateMode.Smooth60,
        TouchFrameRateMode.Game,
    ];

    private readonly ISetting<string> _frameRate = store.Bind(
        "Graphics",
        "FrameRatePriority",
        SerializeFrameRateMode(TouchFrameRateMode.Battery30),
        "Frame rate mode: 30 (battery saver), Auto (60 FPS on touch, 30 FPS steady), 60 (smooth), or Game (follow native game FPS)."
    );
    private readonly ISetting<int> _renderScale = TouchRenderScaleSetting.Bind(
        store,
        HostPlatformKey.IsIos
            ? TouchRenderScaleSetting.IosDefaultPercent
            : TouchRenderScaleSetting.NativePercent
    );
    private readonly ISetting<bool> _keepScreenAwake = store.Bind(
        "Graphics",
        "KeepScreenAwake",
        false,
        "Prevent automatic screen lock while the game is open."
    );

    internal TouchFrameRateMode FrameRateMode => ParseFrameRateMode(_frameRate.Value);
    internal int TargetFrameRate => FrameRateMode == TouchFrameRateMode.Smooth60 ? 60 : 30;
    internal bool KeepScreenAwake => _keepScreenAwake.Value;
    internal float? RenderScale =>
        _renderScale.Value == TouchRenderScaleSetting.NativePercent
            ? null
            : _renderScale.Value / 100f;

    internal void SetFrameRateMode(TouchFrameRateMode mode) =>
        _frameRate.Value = SerializeFrameRateMode(mode);

    internal static TouchFrameRateMode ModeForGamePreference(
        int targetFramerate,
        bool videoSynchronization
    )
    {
        if (videoSynchronization || targetFramerate > 60)
            return TouchFrameRateMode.Game;
        return targetFramerate >= 60 ? TouchFrameRateMode.Smooth60 : TouchFrameRateMode.Battery30;
    }

    internal static int ResolveGamePreferredFrameRate(
        int targetFramerate,
        bool videoSynchronization,
        int screenRefreshRate
    )
    {
        var preferred = MobilePerformancePolicy.PreferredTargetFrameRate(
            videoSynchronization,
            targetFramerate,
            screenRefreshRate
        );
        return preferred <= 0 ? 60 : Math.Clamp(preferred, 30, 120);
    }

    internal static TouchFrameRateMode ParseFrameRateMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return TouchFrameRateMode.Battery30;
        var trimmed = value.Trim();
        if (
            trimmed.Equals("game", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("follow", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("120", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("90", StringComparison.OrdinalIgnoreCase)
        )
            return TouchFrameRateMode.Game;
        if (
            trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("60", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("smooth", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("smooth60", StringComparison.OrdinalIgnoreCase)
        )
            return TouchFrameRateMode.Smooth60;
        if (
            trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("adaptive", StringComparison.OrdinalIgnoreCase)
        )
            return TouchFrameRateMode.Auto;
        return TouchFrameRateMode.Battery30;
    }

    internal static string SerializeFrameRateMode(TouchFrameRateMode mode) =>
        mode switch
        {
            TouchFrameRateMode.Auto => "Auto",
            TouchFrameRateMode.Smooth60 => "60",
            TouchFrameRateMode.Game => "Game",
            _ => "30",
        };

    internal void Register(SettingsDockEntryRegistry registry)
    {
        registry.Register(
            new CyclingSettingsDockEntry<TouchFrameRateMode>(
                BppSettingsDockOrder.FrameRatePriority,
                "FrameRatePriority",
                language => FrameRate.Resolve(language, L.CurrentMode),
                FrameRateLadder,
                _ => FrameRateMode,
                (_, mode) => _frameRate.Value = SerializeFrameRateMode(mode),
                mode => mode != TouchFrameRateMode.Battery30,
                (mode, language) =>
                    (
                        mode switch
                        {
                            TouchFrameRateMode.Auto => Auto,
                            TouchFrameRateMode.Smooth60 => Smooth,
                            TouchFrameRateMode.Game => Game,
                            _ => Battery,
                        }
                    ).Resolve(language, L.CurrentMode)
            )
        );
        registry.Register(TouchRenderScaleSetting.DockEntry(_renderScale));
        registry.Register(
            CyclingSettingsDockEntry<bool>.Toggle(
                BppSettingsDockOrder.KeepScreenAwake,
                "KeepScreenAwake",
                language => KeepAwake.Resolve(language, L.CurrentMode),
                _ => _keepScreenAwake.Value,
                (_, enabled) => _keepScreenAwake.Value = enabled
            )
        );
    }
}

internal sealed class TouchAdaptiveFrameRate
{
    internal const float BoostHoldSeconds = 0.3f;
    private const float ExpiryEpsilonSeconds = 0.0001f;
    private float _boostRemaining;

    internal int Tick(
        TouchFrameRateMode mode,
        float deltaTime,
        bool hasInput,
        int gameTargetFps = 60
    )
    {
        if (mode != TouchFrameRateMode.Auto)
        {
            _boostRemaining = 0f;
            return mode switch
            {
                TouchFrameRateMode.Smooth60 => 60,
                TouchFrameRateMode.Game => Math.Clamp(gameTargetFps, 30, 120),
                _ => 30,
            };
        }

        if (hasInput)
        {
            _boostRemaining = BoostHoldSeconds;
        }
        else if (_boostRemaining > 0f)
        {
            _boostRemaining -= Math.Max(0f, deltaTime);
            if (_boostRemaining <= ExpiryEpsilonSeconds)
                _boostRemaining = 0f;
        }

        return _boostRemaining > 0f ? 60 : 30;
    }
}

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

/// <summary>
/// Cooperates with Tempo's <see cref="MobileThermalGovernor"/> and
/// <see cref="MobilePerformancePolicy"/> on iOS so user 30/Auto/60 FPS and RenderScale choices
/// remain authoritative while thermal throttling, Low Power Mode, and idle frame pacing save
/// battery.
/// </summary>
internal sealed class TouchPowerGovernor
{
    private readonly MobileThermalGovernor _thermalGovernor = new();
    private readonly TouchAdaptiveFrameRate _adaptiveFps = new();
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

    internal bool DeferUploads(bool playing) => LowPowerMode || ThermalTier >= 2 || playing;

    internal int ResolveTargetFrameRate(int userTargetFps) =>
        ResolveTargetFrameRate(userTargetFps, _thermalGovernor.Tier, LowPowerMode);

    internal int ResolveTargetFrameRate(
        TouchFrameRateMode mode,
        float deltaTime,
        bool hasInput,
        int gameTargetFps = 60
    ) => ResolveTargetFrameRate(_adaptiveFps.Tick(mode, deltaTime, hasInput, gameTargetFps));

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
    ) =>
        TickIdleFrameInterval(
            unscaledDeltaTime,
            isIdleState,
            pointerActive,
            effectiveTargetFps,
            TouchFrameRateMode.Battery30,
            staticScreen: false
        );

    internal int TickIdleFrameInterval(
        float unscaledDeltaTime,
        bool isIdleState,
        bool pointerActive,
        int effectiveTargetFps,
        TouchFrameRateMode mode,
        bool staticScreen
    )
    {
        _idleSeconds = isIdleState && !pointerActive ? _idleSeconds + unscaledDeltaTime : 0f;
        if (effectiveTargetFps < 30)
            return 1;
        if (LowPowerMode)
            return _idleSeconds < 2.5f ? 1 : 3;

        // When the player explicitly opts into Smooth 60 or Follow game (60-120 FPS), avoid
        // dropping active gameplay screens at 2.5s or ever pacing down to 15 FPS: wait 15s
        // during a run (5s on static menu/end-of-run screens) and hold a 30 FPS floor.
        if (mode is TouchFrameRateMode.Smooth60 or TouchFrameRateMode.Game)
        {
            var delay = staticScreen ? 5f : 15f;
            if (_idleSeconds < delay)
                return 1;
            return Math.Max(1, effectiveTargetFps / MobilePerformancePolicy.IdleRenderRate);
        }

        if (_idleSeconds < 2.5f)
            return 1;
        if (_idleSeconds < 20f)
            return 2;
        return effectiveTargetFps <= 30
            ? 3
            : Math.Max(2, (int)Math.Round(effectiveTargetFps / 15f));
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
    private int _lastDesiredFps;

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

    // Immediate FPS transitions (such as Auto mode touch boost/drop) bypass the 1 Hz quality gate.
    internal bool ShouldApplyFrameRateNow(int desiredFps, bool qualityCheckDue)
    {
        var changed = desiredFps != _lastDesiredFps;
        if (!changed && !qualityCheckDue)
            return false;
        _lastDesiredFps = desiredFps;
        return true;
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
    private UrpUpscalingAdapter.UrpAssetSurface? _asset;
    private float _originalScale;
    private readonly TouchRenderSchedule _schedule = new();
    private float _lastTickTime;
    private bool _hasLastTickTime;
    private readonly int _originalSleep = Screen.sleepTimeout;
    private float _sinceInput;
    private Scene _scene;
    private AppState? _state;
    private string? _initialQualityLog;
    private string? _initialUrpLog;
    internal static bool LowPowerMode { get; private set; }
    internal static bool DeferUploads { get; private set; }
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

    internal static bool IsPlayingCombatOrReplay(AppState? state) =>
        Data.IsInCombat || state is ReplayState or PVPCombatState;

    private int ReadGamePreferredFrameRateAndSync()
    {
        try
        {
            var prefs = PlayerPreferences.Data;
            if (prefs == null)
                return 60;
            var current = (prefs.TargetFramerate, prefs.VideoSynchronization);
            if (_lastObservedGameRate is { } previous && previous != current)
                settings.SetFrameRateMode(
                    TouchGraphicsSettings.ModeForGamePreference(
                        current.TargetFramerate,
                        current.VideoSynchronization
                    )
                );
            _lastObservedGameRate = current;
            var refreshRate = Mathf.RoundToInt(
                (float)Screen.currentResolution.refreshRateRatio.value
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

        var gameTargetFps = ReadGamePreferredFrameRateAndSync();
        var mode = settings.FrameRateMode;
        var input = HasInput();
        _sinceInput = input ? 0f : _sinceInput + deltaTime;
        var state = AppState.CurrentState;
        var playing = IsPlayingCombatOrReplay(state);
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
            LowPowerMode = _powerGovernor.LowPowerMode;
            DeferUploads = _powerGovernor.DeferUploads(playing);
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

        var sleep = TouchPowerGovernor.SleepPolicy(
            _sinceInput,
            settings.KeepScreenAwake,
            playing,
            _downloadProbe.IsDownloading(),
            LowPowerMode
        );
        if (Screen.sleepTimeout != sleep)
            Screen.sleepTimeout = sleep;

        var qualityCheckDue = _schedule.ApplyIntervalAndCheckQuality(
            now,
            policyChanged,
            interval,
            _powerGovernor == null ? 1 : OnDemandRendering.renderFrameInterval,
            static value => OnDemandRendering.renderFrameInterval = value
        );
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

        var targetScale =
            _powerGovernor != null
                ? _powerGovernor.ResolveRenderScale(settings.RenderScale)
                : settings.RenderScale;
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
        }
        if (!Mathf.Approximately(_asset.RenderScale, target))
            _asset.RenderScale = target;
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
            _asset.RenderScale = _originalScale;
        _asset = null;
    }

    public void Dispose()
    {
        LowPowerMode = false;
        DeferUploads = false;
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
