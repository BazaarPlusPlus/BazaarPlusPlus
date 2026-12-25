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
}
