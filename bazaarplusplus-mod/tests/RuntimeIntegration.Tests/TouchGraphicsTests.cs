using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.GameInterop.GraphicsUpscaling;
using BazaarPlusPlus.GameInterop.RunSnapshot;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using BazaarPlusPlus.Tests;
using BazaarPlusPlus.TestSupport;
using UnityEngine;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class TouchGraphicsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose()
    {
        LocalizationTestBootstrap.Install();
        File.Delete(_path);
    }

    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(1, 0, false, false)]
    [InlineData(0, 1, false, true)]
    [InlineData(2, 0, false, true)]
    [InlineData(3, 0, false, true)]
    [InlineData(0, 0, true, true)]
    public void Ios_uploads_defer_for_low_power_serious_heat_or_playback(
        int thermal,
        int lowPower,
        bool playing,
        bool expected
    )
    {
        var governor = new TouchPowerGovernor();
        governor.PollThermal(0, () => thermal, () => lowPower);
        try
        {
            MobilePowerSignals.Update(governor, playing);
            Assert.Equal(expected, MobilePowerSignals.DeferUploads);
            Assert.Equal(lowPower == 1, MobilePowerSignals.LowPowerMode);
        }
        finally
        {
            MobilePowerSignals.Reset();
        }
        Assert.False(MobilePowerSignals.DeferUploads);
        Assert.False(MobilePowerSignals.LowPowerMode);
    }

    [Fact]
    public void Touch_choices_apply_and_persist_without_a_desktop_graphics_controller()
    {
        L.Install(() => "en", () => BppChineseLocaleMode.Mainland);
        var store = IniSettingsStore.Open(_path);
        var config = new BppSettings(store, SettingsPlatform.Mobile);
        Assert.DoesNotContain("KeepScreenAwake", TestInputs.Scratch(_path));

        var graphics = new TouchGraphicsSettings(store);
        var registry = new SettingsDockEntryRegistry();
        graphics.Register(registry);
        var rows = registry
            .MaterializeWithOrder(config)
            .ToDictionary(x => x.Definition.Key, x => x.Definition);
        Assert.False(graphics.KeepScreenAwake);
        rows["KeepScreenAwake"].WriteToggle!(true);
        Assert.True(new TouchGraphicsSettings(IniSettingsStore.Open(_path)).KeepScreenAwake);

        var rate = rows["FrameRatePriority"];
        var scale = rows["RenderScale"];
        Assert.Equal(TouchFrameRateMode.Battery30, graphics.FrameRateMode);
        Assert.Null(graphics.RenderScale);
        Assert.Equal(
            new[] { "100%", "80%", "67%", "50%" },
            scale.ResolveChoiceState!("en").Options
        );
        Assert.Equal(
            new[] { "30 FPS · Battery saver", "Auto · Adaptive", "60 FPS · Smooth", "Follow game" },
            rate.ResolveChoiceState!("en").Options
        );
        Assert.Equal(
            new[] { "30 帧 · 省电", "自动 · 自适应", "60 帧 · 流畅", "跟随游戏" },
            rate.ResolveChoiceState!("zh-CN").Options
        );
        L.Install(() => "zh-CN", () => BppChineseLocaleMode.Taiwan);
        Assert.Equal(
            new[] { "30 幀 · 省電", "自動 · 自適應", "60 幀 · 流暢", "跟隨遊戲" },
            rate.ResolveChoiceState!("zh-CN").Options
        );

        rate.SelectStandardChoice!(1);
        Assert.Equal(TouchFrameRateMode.Auto, graphics.FrameRateMode);
        Assert.Equal(
            TouchFrameRateMode.Auto,
            new TouchGraphicsSettings(IniSettingsStore.Open(_path)).FrameRateMode
        );

        rate.SelectStandardChoice!(2);
        Assert.Equal(TouchFrameRateMode.Smooth60, graphics.FrameRateMode);
        scale.SelectStandardChoice!(1);
        Assert.Equal(0.8f, graphics.RenderScale);
        scale.SelectStandardChoice(2);
        var restored = new TouchGraphicsSettings(IniSettingsStore.Open(_path));
        Assert.Equal(0.67f, restored.RenderScale);
        Assert.Equal(TouchFrameRateMode.Smooth60, restored.FrameRateMode);
        scale.SelectStandardChoice(3);
        Assert.Equal(0.5f, graphics.RenderScale);
        scale.SelectStandardChoice(0);
        rate.SelectStandardChoice(3);
        Assert.Equal(TouchFrameRateMode.Game, graphics.FrameRateMode);
        Assert.Equal(
            TouchFrameRateMode.Game,
            new TouchGraphicsSettings(IniSettingsStore.Open(_path)).FrameRateMode
        );
        rate.SelectStandardChoice(0);
        Assert.Null(graphics.RenderScale);
        Assert.Equal(TouchFrameRateMode.Battery30, graphics.FrameRateMode);
    }

    [Theory]
    [InlineData("true", "Smooth60")]
    [InlineData("false", "Battery30")]
    [InlineData("Auto", "Auto")]
    [InlineData("60", "Smooth60")]
    [InlineData("30", "Battery30")]
    [InlineData("Game", "Game")]
    [InlineData("120", "Game")]
    public void Legacy_and_current_frame_rate_config_values_load_cleanly(
        string raw,
        string expectedMode
    )
    {
        File.WriteAllText(_path, $"[Graphics]\nFrameRatePriority = {raw}\n");
        var settings = new TouchGraphicsSettings(IniSettingsStore.Open(_path));
        Assert.Equal(Enum.Parse<TouchFrameRateMode>(expectedMode), settings.FrameRateMode);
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
            Assert.Equal(TouchFrameRateMode.Battery30, graphics.FrameRateMode);
            Assert.Equal(0.67f, graphics.RenderScale);

            var config = new BppSettings(store, SettingsPlatform.Mobile);
            var registry = new SettingsDockEntryRegistry();
            graphics.Register(registry);
            var scale = registry
                .MaterializeWithOrder(config)
                .Single(x => x.Definition.Key == "RenderScale")
                .Definition;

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

    [Theory]
    [InlineData(-1, 0, true, -1)]
    [InlineData(0, 1, true, 0)]
    [InlineData(-1, 2, true, 30)]
    [InlineData(0, 3, true, 15)]
    [InlineData(144, 0, false, 144)]
    public void Low_power_caps_the_native_result_after_uncapped_resolution(
        int preferred,
        int tier,
        bool lowPower,
        int expected
    ) =>
        Assert.Equal(
            expected,
            TouchPowerGovernor.ResolveTargetFrameRate(preferred, tier, lowPower)
        );

    [Fact]
    public void Leaving_auto_clears_the_hold_and_game_mode_clamps_both_ends()
    {
        var rate = new TouchAdaptiveFrameRate();
        Assert.Equal(60, rate.Tick(TouchFrameRateMode.Auto, 0, true));
        Assert.Equal(30, rate.Tick(TouchFrameRateMode.Game, 0, true, -1));
        Assert.Equal(30, rate.Tick(TouchFrameRateMode.Auto, 0, false));
        Assert.Equal(120, rate.Tick(TouchFrameRateMode.Game, 0, false, 144));
    }

    [Fact]
    public void Touch_power_governor_cooperates_with_user_fps_render_scale_thermal_and_idle_pacing()
    {
        var governor = new TouchPowerGovernor();
        var thermalState = 0;
        var lowPower = 0;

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
        var mode = fps == 60 ? TouchFrameRateMode.Smooth60 : TouchFrameRateMode.Battery30;
        var target = lowPower ? 30 : fps;
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(2.25f, true, false, target, mode, staticScreen: false)
        );
        Assert.Equal(
            idle,
            governor.TickIdleFrameInterval(.25f, true, false, target, mode, staticScreen: false)
        );
        Assert.Equal(
            idle,
            governor.TickIdleFrameInterval(17.25f, true, false, target, mode, staticScreen: false)
        );
        Assert.Equal(
            deep,
            governor.TickIdleFrameInterval(.25f, true, false, target, mode, staticScreen: false)
        );
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(0, true, true, target, mode, staticScreen: false)
        );
        Assert.Equal(
            idle,
            governor.TickIdleFrameInterval(3, true, false, target, mode, staticScreen: false)
        );
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(0, false, false, target, mode, staticScreen: false)
        );
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(2, true, false, target, mode, staticScreen: false)
        );
    }

    [Fact]
    public void Smooth_and_game_fps_modes_keep_gameplay_fluid_and_floor_idle_pacing_at_30_fps()
    {
        var governor = new TouchPowerGovernor();
        governor.PollThermal(0, () => 0, () => 0);

        // Smooth 60 during active gameplay: stays full 60 FPS past 2.5s and 14s, then floors at 30 FPS (interval 2)
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(
                14f,
                true,
                false,
                60,
                TouchFrameRateMode.Smooth60,
                staticScreen: false
            )
        );
        Assert.Equal(
            2,
            governor.TickIdleFrameInterval(
                1.5f,
                true,
                false,
                60,
                TouchFrameRateMode.Smooth60,
                staticScreen: false
            )
        );
        // Never drops to 15 FPS (interval 4) even after 60s
        Assert.Equal(
            2,
            governor.TickIdleFrameInterval(
                60f,
                true,
                false,
                60,
                TouchFrameRateMode.Smooth60,
                staticScreen: false
            )
        );

        // Static menu/end-of-run screen eases to 30 FPS after 5s; at 120 FPS interval is 4 (30 FPS)
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(
                0f,
                true,
                true,
                120,
                TouchFrameRateMode.Game,
                staticScreen: true
            )
        );
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(
                4.5f,
                true,
                false,
                120,
                TouchFrameRateMode.Game,
                staticScreen: true
            )
        );
        Assert.Equal(
            4,
            governor.TickIdleFrameInterval(
                0.6f,
                true,
                false,
                120,
                TouchFrameRateMode.Game,
                staticScreen: true
            )
        );

        // Follow game resolves 120 FPS when nominal and respects thermal / Low Power Mode caps
        Assert.Equal(
            120,
            governor.ResolveTargetFrameRate(TouchFrameRateMode.Game, 0.016f, false, 120)
        );
        Assert.Equal(
            TouchFrameRateMode.Game,
            TouchGraphicsSettings.ModeForGamePreference(120, videoSynchronization: false)
        );
        Assert.Equal(
            TouchFrameRateMode.Smooth60,
            TouchGraphicsSettings.ModeForGamePreference(60, videoSynchronization: false)
        );
        Assert.Equal(
            TouchFrameRateMode.Battery30,
            TouchGraphicsSettings.ModeForGamePreference(30, videoSynchronization: false)
        );
        Assert.Equal(120, TouchGraphicsSettings.ResolveGamePreferredFrameRate(120, false, 120));
        Assert.Equal(120, TouchGraphicsSettings.ResolveGamePreferredFrameRate(60, true, 120));

        governor.PollThermal(2.5f, () => 2, () => 0);
        Assert.Equal(
            30,
            governor.ResolveTargetFrameRate(TouchFrameRateMode.Game, 0.016f, false, 120)
        );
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
            awake,
            TouchPowerGovernor.ShouldKeepAwake(seconds, keep, playing, download, lowPower)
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

    [Fact]
    public void Ios_quality_probe_event_renders_with_snake_case_fields()
    {
        var rendered = BppLogEventRenderer.Render(
            IosQualityProbe.QualityEvent,
            IosQualityProbe.BuildQualityFields(
                width: 2556,
                height: 1179,
                qualityLevel: 2,
                quality: "antiAliasing=4",
                urp: "renderScale=0.67",
                appliedQuality: "antiAliasing=2",
                appliedUrp: "renderScale=0.67 msaaSampleCount=2"
            ),
            exception: null
        );

        Assert.NotEqual(BppLogEventRenderer.FallbackRecord, rendered);
        Assert.DoesNotContain("logging.render.failed", rendered);
        Assert.Contains("event=touch.ios.quality", rendered);
        Assert.Contains("screen=2556x1179", rendered);
        Assert.Contains("quality_level=2", rendered);
        Assert.Contains("quality=", rendered);
        Assert.Contains("urp=", rendered);
        Assert.Contains("applied_quality=", rendered);
        Assert.Contains("applied_urp=", rendered);
    }

    [Fact]
    public void Screen_fill_camera_listener_handles_only_primary_camera_when_main_is_present()
    {
        var mainCamera = new object();
        var overlayCamera = new object();

        Assert.True(TouchScreenFillCameraListener.ShouldHandleCamera(mainCamera, mainCamera));
        Assert.False(TouchScreenFillCameraListener.ShouldHandleCamera(overlayCamera, mainCamera));
        Assert.True(TouchScreenFillCameraListener.ShouldHandleCamera(overlayCamera, null));
        Assert.False(TouchScreenFillCameraListener.ShouldHandleCamera(null, mainCamera));
        Assert.False(TouchScreenFillCameraListener.ShouldHandleCamera(null, null));
    }

    private sealed class FakeQualitySettings : IQualitySettingsSurface
    {
        public int QualityLevel { get; set; } = 2;
        public int AntiAliasing { get; set; } = 4;
        public ShadowQuality Shadows { get; set; } = ShadowQuality.All;
        public int ShadowCascades { get; set; } = 2;
        public float ShadowDistance { get; set; } = 40f;
        public int GlobalTextureMipmapLimit { get; set; }
        public int AsyncUploadBufferSize { get; set; } = 16;
    }

    private sealed class MultiLevelQualitySettings : IQualitySettingsSurface
    {
        public sealed class LevelState
        {
            public int AntiAliasing { get; set; }
            public ShadowQuality Shadows { get; set; }
            public int ShadowCascades { get; set; }
            public float ShadowDistance { get; set; }
            public int GlobalTextureMipmapLimit { get; set; }
            public int AsyncUploadBufferSize { get; set; } = 16;
        }

        private readonly Dictionary<int, LevelState> _levels;

        public MultiLevelQualitySettings(int initialLevel, Dictionary<int, LevelState> levels)
        {
            QualityLevel = initialLevel;
            _levels = levels;
        }

        public int QualityLevel { get; set; }

        public LevelState Level(int level) => _levels[level];

        public int AntiAliasing
        {
            get => _levels[QualityLevel].AntiAliasing;
            set => _levels[QualityLevel].AntiAliasing = value;
        }

        public ShadowQuality Shadows
        {
            get => _levels[QualityLevel].Shadows;
            set => _levels[QualityLevel].Shadows = value;
        }

        public int ShadowCascades
        {
            get => _levels[QualityLevel].ShadowCascades;
            set => _levels[QualityLevel].ShadowCascades = value;
        }

        public float ShadowDistance
        {
            get => _levels[QualityLevel].ShadowDistance;
            set => _levels[QualityLevel].ShadowDistance = value;
        }

        public int GlobalTextureMipmapLimit
        {
            get => _levels[QualityLevel].GlobalTextureMipmapLimit;
            set => _levels[QualityLevel].GlobalTextureMipmapLimit = value;
        }

        public int AsyncUploadBufferSize
        {
            get => _levels[QualityLevel].AsyncUploadBufferSize;
            set => _levels[QualityLevel].AsyncUploadBufferSize = value;
        }
    }

    [Fact]
    public void InstalledUniversalPipelineSupportsQualityAndSsaoRoundTrips()
    {
        var assembly = System.Reflection.Assembly.Load("Unity.RenderPipelines.Universal.Runtime");
        object New(string name) =>
            UnityFixture.Create(assembly.GetType("UnityEngine.Rendering.Universal." + name, true)!);
        var asset = New("UniversalRenderPipelineAsset");
        var renderer = New("UniversalRendererData");
        var feature = New("ScreenSpaceAmbientOcclusion");
        var data = HarmonyLib.AccessTools.Field(asset.GetType(), "m_RendererDataList");
        var renderers = Array.CreateInstance(data.FieldType.GetElementType()!, 1);
        renderers.SetValue(renderer, 0);
        data.SetValue(asset, renderers);
        var features = HarmonyLib.AccessTools.Field(renderer.GetType(), "m_RendererFeatures");
        var list = (System.Collections.IList)Activator.CreateInstance(features.FieldType)!;
        list.Add(feature);
        features.SetValue(renderer, list);
        var surface = ReflectedUrpQualitySurface.TryCreateUnchecked(
            asset,
            1,
            () => true,
            _ => 2,
            _ => true
        );
        Assert.NotNull(surface);
        var ssao = Assert.Single(surface.SsaoFeatures);
        Assert.Equal(2, ssao.InstanceId);
        void Set(int samples, int count, float distance, int size, bool active)
        {
            surface.MsaaSampleCount = samples;
            surface.ShadowCascadeCount = count;
            surface.ShadowDistance = distance;
            surface.MainLightShadowmapResolution = size;
            surface.SupportsSoftShadows = active;
            ssao.SetActive(active);
            Assert.Equal(samples, surface.MsaaSampleCount);
            Assert.Equal(count, surface.ShadowCascadeCount);
            Assert.Equal(distance, surface.ShadowDistance);
            Assert.Equal(size, surface.MainLightShadowmapResolution);
            Assert.Equal(active, surface.SupportsSoftShadows);
            Assert.Equal(active, ssao.IsActive);
        }
        Set(4, 2, 40, 2048, true);
        Set(1, 1, 10, 512, false);
        Set(4, 2, 40, 2048, true);
    }

    private sealed class FakeUrpAsset
    {
        public int msaaSampleCount { get; set; } = 4;
        public int shadowCascadeCount { get; set; } = 2;
        public float shadowDistance { get; set; } = 40f;
        public int mainLightShadowmapResolution { get; set; } = 2048;
        public bool supportsSoftShadows { get; internal set; } = true;
        public bool supportsCameraOpaqueTexture { get; set; } = true;
        public bool supportsCameraDepthTexture { get; set; } = true;
    }

    private sealed class FieldBackedSoftShadowsUrpAsset
    {
        private bool m_SoftShadowsSupported = true;
        public bool supportsSoftShadows => m_SoftShadowsSupported;
    }

    [Fact]
    public void Ios_quality_surface_is_reused_until_pipeline_changes_or_is_cleared()
    {
        var overrides = new IosQualityOverrides(new FakeQualitySettings());
        var asset = new FakeUrpAsset();
        static ReflectedUrpQualitySurface? Create(FakeUrpAsset source) =>
            ReflectedUrpQualitySurface.TryCreateUnchecked(source, 1, () => true);
        var first = overrides.ResolveSurface(asset, Create);
        Assert.NotNull(first);
        Assert.Same(first, overrides.ResolveSurface(asset, Create));
        Assert.NotSame(first, overrides.ResolveSurface(new FakeUrpAsset(), Create));
        Assert.Null(overrides.ResolveSurface<FakeUrpAsset>(null, Create));
        var next = overrides.ResolveSurface(asset, Create);
        overrides.Dispose();
        Assert.NotSame(next, overrides.ResolveSurface(asset, Create));
    }

    [Fact]
    public void Ios_quality_overrides_cap_msaa_and_shadows_preserve_opaque_depth_and_restore_on_dispose()
    {
        var quality = new FakeQualitySettings();
        var urp1 = new FakeUrpAsset();
        var urp2 = new FakeUrpAsset { msaaSampleCount = 8, mainLightShadowmapResolution = 4096 };
        var surface1 = ReflectedUrpQualitySurface.TryCreateUnchecked(urp1, 101, () => true)!;
        var surface2 = ReflectedUrpQualitySurface.TryCreateUnchecked(urp2, 202, () => true)!;

        var overrides = new IosQualityOverrides(quality);

        // Normal iOS mode disables MSAA and shadows and raises mipmap limit while preserving opaque/depth textures
        overrides.Apply(surface1);
        Assert.Equal(0, quality.AntiAliasing);
        Assert.Equal(ShadowQuality.Disable, quality.Shadows);
        Assert.Equal(1, quality.ShadowCascades);
        Assert.Equal(0f, quality.ShadowDistance);
        Assert.Equal(1, quality.GlobalTextureMipmapLimit);
        Assert.Equal(8, quality.AsyncUploadBufferSize);
        Assert.Equal(1, urp1.msaaSampleCount);
        Assert.Equal(1, urp1.shadowCascadeCount);
        Assert.Equal(0f, urp1.shadowDistance);
        Assert.Equal(256, urp1.mainLightShadowmapResolution);
        Assert.False(urp1.supportsSoftShadows);
        Assert.True(urp1.supportsCameraOpaqueTexture);
        Assert.True(urp1.supportsCameraDepthTexture);

        // Switching URP asset restores the previous asset (including supportsSoftShadows) and applies overrides to the new asset
        overrides.Apply(surface2);
        Assert.Equal(4, urp1.msaaSampleCount);
        Assert.Equal(2, urp1.shadowCascadeCount);
        Assert.Equal(40f, urp1.shadowDistance);
        Assert.Equal(2048, urp1.mainLightShadowmapResolution);
        Assert.True(urp1.supportsSoftShadows);
        Assert.Equal(1, urp2.msaaSampleCount);
        Assert.Equal(1, urp2.shadowCascadeCount);
        Assert.Equal(0f, urp2.shadowDistance);
        Assert.Equal(256, urp2.mainLightShadowmapResolution);
        Assert.False(urp2.supportsSoftShadows);

        // Dispose restores QualitySettings and active URP asset (including supportsSoftShadows) to original defaults
        overrides.Dispose();
        Assert.Equal(4, quality.AntiAliasing);
        Assert.Equal(ShadowQuality.All, quality.Shadows);
        Assert.Equal(2, quality.ShadowCascades);
        Assert.Equal(40f, quality.ShadowDistance);
        Assert.Equal(0, quality.GlobalTextureMipmapLimit);
        Assert.Equal(16, quality.AsyncUploadBufferSize);
        Assert.Equal(8, urp2.msaaSampleCount);
        Assert.Equal(2, urp2.shadowCascadeCount);
        Assert.Equal(40f, urp2.shadowDistance);
        Assert.Equal(4096, urp2.mainLightShadowmapResolution);
        Assert.True(urp2.supportsSoftShadows);
    }

    [Fact]
    public void Ios_quality_overrides_never_raise_already_lower_values()
    {
        var quality = new FakeQualitySettings
        {
            AntiAliasing = 0,
            Shadows = ShadowQuality.Disable,
            ShadowCascades = 0,
            ShadowDistance = 12f,
            GlobalTextureMipmapLimit = 2,
            AsyncUploadBufferSize = 4,
        };
        var urp = new FakeUrpAsset
        {
            msaaSampleCount = 1,
            shadowCascadeCount = 1,
            shadowDistance = 10f,
            mainLightShadowmapResolution = 512,
            supportsSoftShadows = false,
        };
        var surface = ReflectedUrpQualitySurface.TryCreateUnchecked(urp, 1, () => true)!;
        using var overrides = new IosQualityOverrides(quality);

        overrides.Apply(surface);
        Assert.Equal(0, quality.AntiAliasing);
        Assert.Equal(ShadowQuality.Disable, quality.Shadows);
        Assert.Equal(0, quality.ShadowCascades);
        Assert.Equal(0f, quality.ShadowDistance);
        Assert.Equal(2, quality.GlobalTextureMipmapLimit);
        Assert.Equal(4, quality.AsyncUploadBufferSize);
        Assert.Equal(1, urp.msaaSampleCount);
        Assert.Equal(1, urp.shadowCascadeCount);
        Assert.Equal(0f, urp.shadowDistance);
        Assert.Equal(256, urp.mainLightShadowmapResolution);
        Assert.False(urp.supportsSoftShadows);
    }

    [Fact]
    public void Ios_quality_overrides_track_per_level_baselines_across_high_to_low_switches_and_dispose()
    {
        var quality = new MultiLevelQualitySettings(
            initialLevel: 2,
            new Dictionary<int, MultiLevelQualitySettings.LevelState>
            {
                [2] = new()
                {
                    AntiAliasing = 4,
                    Shadows = ShadowQuality.All,
                    ShadowCascades = 2,
                    ShadowDistance = 40f,
                    AsyncUploadBufferSize = 16,
                },
                [0] = new()
                {
                    AntiAliasing = 0,
                    Shadows = ShadowQuality.Disable,
                    ShadowCascades = 0,
                    ShadowDistance = 10f,
                    AsyncUploadBufferSize = 4,
                },
            }
        );
        var overrides = new IosQualityOverrides(quality);

        // Apply on PC High (level 2): disables MSAA and shadows
        overrides.Apply(currentUrp: null);
        Assert.Equal(0, quality.Level(2).AntiAliasing);
        Assert.Equal(ShadowQuality.Disable, quality.Level(2).Shadows);
        Assert.Equal(1, quality.Level(2).ShadowCascades);
        Assert.Equal(0f, quality.Level(2).ShadowDistance);
        Assert.Equal(8, quality.Level(2).AsyncUploadBufferSize);

        // Switch to PC Low (level 0, 0 MSAA): Apply must NOT raise MSAA or shadows from High's baseline
        quality.QualityLevel = 0;
        overrides.Apply(currentUrp: null);
        Assert.Equal(0, quality.Level(0).AntiAliasing);
        Assert.Equal(ShadowQuality.Disable, quality.Level(0).Shadows);
        Assert.Equal(0, quality.Level(0).ShadowCascades);
        Assert.Equal(0f, quality.Level(0).ShadowDistance);
        Assert.Equal(4, quality.Level(0).AsyncUploadBufferSize);

        // Dispose while on PC Low restores PC Low's own baseline (never writes PC High into PC Low)
        overrides.Dispose();
        Assert.Equal(0, quality.Level(0).AntiAliasing);
        Assert.Equal(ShadowQuality.Disable, quality.Level(0).Shadows);
        Assert.Equal(0, quality.Level(0).ShadowCascades);
        Assert.Equal(10f, quality.Level(0).ShadowDistance);
        Assert.Equal(4, quality.Level(0).AsyncUploadBufferSize);

        // Switching from applied PC High to an unapplied PC Low and disposing also leaves PC Low untouched
        quality.QualityLevel = 2;
        quality.Level(2).AntiAliasing = 4;
        var secondOverrides = new IosQualityOverrides(quality);
        secondOverrides.Apply(currentUrp: null);
        Assert.Equal(0, quality.Level(2).AntiAliasing);
        quality.QualityLevel = 0;
        secondOverrides.Dispose();
        Assert.Equal(0, quality.Level(0).AntiAliasing);
        Assert.Equal(ShadowQuality.Disable, quality.Level(0).Shadows);
        Assert.Equal(0, quality.Level(0).ShadowCascades);
        Assert.Equal(10f, quality.Level(0).ShadowDistance);
    }

    [Fact]
    public void Ios_quality_overrides_supports_soft_shadows_via_field_fallback_and_probe_includes_it()
    {
        var quality = new FakeQualitySettings();
        var fieldOnlyUrp = new FieldBackedSoftShadowsUrpAsset();
        var surface = ReflectedUrpQualitySurface.TryCreateUnchecked(fieldOnlyUrp, 77, () => true)!;
        Assert.Contains("supportsSoftShadows", IosQualityProbe.UrpProperties);
        Assert.Equal(
            "supportsSoftShadows=True",
            IosQualityProbe.Format(
                typeof(FieldBackedSoftShadowsUrpAsset),
                fieldOnlyUrp,
                "supportsSoftShadows"
            )
        );

        var overrides = new IosQualityOverrides(quality);
        overrides.Apply(surface);
        Assert.False(fieldOnlyUrp.supportsSoftShadows);

        overrides.Dispose();
        Assert.True(fieldOnlyUrp.supportsSoftShadows);
    }

    [Fact]
    public void Auto_fps_mode_boosts_on_input_holds_300ms_drops_to_30_paces_idle_and_respects_thermal_and_lpm()
    {
        var governor = new TouchPowerGovernor();
        var thermal = 0;
        var lowPower = 0;
        governor.PollThermal(0f, () => thermal, () => lowPower);

        // No false boost before first input
        Assert.Equal(30, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.016f, false));

        // Input boosts immediately to 60 and holds for 300ms after last input
        Assert.Equal(60, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.016f, true));
        Assert.Equal(60, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.10f, false));
        Assert.Equal(60, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.15f, false));
        // 300ms elapsed -> drops cleanly to 30
        Assert.Equal(30, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.05f, false));
        Assert.Equal(30, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.10f, false));

        // Idle pacing at 30 FPS steady state drops to 15 Hz (interval 2) then 10 Hz (interval 3)
        Assert.Equal(
            2,
            governor.TickIdleFrameInterval(
                2.5f,
                true,
                false,
                30,
                TouchFrameRateMode.Auto,
                staticScreen: false
            )
        );
        Assert.Equal(
            3,
            governor.TickIdleFrameInterval(
                17.5f,
                true,
                false,
                30,
                TouchFrameRateMode.Auto,
                staticScreen: false
            )
        );
        // Input immediately wakes interval to 1 and boosts FPS to 60
        Assert.Equal(60, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.016f, true));
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(
                0.016f,
                true,
                true,
                60,
                TouchFrameRateMode.Auto,
                staticScreen: false
            )
        );

        // Low Power Mode suppresses the 60 FPS boost even at nominal thermal
        lowPower = 1;
        Assert.True(governor.PollThermal(2.5f, () => thermal, () => lowPower));
        Assert.Equal(30, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.016f, true));

        // Exiting LPM restores the 60 FPS boost on input
        lowPower = 0;
        Assert.True(governor.PollThermal(2.5f, () => thermal, () => lowPower));
        Assert.Equal(60, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.016f, true));

        // Thermal Serious (>= 2) suppresses the 60 FPS boost
        thermal = 2;
        Assert.True(governor.PollThermal(2.5f, () => thermal, () => lowPower));
        Assert.Equal(30, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.016f, true));

        // Thermal Critical (3) caps at 15 FPS
        thermal = 3;
        Assert.True(governor.PollThermal(2.5f, () => thermal, () => lowPower));
        Assert.Equal(15, governor.ResolveTargetFrameRate(TouchFrameRateMode.Auto, 0.016f, true));
    }

    [Fact]
    public void Download_probe_guards_exceptions_and_uses_runtime_or_observed_concurrency_limit()
    {
        var count = 4;
        var probe = new TouchDownloadProbe(() => count, reflectedMax: 4);
        Assert.False(probe.IsDownloading());
        count = 3;
        Assert.True(probe.IsDownloading());
        count = 4;
        Assert.False(probe.IsDownloading());

        // Different runtime constant (e.g. lowered to 2 in a future game update)
        var smallerCount = 2;
        var smaller = new TouchDownloadProbe(() => smallerCount, reflectedMax: 2);
        Assert.False(smaller.IsDownloading());
        smallerCount = 1;
        Assert.True(smaller.IsDownloading());

        // Missing reflected constant falls back safely to max observed CurrentCount
        var dynamicCount = 6;
        var observed = new TouchDownloadProbe(() => dynamicCount, reflectedMax: null);
        Assert.False(observed.IsDownloading());
        dynamicCount = 5;
        Assert.True(observed.IsDownloading());

        // Exceptions and null semaphore fall back safely to false
        var throwing = new TouchDownloadProbe(
            () => throw new InvalidOperationException("broken"),
            reflectedMax: 4
        );
        Assert.False(throwing.IsDownloading());
        var missing = new TouchDownloadProbe(() => null, reflectedMax: 4);
        Assert.False(missing.IsDownloading());
    }

    private sealed class InfoLogSink : IBppLogSink
    {
        public List<string> Lines { get; } = [];

        public void Write(BppLogSeverity severity, string message)
        {
            if (severity == BppLogSeverity.Info)
                Lines.Add(message);
        }
    }

    [Fact]
    public void Low_memory_handler_releases_caches_skips_unload_in_combat_rate_limits_and_unsubscribes()
    {
        var sink = new InfoLogSink();
        BppLog.Install(sink);
        Application.LowMemoryCallback? subscribed = null;
        var heroReleases = 0;
        var collectionReleases = 0;
        var unloads = 0;
        var inCombat = true;
        var now = 10f;

        var handler = new TouchMemoryPressureHandler(
            cb => subscribed = cb,
            cb =>
            {
                if (ReferenceEquals(subscribed, cb))
                    subscribed = null;
            },
            () =>
            {
                heroReleases++;
                return true;
            },
            () =>
            {
                collectionReleases++;
                return true;
            },
            () => inCombat,
            () => now,
            () => unloads++
        );
        Assert.NotNull(subscribed);

        // In combat: releases caches immediately, skips Resources.UnloadUnusedAssets()
        subscribed!();
        Assert.Equal(1, heroReleases);
        Assert.Equal(1, collectionReleases);
        Assert.Equal(0, unloads);

        // Outside combat: invokes Resources.UnloadUnusedAssets()
        inCombat = false;
        subscribed();
        Assert.Equal(2, heroReleases);
        Assert.Equal(2, collectionReleases);
        Assert.Equal(1, unloads);

        // Bursty warning within 30s cooldown: releases caches, rate-limits UnloadUnusedAssets
        now = 25f;
        subscribed();
        Assert.Equal(3, heroReleases);
        Assert.Equal(3, collectionReleases);
        Assert.Equal(1, unloads);

        // After 30s cooldown: UnloadUnusedAssets runs again
        now = 40f;
        subscribed();
        Assert.Equal(2, unloads);

        // Collection warmup pauses under memory pressure
        Assert.False(
            CollectionTouchLifecycle.CanWarm(
                playing: false,
                frameSeconds: 0.03f,
                lowPower: false,
                memoryPressurePaused: true
            )
        );

        // Dispose unsubscribes cleanly and ignores any subsequent invocation
        handler.Dispose();
        Assert.Null(subscribed);
        handler.OnLowMemory();
        Assert.Equal(2, unloads);

        BppLog.Flush();
        Assert.Contains(
            sink.Lines,
            line =>
                line.Contains("event=touch.memory.low")
                && line.Contains("unload_unused=skipped_combat")
        );
        Assert.Contains(
            sink.Lines,
            line =>
                line.Contains("event=touch.memory.low") && line.Contains("unload_unused=invoked")
        );
        Assert.Contains(
            sink.Lines,
            line =>
                line.Contains("event=touch.memory.low")
                && line.Contains("unload_unused=rate_limited")
        );
    }

    [Fact]
    public void Memory_pressure_handler_reclaims_unused_assets_on_run_exit_only_after_entering_run()
    {
        var sink = new InfoLogSink();
        BppLog.Install(sink);
        var collectionReleases = 0;
        var unloads = 0;
        var inCombat = false;
        var now = 10f;

        using var handler = new TouchMemoryPressureHandler(
            static _ => { },
            static _ => { },
            static () => false,
            () =>
            {
                collectionReleases++;
                return true;
            },
            () => inCombat,
            () => now,
            () => unloads++
        );

        // Initial non-run event does not trigger cleanup
        handler.OnRunLifecycleChanged(new RunLifecycleChanged { IsInGameRun = false });
        Assert.Equal(0, collectionReleases);
        Assert.Equal(0, unloads);

        // Entering a run marks active run state without unloading
        handler.OnRunLifecycleChanged(new RunLifecycleChanged { IsInGameRun = true });
        Assert.Equal(0, unloads);

        // Exiting the run releases closed caches and unloads unused assets
        handler.OnRunLifecycleChanged(new RunLifecycleChanged { IsInGameRun = false });
        Assert.Equal(1, collectionReleases);
        Assert.Equal(1, unloads);

        // Duplicate exit event is ignored until another run starts
        now = 60f;
        handler.OnRunLifecycleChanged(new RunLifecycleChanged { IsInGameRun = false });
        Assert.Equal(1, unloads);

        // Re-entering and exiting within cooldown shares the 30s rate limit
        now = 20f;
        handler.OnRunLifecycleChanged(new RunLifecycleChanged { IsInGameRun = true });
        handler.OnRunLifecycleChanged(new RunLifecycleChanged { IsInGameRun = false });
        Assert.Equal(2, collectionReleases);
        Assert.Equal(1, unloads);

        BppLog.Flush();
        Assert.Contains(
            sink.Lines,
            line =>
                line.Contains("event=touch.memory.run_exit")
                && line.Contains("unload_unused=invoked")
        );
    }

    private sealed class FakeSsaoFeature
    {
        public int Id { get; init; }
        public bool Alive { get; set; } = true;
        public bool isActive { get; private set; }
        public int SetActiveCalls { get; private set; }

        public FakeSsaoFeature(int id, bool initialActive)
        {
            Id = id;
            isActive = initialActive;
        }

        public void SetActive(bool active)
        {
            isActive = active;
            SetActiveCalls++;
        }
    }

    private sealed class FakeOtherRendererFeature
    {
        public bool isActive { get; private set; } = true;

        public void SetActive(bool active) => isActive = active;
    }

    private sealed class FakeRendererData
    {
        public List<object?> m_RendererFeatures = [];
    }

    private sealed class FakeUrpAssetWithRenderers
    {
        public int msaaSampleCount { get; set; } = 4;
        public FakeRendererData?[] m_RendererDataList = [];
    }

    [Fact]
    public void Ios_quality_overrides_disable_ssao_features_deduplicate_and_restore_even_if_asset_dies()
    {
        var ssaoShared = new FakeSsaoFeature(10, initialActive: true);
        var ssaoOverlay = new FakeSsaoFeature(20, initialActive: true);
        var ssaoOriginallyOff = new FakeSsaoFeature(30, initialActive: false);
        var otherFeature = new FakeOtherRendererFeature();

        var asset1 = new FakeUrpAssetWithRenderers
        {
            m_RendererDataList =
            [
                new FakeRendererData
                {
                    m_RendererFeatures = [ssaoShared, otherFeature, ssaoOriginallyOff],
                },
                new FakeRendererData { m_RendererFeatures = [ssaoShared, ssaoOverlay] },
            ],
        };
        var asset2 = new FakeUrpAssetWithRenderers
        {
            m_RendererDataList = [new FakeRendererData { m_RendererFeatures = [ssaoShared] }],
        };

        var asset1Alive = true;
        static int GetId(object f) => f is FakeSsaoFeature s ? s.Id : -1;
        static bool IsAlive(object f) => f is FakeSsaoFeature s && s.Alive;
        static bool IsSsao(Type t) => t == typeof(FakeSsaoFeature);

        var surface1 = ReflectedUrpQualitySurface.TryCreateUnchecked(
            asset1,
            101,
            () => asset1Alive,
            GetId,
            IsAlive,
            IsSsao
        )!;
        var surface2 = ReflectedUrpQualitySurface.TryCreateUnchecked(
            asset2,
            202,
            () => true,
            GetId,
            IsAlive,
            IsSsao
        )!;

        Assert.Equal(3, surface1.SsaoFeatures.Count);

        var overrides = new IosQualityOverrides(new FakeQualitySettings());
        overrides.Apply(surface1);

        Assert.False(ssaoShared.isActive);
        Assert.False(ssaoOverlay.isActive);
        Assert.False(ssaoOriginallyOff.isActive);
        Assert.Equal(0, ssaoOriginallyOff.SetActiveCalls);
        Assert.True(otherFeature.isActive);

        // Switching to asset2 restores asset1-only ssaoOverlay without flickering shared ssaoShared,
        // and never enables ssaoOriginallyOff. Even if asset1 is already dead, its surviving
        // renderer features still restore cleanly.
        asset1Alive = false;
        var sharedCallsBeforeSwitch = ssaoShared.SetActiveCalls;
        overrides.Apply(surface2);

        Assert.True(ssaoOverlay.isActive);
        Assert.False(ssaoOriginallyOff.isActive);
        Assert.Equal(0, ssaoOriginallyOff.SetActiveCalls);
        Assert.False(ssaoShared.isActive);
        Assert.Equal(sharedCallsBeforeSwitch, ssaoShared.SetActiveCalls);

        // Dispose restores the remaining live feature.
        overrides.Dispose();
        Assert.True(ssaoShared.isActive);
        Assert.True(otherFeature.isActive);
    }

    private sealed class ThrowingSsaoFeature
    {
        public int SetActiveCalls { get; private set; }
        public bool isActive => throw new InvalidOperationException("broken");

        public void SetActive(bool active) => SetActiveCalls++;
    }

    [Fact]
    public void Ios_quality_overrides_re_snapshot_reused_ssao_id_and_skip_unreadable_features()
    {
        var oldFeature = new FakeSsaoFeature(42, initialActive: false);
        var newFeature = new FakeSsaoFeature(42, initialActive: true);
        var brokenFeature = new ThrowingSsaoFeature();

        var asset1 = new FakeUrpAssetWithRenderers
        {
            m_RendererDataList =
            [
                new FakeRendererData { m_RendererFeatures = [oldFeature, brokenFeature] },
            ],
        };
        var asset2 = new FakeUrpAssetWithRenderers
        {
            m_RendererDataList = [new FakeRendererData { m_RendererFeatures = [newFeature] }],
        };

        static int GetId(object f) => f is FakeSsaoFeature s ? s.Id : 99;
        static bool IsAlive(object f) => f is not FakeSsaoFeature s || s.Alive;
        static bool IsSsao(Type t) =>
            t == typeof(FakeSsaoFeature) || t == typeof(ThrowingSsaoFeature);

        var surface1 = ReflectedUrpQualitySurface.TryCreateUnchecked(
            asset1,
            301,
            () => true,
            GetId,
            IsAlive,
            IsSsao
        )!;
        var surface2 = ReflectedUrpQualitySurface.TryCreateUnchecked(
            asset2,
            302,
            () => true,
            GetId,
            IsAlive,
            IsSsao
        )!;

        var overrides = new IosQualityOverrides(new FakeQualitySettings());
        overrides.Apply(surface1);
        Assert.Equal(0, brokenFeature.SetActiveCalls);
        Assert.False(oldFeature.isActive);

        // Old feature dies and a new live feature reuses ID 42: must re-snapshot and restore it!
        oldFeature.Alive = false;
        overrides.Apply(surface2);
        Assert.False(newFeature.isActive);

        overrides.Dispose();
        Assert.True(newFeature.isActive);
        Assert.Equal(0, brokenFeature.SetActiveCalls);
    }

    [Fact]
    public void Run_basics_snapshot_cache_reuses_snapshot_until_any_field_changes_or_clears()
    {
        var cache = new RunBasicsSnapshotCache();
        var heroFormats = 0;
        var modeFormats = 0;

        string FormatHero(EHero hero)
        {
            heroFormats++;
            return hero.ToString();
        }

        string FormatMode(EPlayMode mode)
        {
            modeFormats++;
            return mode.ToString();
        }

        var first = cache.GetOrCreate(
            day: 3,
            hour: 2,
            victories: 1,
            losses: 0,
            hasPlayer: true,
            hero: EHero.Vanessa,
            playMode: EPlayMode.Ranked,
            FormatHero,
            FormatMode
        );
        var second = cache.GetOrCreate(
            day: 3,
            hour: 2,
            victories: 1,
            losses: 0,
            hasPlayer: true,
            hero: EHero.Vanessa,
            playMode: EPlayMode.Ranked,
            FormatHero,
            FormatMode
        );
        Assert.Same(first, second);
        Assert.Equal(1, heroFormats);
        Assert.Equal(1, modeFormats);

        var nextHour = cache.GetOrCreate(
            day: 3,
            hour: 3,
            victories: 1,
            losses: 0,
            hasPlayer: true,
            hero: EHero.Vanessa,
            playMode: EPlayMode.Ranked,
            FormatHero,
            FormatMode
        );
        Assert.NotSame(first, nextHour);
        Assert.Equal(3, nextHour.Hour);
        Assert.Equal(2, heroFormats);

        var nextDay = cache.GetOrCreate(
            day: 4,
            hour: 3,
            victories: 1,
            losses: 0,
            hasPlayer: true,
            hero: EHero.Vanessa,
            playMode: EPlayMode.Ranked,
            FormatHero,
            FormatMode
        );
        Assert.NotSame(nextHour, nextDay);
        Assert.Equal(4, nextDay.Day);

        var nextVictory = cache.GetOrCreate(
            day: 4,
            hour: 3,
            victories: 2,
            losses: 0,
            hasPlayer: true,
            hero: EHero.Vanessa,
            playMode: EPlayMode.Ranked,
            FormatHero,
            FormatMode
        );
        Assert.NotSame(nextDay, nextVictory);
        Assert.Equal(2, nextVictory.Victories);

        var nextLoss = cache.GetOrCreate(
            day: 4,
            hour: 3,
            victories: 2,
            losses: 1,
            hasPlayer: true,
            hero: EHero.Vanessa,
            playMode: EPlayMode.Ranked,
            FormatHero,
            FormatMode
        );
        Assert.NotSame(nextVictory, nextLoss);
        Assert.Equal(1, nextLoss.Losses);

        var nextHero = cache.GetOrCreate(
            day: 4,
            hour: 3,
            victories: 2,
            losses: 1,
            hasPlayer: true,
            hero: EHero.Pygmalien,
            playMode: EPlayMode.Ranked,
            FormatHero,
            FormatMode
        );
        Assert.NotSame(nextLoss, nextHero);
        Assert.Equal(nameof(EHero.Pygmalien), nextHero.Hero);

        var nextMode = cache.GetOrCreate(
            day: 4,
            hour: 3,
            victories: 2,
            losses: 1,
            hasPlayer: true,
            hero: EHero.Pygmalien,
            playMode: EPlayMode.Unranked,
            FormatHero,
            FormatMode
        );
        Assert.NotSame(nextHero, nextMode);
        Assert.Equal(nameof(EPlayMode.Unranked), nextMode.GameMode);

        var noPlayer = cache.GetOrCreate(
            day: 4,
            hour: 3,
            victories: 2,
            losses: 1,
            hasPlayer: false,
            hero: EHero.Pygmalien,
            playMode: EPlayMode.Unranked,
            FormatHero,
            FormatMode
        );
        Assert.NotSame(nextMode, noPlayer);
        Assert.Null(noPlayer.Hero);
        Assert.Equal(7, heroFormats);

        cache.Clear();
        var rebuilt = cache.GetOrCreate(
            day: 4,
            hour: 3,
            victories: 2,
            losses: 1,
            hasPlayer: false,
            hero: EHero.Pygmalien,
            playMode: EPlayMode.Unranked,
            FormatHero,
            FormatMode
        );
        Assert.NotSame(noPlayer, rebuilt);
    }

    [Fact]
    public void Ios_sub_native_render_scale_uses_hardware_linear_upscaling()
    {
        Assert.Equal(UrpUpscalingFilter.Linear, TouchGraphics.ResolveIosUpscalingFilter(0.50f));
        Assert.Equal(UrpUpscalingFilter.Linear, TouchGraphics.ResolveIosUpscalingFilter(0.67f));
        Assert.Equal(UrpUpscalingFilter.Linear, TouchGraphics.ResolveIosUpscalingFilter(0.80f));
        Assert.Null(TouchGraphics.ResolveIosUpscalingFilter(1.00f));
    }

    [Fact]
    public void Effective_dpi_preserves_physical_dp_size_when_backbuffer_scale_is_capped()
    {
        const float nativeDpi = 460f;
        const float ratio = 1907f / 2670f;
        var nativeMetrics = TouchMetrics.From(2670f, 1878f, nativeDpi, 1080f, 0f, 0f, 2670f, 1878f);
        var cappedDpi = TouchScreen.EffectiveDpi(nativeDpi, ratio);
        var cappedMetrics = TouchMetrics.From(1907f, 1342f, cappedDpi, 1080f, 0f, 0f, 1907f, 1342f);

        Assert.Equal(nativeMetrics.MinTarget, cappedMetrics.MinTarget, precision: 0);
        Assert.Equal(nativeMetrics.BodyText, cappedMetrics.BodyText, precision: 0);
        Assert.Equal(
            TouchMetrics.FallbackDpi * ratio,
            TouchScreen.EffectiveDpi(0f, ratio),
            precision: 3
        );
        Assert.Equal(nativeDpi, TouchScreen.EffectiveDpi(nativeDpi, 1f), precision: 3);
        Assert.Equal(nativeDpi, TouchScreen.EffectiveDpi(nativeDpi, 0f), precision: 3);
        Assert.Equal(nativeDpi, TouchScreen.EffectiveDpi(nativeDpi, float.NaN), precision: 3);
        Assert.Equal(nativeDpi, TouchScreen.EffectiveDpi(nativeDpi, 1.5f), precision: 3);
    }

    [Fact]
    public void Ios_backbuffer_scale_sanitizes_and_default_render_scale_pairs_only_when_capped()
    {
        Assert.Equal(0.714f, IosBackbufferScale.Sanitize(0.714f));
        Assert.Equal(1f, IosBackbufferScale.Sanitize(0f));
        Assert.Equal(1f, IosBackbufferScale.Sanitize(float.NaN));
        // Uncapped iPhones stay at exact 0.67
        Assert.Equal(
            0.67f,
            TouchGraphics.ResolvePairedIosRenderScale(0.67f, isDefaultIosScale: true, 1.0f)!.Value,
            precision: 4
        );
        // Slightly capped iPhone (ratio 0.92) lifts default proportionally to preserve 3D pixel count
        Assert.Equal(
            0.67f / 0.92f,
            TouchGraphics.ResolvePairedIosRenderScale(0.67f, isDefaultIosScale: true, 0.92f)!.Value,
            precision: 4
        );
        // Strongly capped Duo/iPad (ratio 0.714) clamps automatic default lift at 0.75
        Assert.Equal(
            0.75f,
            TouchGraphics
                .ResolvePairedIosRenderScale(0.67f, isDefaultIosScale: true, 0.714f)!
                .Value,
            precision: 4
        );
        // Manual selections (50%, 80%, 100%) are never overridden
        Assert.Equal(
            0.50f,
            TouchGraphics
                .ResolvePairedIosRenderScale(0.50f, isDefaultIosScale: false, 0.714f)!
                .Value,
            precision: 4
        );
        Assert.Equal(
            0.80f,
            TouchGraphics
                .ResolvePairedIosRenderScale(0.80f, isDefaultIosScale: false, 0.714f)!
                .Value,
            precision: 4
        );
        Assert.Null(
            TouchGraphics.ResolvePairedIosRenderScale(null, isDefaultIosScale: false, 0.714f)
        );
        // Thermal & LPM caps still strictly override the paired default
        var paired = TouchGraphics.ResolvePairedIosRenderScale(
            0.67f,
            isDefaultIosScale: true,
            0.714f
        );
        Assert.Equal(
            0.60f,
            TouchPowerGovernor.ResolveRenderScale(paired, thermalTier: 2)!.Value,
            4
        );
        Assert.Equal(
            0.50f,
            TouchPowerGovernor
                .ResolveRenderScale(paired, thermalTier: 0, lowPowerMode: true)!
                .Value,
            4
        );
    }

    [Fact]
    public void Tick_syncs_preferences_and_invalidates_cached_probes()
    {
        var host = new FakeTouchGraphicsHost();
        var settings = new TouchGraphicsSettings(IniSettingsStore.Open(_path));
        settings.SetFrameRateMode(TouchFrameRateMode.Game);
        using var graphics = new TouchGraphics(settings, host, false);
        graphics.Tick(10);
        host.Refresh = 60;
        graphics.Tick(10.5f);
        Assert.Equal((1, 1), (host.RefreshReads, host.DownloadReads));
        host.Frame = host.Frame with { ScreenWidth = 200 };
        graphics.Tick(10.6f);
        host.Frame = host.Frame with { GamePreference = (30, false) };
        graphics.Tick(10.7f);
        Assert.Equal(TouchFrameRateMode.Battery30, settings.FrameRateMode);
        Assert.Equal((3, 1), (host.RefreshReads, host.DownloadReads));
        graphics.Tick(11.8f);
        Assert.Equal((4, 2), (host.RefreshReads, host.DownloadReads));
        Assert.Equal(new[] { 120, 60, 30, 30 }, host.Rates);
        graphics.Tick(1);
        Assert.Equal((5, 3), (host.RefreshReads, host.DownloadReads));
    }

    [Fact]
    public void Tick_repairs_idle_pacing_and_boosts_immediately_between_quality_checks()
    {
        var host = new FakeTouchGraphicsHost();
        var settings = new TouchGraphicsSettings(IniSettingsStore.Open(_path));
        settings.SetFrameRateMode(TouchFrameRateMode.Auto);
        using var graphics = new TouchGraphics(settings, host, true);
        for (int i = 0; i <= 40; i++)
            graphics.Tick(i);
        var idle = host.Frame.CurrentRenderFrameInterval;
        Assert.True(idle > 1);
        host.Frame = host.Frame with { CurrentRenderFrameInterval = 1 };
        graphics.Tick(40.05f);
        Assert.Equal(idle, host.Frame.CurrentRenderFrameInterval);
        host.Frame = host.Frame with { HasInput = true };
        graphics.Tick(40.1f);
        Assert.Equal(1, host.Frame.CurrentRenderFrameInterval);
        host.Frame = host.Frame with { HasInput = false };
        graphics.Tick(40.2f);
        graphics.Tick(40.45f);
        Assert.Equal(new[] { 30, 60, 30 }, host.Rates.TakeLast(3));
        Assert.Equal(41, host.QualityChecks);
        for (int i = 41; i <= 81; i++)
            graphics.Tick(i);
        Assert.True(host.Frame.CurrentRenderFrameInterval > 1);
        host.Frame = host.Frame with { SceneOrStateChanged = true };
        graphics.Tick(81.1f);
        Assert.Equal(1, host.Frame.CurrentRenderFrameInterval);
    }

    [Fact]
    public void Tick_pairs_ios_scale_applies_thermal_caps_and_restores_host()
    {
        HostPlatformKey.UseIos();
        try
        {
            var host = new FakeTouchGraphicsHost();
            var settings = new TouchGraphicsSettings(IniSettingsStore.Open(_path));
            settings.SetFrameRateMode(TouchFrameRateMode.Smooth60);
            using (var graphics = new TouchGraphics(settings, host, true))
            {
                graphics.Tick(0);
                Assert.Equal(0.75f, host.Scale);
                Assert.Equal(UrpUpscalingFilter.Linear, host.Filter);
                Assert.Equal(60, host.Rates.Last());
                host.Thermal = 2;
                graphics.Tick(0.5f);
                Assert.Equal(1, host.QualityChecks);
                graphics.Tick(1.25f);
                graphics.Tick(2.1f);
                Assert.Equal(0.60f, host.Cap);
                Assert.Equal(0.60f, host.Scale);
                Assert.Equal(30, host.Rates.Last());
                Assert.Equal(3, host.QualityChecks);
            }
            Assert.Equal(1, host.Restores);
        }
        finally
        {
            HostPlatformKey.ResetForTests();
        }
    }

    [Fact]
    public void Tick_clamps_long_pauses_and_keeps_low_power_screen_awake_for_active_work()
    {
        var host = new FakeTouchGraphicsHost { LowPower = true };
        using var graphics = new TouchGraphics(
            new TouchGraphicsSettings(IniSettingsStore.Open(_path)),
            host,
            true
        );
        graphics.Tick(0);
        for (int i = 1; i < 60; i++)
            graphics.Tick(100 + i);
        Assert.True(host.Awake);
        graphics.Tick(160);
        Assert.False(host.Awake);
        host.Frame = host.Frame with { IsPlayingCombatOrReplay = true };
        graphics.Tick(160.1f);
        Assert.True(host.Awake);
        host.Frame = host.Frame with { IsPlayingCombatOrReplay = false };
        host.Downloading = true;
        graphics.Tick(160.2f);
        Assert.False(host.Awake);
        graphics.Tick(161);
        Assert.True(host.Awake);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GraphicsForwardsSceneAndGovernorState(bool governed)
    {
        var host = new FakeTouchGraphicsHost();
        using var graphics = new TouchGraphics(
            new TouchGraphicsSettings(IniSettingsStore.Open(_path)),
            host,
            governed
        );
        host.Frame = host.Frame with { SceneLoaded = false };
        graphics.Tick(1);
        host.Frame = host.Frame with { SceneLoaded = true };
        graphics.Tick(3);
        Assert.Equal(new[] { false, true }, host.Loaded);
        Assert.Equal(new[] { governed, governed }, host.Holds);
    }

    private sealed class FakeTouchGraphicsHost : ITouchGraphicsHost
    {
        public TouchGraphicsFrameInput Frame = new(
            (60, true),
            100,
            100,
            false,
            false,
            true,
            false,
            true,
            1
        );
        public int Refresh = 120,
            RefreshReads,
            DownloadReads,
            Thermal,
            QualityChecks,
            Restores;
        public bool LowPower,
            Downloading,
            Awake;
        public float? Scale,
            Cap;
        public UrpUpscalingFilter? Filter;
        public List<int> Rates = new();

        public TouchGraphicsFrameInput ReadFrameInput() => Frame;

        public int ReadRefreshRate()
        {
            RefreshReads++;
            return Refresh;
        }

        public bool ReadIsDownloading()
        {
            DownloadReads++;
            return Downloading;
        }

        public int ReadThermalState() => Thermal;

        public bool ReadLowPowerMode() => LowPower;

        public float ReadBackbufferScaleRatio() => 0.714f;

        public void PublishPowerSignals(TouchPowerGovernor governor, bool playing)
        {
            Assert.Equal(playing, Frame.IsPlayingCombatOrReplay);
        }

        public void SetThermalRenderScaleCap(float cap) => Cap = cap;

        public void SetSleepTimeout(bool keepAwake) => Awake = keepAwake;

        public void SetRenderFrameInterval(int interval) =>
            Frame = Frame with { CurrentRenderFrameInterval = interval };

        public List<bool> Holds = new();
        public List<bool> Loaded = new();

        public void ApplyFrameRate(int fps, bool holdDynamicScaleResolution)
        {
            Rates.Add(fps);
            Holds.Add(holdDynamicScaleResolution);
        }

        public void ApplyQualityAndScale(
            float? targetScale,
            UrpUpscalingFilter? filter,
            bool sceneLoaded
        )
        {
            Loaded.Add(sceneLoaded);
            QualityChecks++;
            Scale = targetScale;
            Filter = filter;
        }

        public void TryLogPendingQuality() { }

        public void RestoreOnDispose() => Restores++;
    }

    [Fact]
    public void Touch_frame_snapshot_caches_within_frame_and_invalidates_on_any_key_change()
    {
        var snapshot = new TouchFrameSnapshot<int>();
        var reads = 0;
        int Capture() => ++reads;

        Assert.Equal(1, snapshot.Read(10, 1, null, true, Capture));
        Assert.Equal(1, snapshot.Read(10, 1, null, true, Capture));
        Assert.Equal(2, snapshot.Read(10, 1, null, false, Capture));
        Assert.Equal(3, snapshot.Read(10, 1, "history", false, Capture));
        Assert.Equal(4, snapshot.Read(10, 2, "history", false, Capture));
        Assert.Equal(5, snapshot.Read(11, 2, "history", false, Capture));
    }
}

public sealed class TouchGraphicsIsolationTests
{
    [Fact]
    public void Disposing_fixture_restores_neutral_localization()
    {
        var fixture = new TouchGraphicsTests();
        L.Install(() => "zh-TW", () => BppChineseLocaleMode.Taiwan);

        fixture.Dispose();

        Assert.Equal(string.Empty, L.CurrentLanguageCode);
        Assert.Equal(BppChineseLocaleMode.Mainland, L.CurrentMode);
    }
}
