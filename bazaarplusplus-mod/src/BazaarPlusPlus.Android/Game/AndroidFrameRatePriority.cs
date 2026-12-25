using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppTheBazaar.QualityFramework;
using UnityEngine;

namespace BazaarPlusPlus.Android.Game;

// The mod's own main-thread work can trigger the game's frame-cap scaler. Adaptive Performance uses
// separate scalers.
internal sealed class AndroidFrameRatePriority(
    AndroidSettings preferences,
    AndroidPowerGovernor power
) : IDisposable
{
    private const float IntervalSeconds = 1f;

    private (int Request, bool Saver, bool Priority, int ThermalCap) _lastRequest;
    private int? _originalTarget;
    private int _writtenTarget;
    private readonly List<QualitySettingsSO.QualitySettings> _held = new();
    private PerformanceController? _controller;
    private float _nextAt;

    public void Tick(float now)
    {
        var request = AndroidFramePolicy.Request(
            preferences.FrameRateMode.Value,
            power.Boost,
            power.HighThermal
        );
        var saver = power.BatterySaver;
        var key = (request, saver, Priority: preferences.FrameRatePriority.Value, power.ThermalCap);
        if (
            now < _nextAt
            && key == _lastRequest
            && (!saver || Application.targetFrameRate is > 0 and <= 30)
        )
            return;
        _lastRequest = key;
        _nextAt = now + IntervalSeconds;

        var controller = Controller();
        var canHold = controller != null && !controller._adaptivePerformanceIsActive;
        var control = AndroidFramePolicy.Control(request, key.Priority, saver, canHold);
        if (control == AndroidFrameControl.Game)
        {
            Release(controller);
            return;
        }

        var preferred = request > 0 ? request : PreferenceFrameRate();
        if (!(key.Priority && canHold) && request == 0 && Application.targetFrameRate > 0)
            preferred = Application.targetFrameRate;
        var target = AndroidFramePolicy.Target(preferred, ThermalCap(controller), saver);
        _originalTarget ??= Application.targetFrameRate;
        if (control == AndroidFrameControl.Hold)
            Hold(controller!, target);
        else if (_held.Count != 0)
            ReleaseSettings(controller);

        if (target <= 0)
            return;
        if (Application.targetFrameRate != target)
            Application.targetFrameRate = target;
        _writtenTarget = target;
        if (controller != null)
            SyncTiming(controller, target);
    }

    public void Dispose() => Release(_controller);

    private PerformanceController? Controller()
    {
        if (_controller != null)
            return _controller;
        var found = UnityEngine.Object.FindFirstObjectByType<PerformanceController>();
        if (found == null || !found._isInitialized)
            return null;
        _controller = found;
        var settings = found._currentQualitySetting;
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.frame_rate.controller_found"),
            ("adaptive_performance", found._adaptivePerformanceIsActive),
            ("quality", settings?.GameQuality.ToString() ?? "none"),
            ("dynamic_frame_capping", settings?.DynamicFrameCapping ?? false),
            ("dynamic_resolution", settings?.DynamicScaleResolution ?? false),
            ("min_frame_rate", settings?.MinFrameRate ?? 0),
            ("frame_rate_steps", settings?.FrameRateSteps ?? 0),
            ("min_resolution", settings?.MinResolution ?? 0f),
            ("target_frame_rate", Application.targetFrameRate),
            ("preference_frame_rate", PreferenceFrameRate())
        );
        return found;
    }

    // ApplySettings can destroy the scaler while priority is held. The controller's
    // governor retains the native tier (including its cooldown) across that change.
    private int ThermalCap(PerformanceController? controller)
    {
        if (controller == null)
            return power.ThermalCap;
        var tierCap = MobilePerformancePolicy.ThermalFrameRateCap(
            controller._thermalGovernor?.Tier ?? 0
        );
        var scaler = controller._frameCappingScaler;
        var scalerCap = scaler == null ? 0 : scaler.ThermalCapFps;
        return AndroidFramePolicy.TightestCap(
            power.ThermalCap,
            AndroidFramePolicy.TightestCap(tierCap, scalerCap)
        );
    }

    private void Hold(PerformanceController controller, int target)
    {
        var settings = controller._currentQualitySetting;
        if (settings == null)
            return;

        if (settings.DynamicFrameCapping)
        {
            var dropped = Application.targetFrameRate;
            settings.DynamicFrameCapping = false;
            if (!_held.Any(held => held.Pointer == settings.Pointer))
                _held.Add(settings);
            controller.ApplySettings();
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.frame_rate.held"),
                ("quality", settings.GameQuality.ToString()),
                ("dropped_frame_rate", dropped),
                ("target_frame_rate", target)
            );
        }
    }

    private static void SyncTiming(PerformanceController controller, int target)
    {
        // The resolution scaler measures the GPU against this; the frame-cap scaler left it at
        // the last frame rate it set.
        var frameTimeMs = 1000f / target;
        if (Math.Abs(controller._targetFrameTimeing - frameTimeMs) > 0.01f)
            controller._targetFrameTimeing = frameTimeMs;
    }

    private void Release(PerformanceController? controller)
    {
        if (_originalTarget is not { } original)
            return;
        _originalTarget = null;
        if (Application.targetFrameRate == _writtenTarget)
            Application.targetFrameRate = original;
        ReleaseSettings(controller);
        var cap = ThermalCap(controller);
        if (cap > 0 && (Application.targetFrameRate <= 0 || Application.targetFrameRate > cap))
            Application.targetFrameRate = cap;
        if (controller != null && Application.targetFrameRate > 0)
            SyncTiming(controller, Application.targetFrameRate);
    }

    private void ReleaseSettings(PerformanceController? controller)
    {
        if (_held.Count == 0)
            return;
        foreach (var settings in _held)
            settings.DynamicFrameCapping = true;
        _held.Clear();
        if (controller != null)
            controller.ApplySettings();
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.frame_rate.released"),
            ("target_frame_rate", Application.targetFrameRate)
        );
    }

    // Avoid the UI-scale notification raised by PlayerPreferences.Apply.
    private static int PreferenceFrameRate()
    {
        var data = Il2Cpp.PlayerPreferences.Data;
        if (data == null)
            return 0;
        return AndroidFramePolicy.Preference(
            data.VideoSynchronization
                ? (int)Math.Round(Screen.currentResolution.refreshRateRatio.value)
                : data.TargetFramerate
        );
    }
}

internal enum AndroidFrameControl
{
    Game,
    TargetOnly,
    Hold,
}

internal static class AndroidFramePolicy
{
    private const int MaxPreferenceFrameRate = 120;

    public static AndroidFrameControl Control(int request, bool priority, bool saver, bool canHold)
    {
        if (request == 0 && !saver && !(priority && canHold))
            return AndroidFrameControl.Game;
        return canHold ? AndroidFrameControl.Hold : AndroidFrameControl.TargetOnly;
    }

    public static int TightestCap(int first, int second) =>
        first > 0 && second > 0 ? Math.Min(first, second) : Math.Max(first, second);

    public static int Preference(int fps) => Math.Min(fps, MaxPreferenceFrameRate);

    public static int Request(string mode, bool boost, bool hot) =>
        mode switch
        {
            "30" => 30,
            "Auto" => boost && !hot ? 60 : 30,
            "60" => 60,
            _ => 0,
        };

    public static int Target(int preferred, int thermal, bool saver)
    {
        var cap = Math.Min(thermal > 0 ? thermal : int.MaxValue, saver ? 30 : int.MaxValue);
        if (preferred <= 0)
            return cap == int.MaxValue ? preferred : Preference(cap);
        return Math.Min(Preference(preferred), cap);
    }
}
