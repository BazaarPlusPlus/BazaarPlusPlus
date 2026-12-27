using Xunit;
using static BazaarPlusPlus.Core.Performance.MobilePowerPolicy;

namespace SettingsDockCore.Tests;

public sealed class MobilePowerPolicyTests
{
    [Fact]
    public void Shared_power_limits_are_stable()
    {
        Assert.Equal(0.3f, TouchBoostHoldSeconds);
        Assert.Equal(2.5f, IdleStartDelaySeconds);
        Assert.Equal(20f, DeepIdleDelaySeconds);
        Assert.Equal(60f, LowPowerAwakeSeconds);
        Assert.Equal(150f, NormalAwakeSeconds);
        Assert.Equal(30, LowPowerFrameRateCap);
        Assert.Equal(2, HighThermalTierThreshold);
        Assert.Equal(120, MaxPreferenceFrameRate);
        Assert.Equal(0.5f, LowPowerRenderScaleCap);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, true, true, true)]
    public void Any_power_heat_or_playback_constraint_defers_background_work(
        bool saver,
        bool hot,
        bool playing,
        bool expected
    ) => Assert.Equal(expected, ShouldDeferBackgroundWork(saver, hot, playing));

    [Theory]
    [InlineData(false, 150f)]
    [InlineData(true, 60f)]
    public void Only_probe_for_downloads_when_the_screen_could_sleep(bool saver, float grace)
    {
        var calls = 0;
        bool Probe()
        {
            calls++;
            return true;
        }

        Assert.True(ShouldKeepAwake(grace - 0.01f, false, false, Probe, saver));
        Assert.True(ShouldKeepAwake(grace, true, false, Probe, saver));
        Assert.True(ShouldKeepAwake(grace, false, true, Probe, saver));
        Assert.Equal(0, calls);
        Assert.True(ShouldKeepAwake(grace, false, false, Probe, saver));
        Assert.Equal(1, calls);
        Assert.False(ShouldKeepAwake(grace, false, false, () => false, saver));
        Assert.False(ShouldKeepAwake(grace, false, false, false, saver));
        Assert.True(ShouldKeepAwake(grace, false, false, true, saver));
    }

    [Fact]
    public void Timestamp_boost_expires_at_the_exact_hold_without_delta_tolerance()
    {
        Assert.False(IsTouchBoostActive(float.PositiveInfinity));
        Assert.True(IsTouchBoostActive(0f));
        Assert.True(IsTouchBoostActive(0.29999f));
        Assert.False(IsTouchBoostActive(0.3f));
    }

    [Fact]
    public void Delta_boost_refreshes_on_input_and_expires_despite_rounding()
    {
        Assert.Equal(0f, TickTouchBoost(0f, 0.01f, false));
        var remaining = TickTouchBoost(0f, 1f, true);
        Assert.Equal(0.3f, TickTouchBoost(remaining, -1f, false));
        remaining = TickTouchBoost(remaining, 0.29f, false);
        Assert.True(remaining > 0);
        remaining = TickTouchBoost(remaining, 0.1f, true);
        Assert.Equal(0.3f, remaining);
        remaining = TickTouchBoost(remaining, 0.1f, false);
        remaining = TickTouchBoost(remaining, 0.15f, false);
        Assert.True(remaining > 0);
        Assert.Equal(0f, TickTouchBoost(remaining, 0.05f, false));
        Assert.Equal(0f, TickTouchBoost(remaining, 1f, false));
        Assert.Equal(0f, TickTouchBoost(0.0001f, 0f, false));
        Assert.True(TickTouchBoost(0.00011f, 0f, false) > 0);
    }

    [Theory]
    [InlineData(false, false, 30)]
    [InlineData(false, true, 30)]
    [InlineData(true, false, 60)]
    [InlineData(true, true, 30)]
    public void Adaptive_boost_requires_cool_input(bool boost, bool hot, int expected) =>
        Assert.Equal(expected, AdaptiveFrameRate(boost, hot));

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(-1, -2, -1)]
    [InlineData(0, 45, 45)]
    [InlineData(60, 15, 15)]
    public void Tightest_cap_ignores_disabled_limits_in_either_order(
        int first,
        int second,
        int expected
    )
    {
        Assert.Equal(expected, TightestFrameRateCap(first, second));
        Assert.Equal(expected, TightestFrameRateCap(second, first));
    }

    [Theory]
    [InlineData(-1, 0, false, -1)]
    [InlineData(0, -1, false, 0)]
    [InlineData(-1, int.MaxValue, false, -1)]
    [InlineData(0, 0, true, 30)]
    [InlineData(-1, 15, true, 15)]
    [InlineData(0, 144, false, 120)]
    [InlineData(144, 0, false, 120)]
    [InlineData(90, 45, false, 45)]
    [InlineData(60, 45, true, 30)]
    [InlineData(15, 45, true, 15)]
    public void Raw_preferences_respect_active_caps_even_when_uncapped(
        int preferred,
        int thermal,
        bool saver,
        int expected
    ) => Assert.Equal(expected, ResolveTargetFrameRate(preferred, thermal, saver));

    [Fact]
    public void Native_targets_retain_uncapped_sentinels_and_only_preferences_have_a_ceiling()
    {
        Assert.Equal(-1, ApplyLowPowerFrameRateCap(-1, true));
        Assert.Equal(0, ApplyLowPowerFrameRateCap(0, true));
        Assert.Equal(144, ApplyLowPowerFrameRateCap(144, false));
        Assert.Equal(30, ApplyLowPowerFrameRateCap(60, true));
        Assert.Equal(15, ApplyLowPowerFrameRateCap(15, true));
        Assert.Equal(-1, ClampPreferenceFrameRate(-1));
        Assert.Equal(0, ClampPreferenceFrameRate(0));
        Assert.Equal(120, ClampPreferenceFrameRate(144));
    }

    [Theory]
    [InlineData(null, 1f, false, null)]
    [InlineData(null, 0.999f, false, null)]
    [InlineData(null, 0.998f, false, 0.998f)]
    [InlineData(null, 0.6f, true, 0.5f)]
    [InlineData(0.8f, 0.6f, false, 0.6f)]
    [InlineData(0.8f, 0.45f, true, 0.45f)]
    [InlineData(0.4f, 0.6f, true, 0.4f)]
    public void Render_scale_preserves_native_default_and_tighter_limits(
        float? user,
        float thermal,
        bool lowPower,
        float? expected
    ) => Assert.Equal(expected, ResolveRenderScale(user, thermal, lowPower));

    [Theory]
    [InlineData(2.49f, false, 1)]
    [InlineData(2.49f, true, 1)]
    [InlineData(2.5f, true, 3)]
    [InlineData(2.5f, false, 2)]
    [InlineData(19.99f, false, 2)]
    [InlineData(20f, false, 3)]
    public void Both_idle_profiles_share_the_battery_curve(float idle, bool saver, int expected)
    {
        Assert.Equal(expected, TouchIdleFrameInterval(idle, 30, saver, false, false));
        Assert.Equal(expected, ScaledIdleFrameInterval(idle, 30, saver, false));
    }

    [Theory]
    [InlineData(20f, 29, true, false, false, 1)]
    [InlineData(20f, 15, false, true, true, 1)]
    [InlineData(2.5f, 60, true, true, false, 3)]
    [InlineData(4.99f, 60, false, true, true, 1)]
    [InlineData(5f, 60, false, true, true, 2)]
    [InlineData(14.99f, 120, false, true, false, 1)]
    [InlineData(15f, 120, false, true, false, 4)]
    [InlineData(20f, 89, false, true, false, 2)]
    [InlineData(20f, 60, false, false, false, 3)]
    public void Touch_idle_preserves_smooth_gameplay_unless_power_limited(
        float idle,
        int fps,
        bool saver,
        bool smooth,
        bool staticScreen,
        int expected
    ) => Assert.Equal(expected, TouchIdleFrameInterval(idle, fps, saver, smooth, staticScreen));

    [Theory]
    [InlineData(4.99f, 60, true, true, 1)]
    [InlineData(5f, 60, true, true, 2)]
    [InlineData(20f, 30, false, true, 1)]
    [InlineData(20f, 120, false, true, 2)]
    [InlineData(20f, 120, true, false, 3)]
    [InlineData(20f, 15, false, false, 3)]
    [InlineData(20f, 31, false, false, 2)]
    [InlineData(20f, 55, false, false, 4)]
    [InlineData(20f, 90, false, false, 6)]
    [InlineData(20f, 120, false, false, 8)]
    public void Scaled_idle_prioritizes_open_panels_and_aims_for_15_fps_in_deep_idle(
        float idle,
        int fps,
        bool saver,
        bool panel,
        int expected
    ) => Assert.Equal(expected, ScaledIdleFrameInterval(idle, fps, saver, panel));
}
