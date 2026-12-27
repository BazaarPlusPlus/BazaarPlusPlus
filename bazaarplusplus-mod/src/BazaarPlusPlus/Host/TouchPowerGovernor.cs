using BazaarPlusPlus.Core.Performance;
using TheBazaar.QualityFramework;

namespace BazaarPlusPlus.Host;

internal sealed class TouchAdaptiveFrameRate
{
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
                TouchFrameRateMode.Game => Math.Max(
                    30,
                    MobilePowerPolicy.ClampPreferenceFrameRate(gameTargetFps)
                ),
                _ => 30,
            };
        }

        _boostRemaining = MobilePowerPolicy.TickTouchBoost(_boostRemaining, deltaTime, hasInput);
        // The native thermal resolver caps the request after mode selection.
        return MobilePowerPolicy.AdaptiveFrameRate(_boostRemaining > 0f, highThermal: false);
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

    internal bool DeferUploads(bool playing) =>
        MobilePowerPolicy.ShouldDeferBackgroundWork(
            LowPowerMode,
            ThermalTier >= MobilePowerPolicy.HighThermalTierThreshold,
            playing
        );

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
        return MobilePowerPolicy.ApplyLowPowerFrameRateCap(effective, lowPowerMode);
    }

    internal float? ResolveRenderScale(float? userRenderScale) =>
        ResolveRenderScale(userRenderScale, _thermalGovernor.Tier, LowPowerMode);

    internal static float? ResolveRenderScale(
        float? userRenderScale,
        int thermalTier,
        bool lowPowerMode = false
    ) =>
        MobilePowerPolicy.ResolveRenderScale(
            userRenderScale,
            MobilePerformancePolicy.ThermalRenderScaleCap(thermalTier),
            lowPowerMode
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
        return MobilePowerPolicy.TouchIdleFrameInterval(
            _idleSeconds,
            effectiveTargetFps,
            LowPowerMode,
            mode is TouchFrameRateMode.Smooth60 or TouchFrameRateMode.Game,
            staticScreen
        );
    }

    internal static bool ShouldKeepAwake(
        float sinceInput,
        bool keepAwake,
        bool playing,
        bool downloading,
        bool lowPower
    ) => MobilePowerPolicy.ShouldKeepAwake(sinceInput, keepAwake, playing, downloading, lowPower);
}

internal sealed class TouchRenderSchedule
{
    private float _nextCheck;
    private int _lastDesiredFps;

    // The interval is reconciled every frame, even when the quality check isn't due.
    internal (int? IntervalToApply, bool CheckQuality) Tick(
        float now,
        bool policyChanged,
        int desired,
        int actual
    )
    {
        var checkQuality = policyChanged || now >= _nextCheck;
        if (checkQuality)
            _nextCheck = now + 1f;
        return (desired != actual ? desired : null, checkQuality);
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
