using TheBazaar.QualityFramework;

namespace BazaarPlusPlus.Host;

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
            thermalCap = Math.Min(thermalCap, 0.5f);
        if (userRenderScale is null)
            return thermalCap < 0.999f ? thermalCap : null;
        return Math.Min(userRenderScale.Value, thermalCap);
    }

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
        // Battery30 and Auto run at 30 FPS here. Auto's touch boost has long since expired.
        return 3;
    }

    internal static bool ShouldKeepAwake(
        float sinceInput,
        bool keepAwake,
        bool playing,
        bool downloading,
        bool lowPower
    ) => keepAwake || playing || downloading || sinceInput < (lowPower ? 60f : 150f);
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
