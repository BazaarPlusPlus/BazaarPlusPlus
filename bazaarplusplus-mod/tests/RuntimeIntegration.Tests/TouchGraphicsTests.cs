using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Patches.ScreenFill;
using UnityEngine;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class TouchGraphicsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose()
    {
        L.Reset();
        File.Delete(_path);
    }

    [Fact]
    public void Touch_choices_apply_and_persist_without_a_desktop_graphics_controller()
    {
        L.Install(() => "en", () => BppChineseLocaleMode.Mainland);
        var store = IniSettingsStore.Open(_path);
        var config = new BppSettings(store, SettingsPlatform.Mobile);
        var graphics = new TouchGraphicsSettings(store);
        var registry = new SettingsDockEntryRegistry();
        graphics.Register(registry);
        var rows = registry
            .MaterializeWithOrder(config)
            .ToDictionary(x => x.Definition.Key, x => x.Definition);
        Assert.False(config.KeepScreenAwakeConfig!.Value);
        rows["KeepScreenAwake"].WriteToggle!(true);
        Assert.True(
            new BppSettings(IniSettingsStore.Open(_path), SettingsPlatform.Mobile)
                .KeepScreenAwakeConfig!
                .Value
        );
        var rate = rows["FrameRatePriority"];
        var scale = rows["RenderScale"];
        Assert.Equal(30, graphics.TargetFrameRate);
        Assert.Null(graphics.RenderScale);
        Assert.Equal(
            new[] { "100%", "80%", "67%", "50%" },
            scale.ResolveChoiceState!("en").Options
        );
        Assert.Equal(2, rate.ResolveChoiceState!("en").Options.Count);
        rate.SelectStandardChoice!(1);
        Assert.Equal(60, graphics.TargetFrameRate);
        scale.SelectStandardChoice!(1);
        Assert.Equal(0.8f, graphics.RenderScale);
        scale.SelectStandardChoice(2);
        var restored = new TouchGraphicsSettings(IniSettingsStore.Open(_path));
        Assert.Equal(0.67f, restored.RenderScale);
        Assert.Equal(60, restored.TargetFrameRate);
        scale.SelectStandardChoice(3);
        Assert.Equal(0.5f, graphics.RenderScale);
        scale.SelectStandardChoice(0);
        rate.SelectStandardChoice(0);
        Assert.Null(graphics.RenderScale);
        Assert.Equal(30, graphics.TargetFrameRate);
    }

    [Theory]
    [InlineData(-100, 0.5f)]
    [InlineData(150, null)]
    public void Out_of_range_config_is_clamped_before_application(int percent, float? target)
    {
        File.WriteAllText(_path, $"[Graphics]\nRenderScale = {percent}\n");
        var settings = new TouchGraphicsSettings(IniSettingsStore.Open(_path));
        Assert.Equal(target, settings.RenderScale);
    }

    [Fact]
    public void Ios_defaults_render_scale_to_67_percent_while_allowing_100_80_67_50_selection()
    {
        HostPlatformKey.UseIos();
        try
        {
            var store = IniSettingsStore.Open(_path);
            var graphics = new TouchGraphicsSettings(store);
            Assert.Equal(30, graphics.TargetFrameRate);
            Assert.Equal(0.67f, graphics.RenderScale);

            var config = new BppSettings(store, SettingsPlatform.Mobile);
            var registry = new SettingsDockEntryRegistry();
            graphics.Register(registry);
            var scale = registry
                .MaterializeWithOrder(config)
                .Single(x => x.Definition.Key == "RenderScale")
                .Definition;

            // User can still switch to 100%, 80%, or 50%
            scale.SelectStandardChoice!(0);
            Assert.Null(graphics.RenderScale);
            scale.SelectStandardChoice(1);
            Assert.Equal(0.8f, graphics.RenderScale);
            scale.SelectStandardChoice(3);
            Assert.Equal(0.5f, graphics.RenderScale);
            scale.SelectStandardChoice(2);
            Assert.Equal(0.67f, graphics.RenderScale);
        }
        finally
        {
            HostPlatformKey.ResetForTests();
        }
    }

    [Fact]
    public void Touch_power_governor_cooperates_with_user_fps_render_scale_thermal_and_idle_pacing()
    {
        var governor = new TouchPowerGovernor();
        var thermalState = 0;
        var lowPower = 0;

        // Initial poll at nominal thermal state
        governor.PollThermal(0f, () => thermalState, () => lowPower);
        Assert.Equal(0, governor.ThermalTier);
        Assert.Equal(60, governor.ResolveTargetFrameRate(60));
        Assert.Equal(30, governor.ResolveTargetFrameRate(30));
        Assert.Equal(0.8f, governor.ResolveRenderScale(0.8f));
        Assert.Equal(0.67f, governor.ResolveRenderScale(0.67f));
        Assert.Null(governor.ResolveRenderScale(null));

        // Low Power Mode caps 60 -> 30 while leaving 30 unchanged
        lowPower = 1;
        Assert.True(governor.PollThermal(2.1f, () => thermalState, () => lowPower));
        Assert.Equal(30, governor.ResolveTargetFrameRate(60));
        Assert.Equal(30, governor.ResolveTargetFrameRate(30));

        // Thermal tier 2 (Serious) caps FPS to 30 and RenderScale to 0.60
        lowPower = 0;
        thermalState = 2;
        Assert.True(governor.PollThermal(2.1f, () => thermalState, () => lowPower));
        Assert.Equal(2, governor.ThermalTier);
        Assert.Equal(30, governor.ResolveTargetFrameRate(60));
        Assert.Equal(0.6f, governor.ResolveRenderScale(0.8f));
        Assert.Equal(0.6f, governor.ResolveRenderScale(0.67f));
        Assert.Equal(0.5f, governor.ResolveRenderScale(0.5f));
        Assert.Equal(0.6f, governor.ResolveRenderScale(null));

        // Thermal tier 3 (Critical) caps FPS to 15 and RenderScale to 0.55
        thermalState = 3;
        Assert.True(governor.PollThermal(2.1f, () => thermalState, () => lowPower));
        Assert.Equal(15, governor.ResolveTargetFrameRate(60));
        Assert.Equal(15, governor.ResolveTargetFrameRate(30));
        Assert.Equal(0.55f, governor.ResolveRenderScale(0.8f));
        Assert.Equal(0.55f, governor.ResolveRenderScale(0.67f));
    }

    [Theory]
    [InlineData(30, false, 2, 3)]
    [InlineData(60, false, 2, 4)]
    [InlineData(60, true, 3, 3)]
    [InlineData(30, true, 3, 3)]
    [InlineData(15, false, 1, 1)]
    public void Idle_rendering_tracks_activity_without_changing_the_game_loop(
        int fps,
        bool lowPower,
        int idle,
        int deep
    )
    {
        var governor = new TouchPowerGovernor();
        governor.PollThermal(0, () => 0, () => lowPower ? 1 : 0);
        var target = lowPower ? 30 : fps;
        Assert.Equal(1, governor.TickIdleFrameInterval(2.25f, true, false, target));
        Assert.Equal(idle, governor.TickIdleFrameInterval(.25f, true, false, target));
        Assert.Equal(idle, governor.TickIdleFrameInterval(17.25f, true, false, target));
        Assert.Equal(deep, governor.TickIdleFrameInterval(.25f, true, false, target));
        Assert.Equal(1, governor.TickIdleFrameInterval(0, true, true, target));
        Assert.Equal(idle, governor.TickIdleFrameInterval(3, true, false, target));
        Assert.Equal(1, governor.TickIdleFrameInterval(0, false, false, target));
        Assert.Equal(1, governor.TickIdleFrameInterval(2, true, false, target));
    }

    [Fact]
    public void Interval_is_repaired_and_wakes_within_the_same_quality_check_window()
    {
        var writes = new List<int>();
        var schedule = new TouchRenderSchedule();
        Assert.True(schedule.ApplyIntervalAndCheckQuality(3, false, 2, 1, writes.Add));
        Assert.False(schedule.ApplyIntervalAndCheckQuality(3.03f, false, 2, 2, writes.Add));
        Assert.False(schedule.ApplyIntervalAndCheckQuality(3.06f, false, 2, 1, writes.Add));
        Assert.False(schedule.ApplyIntervalAndCheckQuality(3.09f, false, 1, 2, writes.Add));
        Assert.True(schedule.ApplyIntervalAndCheckQuality(3.12f, true, 1, 1, writes.Add));
        Assert.Equal(new[] { 2, 2, 1 }, writes);
    }

    [Theory]
    [InlineData(149, false, false, false, false, true)]
    [InlineData(150, false, false, false, false, false)]
    [InlineData(59, false, false, false, true, true)]
    [InlineData(60, false, false, false, true, false)]
    [InlineData(200, true, false, false, true, true)]
    [InlineData(200, false, true, false, true, true)]
    [InlineData(200, false, false, true, true, true)]
    public void Sleep_follows_input_and_active_work(
        int seconds,
        bool keep,
        bool playing,
        bool download,
        bool lowPower,
        bool awake
    )
    {
        Assert.Equal(
            awake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting,
            TouchPowerGovernor.SleepPolicy(seconds, keep, playing, download, lowPower)
        );
    }

    [Fact]
    public void Low_power_caps_scale_and_defers_only_background_work_until_recovery()
    {
        var governor = new TouchPowerGovernor();
        governor.PollThermal(0, () => 0, () => 1);
        Assert.Equal(.5f, governor.ResolveRenderScale(null));
        Assert.Equal(.5f, governor.ResolveRenderScale(.8f));
        Assert.Equal(.45f, governor.ResolveRenderScale(.45f));
        Assert.False(CollectionTouchLifecycle.CanWarm(false, .03f, governor.LowPowerMode));

        var runner = new StartupUploadAttemptRunner(new UploadFeedLogState());
        var gate = new StartupUploadAttemptGate(100);
        gate.ArmImmediateAttempt(1);
        var attempts = 0;
        Task<UploadAttemptResult> Upload(CancellationToken _)
        {
            Interlocked.Increment(ref attempts);
            return Task.FromResult(UploadAttemptResult.NoWork());
        }
        runner.Tick(gate, 1, false, Upload, CancellationToken.None, governor.LowPowerMode);
        Assert.True(runner.TryDrainPendingTaskOnShutdown(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, attempts);
        governor.PollThermal(3, () => 0, () => 0);
        Assert.Equal(.8f, governor.ResolveRenderScale(.8f));
        Assert.True(CollectionTouchLifecycle.CanWarm(false, .03f, governor.LowPowerMode));
        runner.Tick(gate, 3, false, Upload, CancellationToken.None, governor.LowPowerMode);
        Assert.True(runner.TryDrainPendingTaskOnShutdown(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Only_explicit_flush_bypasses_power_deferral_and_still_waits_for_run_exit()
    {
        var gate = new StartupUploadAttemptGate(100);
        gate.ArmImmediateAttempt(1, explicitFlush: true);
        Assert.Equal(StartupUploadAttemptDecision.SkipLiveRun, gate.Poll(1, true, true));
        gate.ArmImmediateAttempt(2);
        Assert.Equal(StartupUploadAttemptDecision.Start, gate.Poll(2, false, true));
        Assert.Equal(StartupUploadAttemptDecision.Wait, gate.Poll(200, false, true));
        Assert.Equal(StartupUploadAttemptDecision.Start, gate.Poll(200, false));
    }

    private sealed class ProbeAsset
    {
        public float renderScale => .67f;
        public int broken => throw new InvalidOperationException();
        public static int Quality => 2;
    }

    [Fact]
    public void Probe_isolates_missing_and_throwing_properties()
    {
        Assert.Equal(
            "renderScale=0.67 broken=unavailable absent=unavailable",
            IosQualityProbe.Format(
                typeof(ProbeAsset),
                new ProbeAsset(),
                "renderScale",
                "broken",
                "absent"
            )
        );
        Assert.Equal("Quality=2", IosQualityProbe.Format(typeof(ProbeAsset), null, "Quality"));
    }

    [Theory]
    [InlineData("iPhone16,1", 2556, 1179, false)]
    [InlineData("iPhone16,1", 0, 0, true)]
    [InlineData("iPhone16,1", 1200, 1000, true)]
    [InlineData("iPad13,1", 2400, 1080, true)]
    [InlineData("Fold", 2400, 1080, true)]
    public void Camera_hook_is_optional_only_on_wide_iphones(
        string model,
        int width,
        int height,
        bool required
    ) => Assert.Equal(required, TouchScreenFillCameraPatch.NeedsCameraHook(model, width, height));
}
