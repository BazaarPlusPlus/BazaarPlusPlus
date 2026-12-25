using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Localization;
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

        // Idle frame pacer halves 60 FPS after 1.5s on idle screen, resets immediately on touch
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(1.0f, isIdleState: true, pointerActive: false, 60)
        );
        Assert.Equal(
            2,
            governor.TickIdleFrameInterval(0.6f, isIdleState: true, pointerActive: false, 60)
        );
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(0.1f, isIdleState: true, pointerActive: true, 60)
        );
        Assert.Equal(
            1,
            governor.TickIdleFrameInterval(2.0f, isIdleState: true, pointerActive: false, 30)
        );
    }
}
