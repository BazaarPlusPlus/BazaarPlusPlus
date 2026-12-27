namespace BazaarPlusPlus.Core.Performance;

/// <summary>Mobile power decisions given host clocks, preferences and native thermal limits.</summary>
public static class MobilePowerPolicy
{
    public const float TouchBoostHoldSeconds = 0.3f;
    public const float IdleStartDelaySeconds = 2.5f;
    public const float DeepIdleDelaySeconds = 20f;
    public const float LowPowerAwakeSeconds = 60f;
    public const float NormalAwakeSeconds = 150f;
    public const int LowPowerFrameRateCap = 30;
    public const int HighThermalTierThreshold = 2;
    public const int MaxPreferenceFrameRate = 120;
    public const float LowPowerRenderScaleCap = 0.5f;

    private const float ExpiryEpsilonSeconds = 0.0001f;

    public static bool ShouldDeferBackgroundWork(
        bool lowPowerOrSaver,
        bool highThermal,
        bool playing
    ) => lowPowerOrSaver || highThermal || playing;

    public static bool ShouldKeepAwake(
        float sinceActivitySeconds,
        bool keepAwake,
        bool playing,
        bool downloading,
        bool lowPowerOrSaver
    ) =>
        keepAwake
        || playing
        || downloading
        || sinceActivitySeconds < (lowPowerOrSaver ? LowPowerAwakeSeconds : NormalAwakeSeconds);

    // A native download probe is only needed when the screen could otherwise sleep.
    public static bool ShouldKeepAwake(
        float sinceActivitySeconds,
        bool keepAwake,
        bool playing,
        Func<bool> downloading,
        bool lowPowerOrSaver
    ) =>
        ShouldKeepAwake(sinceActivitySeconds, keepAwake, playing, false, lowPowerOrSaver)
        || downloading();

    public static bool IsTouchBoostActive(float sinceInputSeconds) =>
        sinceInputSeconds < TouchBoostHoldSeconds;

    // Only accumulated frame deltas need a tolerance for rounding at the end of the hold.
    public static float TickTouchBoost(float remaining, float deltaTime, bool hasInput)
    {
        if (hasInput)
            return TouchBoostHoldSeconds;
        remaining -= Math.Max(0f, deltaTime);
        return remaining <= ExpiryEpsilonSeconds ? 0f : remaining;
    }

    public static int AdaptiveFrameRate(bool boost, bool highThermal) =>
        boost && !highThermal ? 60 : 30;

    public static int TightestFrameRateCap(int first, int second) =>
        first > 0 && second > 0 ? Math.Min(first, second) : Math.Max(first, second);

    public static int ClampPreferenceFrameRate(int fps) => Math.Min(fps, MaxPreferenceFrameRate);

    // A native resolver may have already applied heat limits. Preserve its uncapped sentinel.
    public static int ApplyLowPowerFrameRateCap(int effective, bool lowPowerMode) =>
        lowPowerMode ? Math.Min(effective, LowPowerFrameRateCap) : effective;

    // For a raw preference, even an uncapped request must honor an active saver or thermal cap.
    public static int ResolveTargetFrameRate(int preferred, int thermalCap, bool lowPowerOrSaver)
    {
        var cap = ApplyLowPowerFrameRateCap(
            thermalCap > 0 ? thermalCap : int.MaxValue,
            lowPowerOrSaver
        );
        if (preferred <= 0)
            return cap == int.MaxValue ? preferred : ClampPreferenceFrameRate(cap);
        return Math.Min(ClampPreferenceFrameRate(preferred), cap);
    }

    public static float? ResolveRenderScale(
        float? userRenderScale,
        float thermalScaleCap,
        bool lowPowerMode
    )
    {
        var cap = lowPowerMode
            ? Math.Min(thermalScaleCap, LowPowerRenderScaleCap)
            : thermalScaleCap;
        if (userRenderScale is null)
            return cap < 0.999f ? cap : null;
        return Math.Min(userRenderScale.Value, cap);
    }

    public static int TouchIdleFrameInterval(
        float idleSeconds,
        int fps,
        bool lowPowerMode,
        bool preserveSmoothness,
        bool staticScreen
    )
    {
        if (fps < 30)
            return 1;
        if (preserveSmoothness && !lowPowerMode)
        {
            // Explicit smooth/game modes keep a 30 FPS floor and wait longer during a run.
            var delay = staticScreen ? 5f : 15f;
            return idleSeconds < delay ? 1 : Math.Max(1, fps / 30);
        }
        return IdleFrameInterval(idleSeconds, lowPowerMode);
    }

    public static int ScaledIdleFrameInterval(float idleSeconds, int fps, bool saver, bool panel)
    {
        if (panel)
            return fps > 30 && idleSeconds >= 5f ? 2 : 1;
        return IdleFrameInterval(idleSeconds, saver, scaleToFps: fps);
    }

    private static int IdleFrameInterval(
        float idleSeconds,
        bool lowPowerOrSaver,
        int? scaleToFps = null
    )
    {
        if (idleSeconds < IdleStartDelaySeconds)
            return 1;
        if (lowPowerOrSaver)
            return 3;
        if (idleSeconds < DeepIdleDelaySeconds)
            return 2;
        return scaleToFps is > 30 ? Math.Max(2, (int)Math.Round(scaleToFps.Value / 15f)) : 3;
    }
}
