using BazaarPlusPlus.Android.Collection;
using BazaarPlusPlus.Android.Game;
using BazaarPlusPlus.Android.Host;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidPowerGovernorTests
{
    [Theory]
    [InlineData(30, 3)]
    [InlineData(60, 4)]
    [InlineData(90, 6)]
    [InlineData(120, 8)]
    public void Idle_steps_scale_with_frame_target(int fps, int deep)
    {
        var p = new AndroidPowerPolicy();
        Assert.Equal(1, p.Interval(2.49f, fps, false, false));
        Assert.Equal(2, p.Interval(2.5f, fps, false, false));
        Assert.Equal(2, p.Interval(19.99f, fps, false, false));
        Assert.Equal(deep, p.Interval(20, fps, false, false));
        Assert.Equal(3, p.Interval(3, fps, true, false));
        Assert.Equal(1, p.Interval(25, fps, true, true));
        p.Wake(26);
        Assert.Equal(1, p.Interval(26, fps, false, false));
        Assert.False(p.Boost(26));
        p.Input(40);
        Assert.Equal(1, p.Interval(40, fps, true, false));
        Assert.True(p.Boost(40.29f));
        Assert.False(p.Boost(40.31f));
    }

    [Fact]
    public void External_interval_permanently_retires_writes_even_on_wake()
    {
        var p = new AndroidPowerPolicy();
        Assert.True(p.ShouldWrite(1, 2));
        p.Written(2);
        Assert.False(p.ShouldWrite(2, 2));
        Assert.True(p.ShouldWrite(2, 1));
        Assert.False(p.ShouldWrite(4, 1));
        Assert.True(p.Yielded);
        Assert.False(p.ShouldWrite(1, 3));
        Assert.False(new AndroidPowerPolicy().ShouldWrite(2, 1));
    }

    [Fact]
    public void A_native_reset_ends_ownership_of_the_previous_interval()
    {
        var p = new AndroidPowerPolicy();
        p.Written(2);
        Assert.False(p.ShouldWrite(1, 1));
        Assert.False(p.ShouldWrite(2, 1));
        Assert.True(p.Yielded);
    }

    [Theory]
    [InlineData(true, 60)]
    [InlineData(false, 150)]
    public void Sleep_respects_grace_and_exemptions(bool saver, int seconds)
    {
        var p = new AndroidPowerPolicy();
        p.Input(5);
        Assert.True(p.StayAwake(4 + seconds, saver, false, () => false, false));
        p.StateChanged(5 + seconds);
        Assert.Equal(1, p.Interval(5 + seconds, 60, saver, false));
        Assert.False(p.StayAwake(5 + seconds, saver, false, () => false, false));
        Assert.True(p.StayAwake(200, saver, true, () => false, false));
        Assert.True(p.StayAwake(200, saver, false, () => true, false));
        Assert.True(p.StayAwake(200, saver, false, () => false, true));
    }

    [Fact]
    public void Asset_unload_is_safe_and_rate_limited()
    {
        var p = new AndroidPowerPolicy();
        Assert.False(p.TryUnload(0, true));
        Assert.True(p.TryUnload(1, false));
        Assert.False(p.TryUnload(30, false));
        Assert.True(p.TryUnload(31, false));
    }

    [Theory]
    [InlineData(144, 0, false, 120)]
    [InlineData(165, 45, false, 45)]
    [InlineData(60, 45, true, 30)]
    [InlineData(60, 20, true, 20)]
    [InlineData(30, 60, false, 30)]
    [InlineData(-1, 0, true, 30)]
    public void Caps_only_tighten(int fps, int thermal, bool saver, int expected) =>
        Assert.Equal(expected, AndroidFramePolicy.Target(fps, thermal, saver));

    [Fact]
    public void Only_auto_boosts_during_cool_input()
    {
        Assert.Equal(0, AndroidFramePolicy.Request("Game", true, false));
        Assert.Equal(30, AndroidFramePolicy.Request("30", true, false));
        Assert.Equal(60, AndroidFramePolicy.Request("60", false, false));
        Assert.Equal(60, AndroidFramePolicy.Request("Auto", true, false));
        Assert.Equal(30, AndroidFramePolicy.Request("Auto", true, true));
        Assert.Equal(30, AndroidFramePolicy.Request("Auto", false, false));
    }

    [Fact]
    public void Warmup_accepts_normal_frames_and_suppression_survives_until_open()
    {
        Assert.Equal(0.02f, AndroidCollectionCatalog.SlowFrameSeconds(120));
        Assert.Equal(1.25f / 30, AndroidCollectionCatalog.SlowFrameSeconds(30));
        Assert.True(1f / 30 < AndroidCollectionCatalog.SlowFrameSeconds(-1));
        var suppressed = true;
        Assert.False(AndroidTouchUi.CanWarm(false, false, ref suppressed));
        Assert.False(AndroidTouchUi.CanWarm(true, true, ref suppressed));
        Assert.False(AndroidTouchUi.CanWarm(false, true, ref suppressed));
        Assert.True(AndroidTouchUi.CanWarm(false, false, ref suppressed));
    }

    [Theory]
    [InlineData(60, 30, 0, 30)]
    [InlineData(60, 15, 0, 15)]
    [InlineData(30, 15, 0, 15)]
    [InlineData(60, 30, 15, 15)]
    [InlineData(60, 15, 30, 15)]
    public void Thermal_probe_limits_explicit_modes_even_without_a_running_controller(
        int request,
        int probeCap,
        int controllerCap,
        int expected
    )
    {
        Assert.Equal(
            AndroidFrameControl.TargetOnly,
            AndroidFramePolicy.Control(request, false, false, false)
        );
        var cap = AndroidFramePolicy.TightestCap(probeCap, controllerCap);
        Assert.Equal(expected, AndroidFramePolicy.Target(request, cap, false));
    }

    [Fact]
    public void Saver_holds_then_releases_native_scaling_in_game_mode_without_priority()
    {
        var request = AndroidFramePolicy.Request("Game", false, false);
        Assert.Equal(
            AndroidFrameControl.Game,
            AndroidFramePolicy.Control(request, false, false, true)
        );
        Assert.Equal(
            AndroidFrameControl.Hold,
            AndroidFramePolicy.Control(request, false, true, true)
        );
        Assert.Equal(
            AndroidFrameControl.Game,
            AndroidFramePolicy.Control(request, false, false, true)
        );
        Assert.Equal(
            AndroidFrameControl.TargetOnly,
            AndroidFramePolicy.Control(request, false, true, false)
        );
    }

    [Theory]
    [InlineData(false, 150)]
    [InlineData(true, 60)]
    public void Hands_free_fight_and_capture_leave_a_full_grace_period_in_the_lobby(
        bool saver,
        int grace
    )
    {
        var policy = new AndroidPowerPolicy();
        policy.Input(0);
        Assert.True(policy.StayAwake(300, saver, true, () => false, false));
        policy.StateChanged(301);
        Assert.True(policy.StayAwake(500, saver, true, () => false, false));
        policy.StateChanged(501);
        Assert.True(policy.StayAwake(499 + grace, saver, false, () => false, false));
        Assert.False(policy.StayAwake(500 + grace, saver, false, () => false, false));
    }

    [Fact]
    public void Hand_edited_scale_below_urp_minimum_preserves_original()
    {
        var original = new AndroidPipelineQuality(.85f, 2, 1, 20, 1024, true);
        var applied = original.Limit(5, false);
        Assert.Equal(.1f, applied.Scale);
        var readBack = applied with { Scale = .1f };
        Assert.Equal(original, readBack.Rebase(applied, original));
    }

    [Fact]
    public void Pipeline_restores_owned_fields_and_keeps_native_reductions()
    {
        var original = new AndroidPipelineQuality(1, 4, 4, 50, 2048, true);
        var normal = original.Limit(80, false);
        Assert.Equal(new AndroidPipelineQuality(.8f, 2, 1, 20, 1024, true), normal);
        var low = original.Limit(80, true);
        Assert.Equal(normal with { Samples = 1, Soft = false }, low);
        Assert.Equal(original, low.Rebase(low, original));
        var native = low with { Distance = 10, Scale = .5f };
        Assert.Equal(original with { Distance = 10, Scale = .5f }, native.Rebase(low, original));
        Assert.Equal(native, native.Limit(80, false));
    }
}
