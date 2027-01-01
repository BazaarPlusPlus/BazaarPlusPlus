using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.TestSupport;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class SettingDefaultsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void AtlasStampTrackingIsOptInOnDesktop()
    {
        BppSettings Load() => new(IniSettingsStore.Open(_path), SettingsPlatform.Desktop);
        Assert.Null(
            new BppSettings(
                IniSettingsStore.Open(_path),
                SettingsPlatform.Mobile
            ).EnableAtlasStampsConfig
        );
        Assert.False(Load().EnableAtlasStampsConfig!.Value);
        Load().EnableAtlasStampsConfig!.Value = true;
        Assert.True(Load().EnableAtlasStampsConfig!.Value);
    }

    [Fact]
    public void Explicit_choices_ignore_whitespace_and_empty_tokens()
    {
        File.WriteAllText(
            _path,
            """
            [BppSettings]
            ExplicitChoices = Feature.Other
            ExplicitChoices = , Feature.First, , Feature.Second ,,
            [Feature]
            # Default value: false
            First = false
            # Default value: false
            Second = false
            # Default value: false
            Other = false
            """
        );

        var store = IniSettingsStore.Open(_path);
        Assert.False(store.Bind("Feature", "First", true, "").Value);
        Assert.False(store.Bind("Feature", "Second", true, "").Value);
        Assert.True(store.Bind("Feature", "Other", true, "").Value);
        Assert.Equal(
            "ExplicitChoices = Feature.First,Feature.Second",
            Assert.Single(
                TestInputs.Scratch(_path).Split('\n'),
                line => line.StartsWith("ExplicitChoices")
            )
        );
    }

    [Fact]
    public void Explicit_choices_share_one_section_with_bound_and_unbound_settings()
    {
        File.WriteAllText(_path, "[BppSettings]\nUnbound = 42\n");
        var store = IniSettingsStore.Open(_path);
        store.Bind("BppSettings", "Bound", false, "").Value = true;

        Assert.Single(TestInputs.Scratch(_path).Split('\n'), line => line == "[BppSettings]");
        var reloaded = IniSettingsStore.Open(_path);
        Assert.True(reloaded.Bind("BppSettings", "Bound", false, "").Value);
        Assert.Equal(42, reloaded.Bind("BppSettings", "Unbound", 0, "").Value);
    }

    [Fact]
    public void Mobile_portraits_default_off_and_keep_explicit_opt_in()
    {
        BppSettings Load() => new(IniSettingsStore.Open(_path), SettingsPlatform.Mobile);
        Assert.False(Load().EnableAnimatedHeroPortraitsConfig.Value);
        Assert.Null(Load().EnableClassicHeroSelectionConfig);
        Assert.DoesNotContain("[ClassicHeroSelection]", TestInputs.Scratch(_path));
        Load().EnableAnimatedHeroPortraitsConfig.Value = true;
        Assert.True(Load().EnableAnimatedHeroPortraitsConfig.Value);
        Load().EnableAnimatedHeroPortraitsConfig.Value = false;
        var desktop = new BppSettings(IniSettingsStore.Open(_path), SettingsPlatform.Desktop);
        Assert.True(desktop.EnableAnimatedHeroPortraitsConfig.Value);
        Assert.False(desktop.EnableClassicHeroSelectionConfig!.Value);
    }

    [Theory]
    [InlineData("# Default value: true", false)]
    [InlineData("# Default value: false", true)]
    [InlineData("", true)]
    public void Mobile_portraits_keep_legacy_true_only_when_explicit(string comment, bool expected)
    {
        File.WriteAllText(_path, $"[AnimatedHeroPortraits]\n{comment}\nEnabled = true\n");
        var settings = new BppSettings(IniSettingsStore.Open(_path), SettingsPlatform.Mobile);
        Assert.Equal(expected, settings.EnableAnimatedHeroPortraitsConfig.Value);
        Assert.DoesNotContain("[BppMigrations]", TestInputs.Scratch(_path));
    }

    [Fact]
    public void Reset_versions_are_independent_and_only_advance()
    {
        ISetting<bool> Load(SettingsPlatform platform, int version) =>
            IniSettingsStore
                .Open(_path)
                .BindWithMigration("Feature", "Enabled", true, "", platform, version);

        Load(SettingsPlatform.Desktop, 1).Value = false;
        Assert.False(Load(SettingsPlatform.Desktop, 1).Value);
        Assert.True(Load(SettingsPlatform.Mobile, 1).Value);
        Assert.False(SettingsSnapshot.Read(_path).IsExplicit("Feature", "Enabled"));
        Load(SettingsPlatform.Mobile, 1).Value = false;
        Assert.True(Load(SettingsPlatform.Desktop, 2).Value);
        Load(SettingsPlatform.Desktop, 2).Value = false;
        Assert.False(Load(SettingsPlatform.Desktop, 1).Value);
        Assert.False(Load(SettingsPlatform.Desktop, 2).Value);
    }

    [Fact]
    public void Moving_between_platforms_changes_only_inherited_values()
    {
        ISetting<bool> Load(SettingsPlatform platform) =>
            IniSettingsStore
                .Open(_path)
                .Bind("Feature", "Enabled", platform.Choose(desktop: true, mobile: false), "");

        Assert.True(Load(SettingsPlatform.Desktop).Value);
        Assert.False(Load(SettingsPlatform.Mobile).Value);
        Load(SettingsPlatform.Mobile).Value = false;
        Assert.False(Load(SettingsPlatform.Desktop).Value);
    }

    [Fact]
    public void Only_untouched_settings_follow_changed_defaults()
    {
        var store = IniSettingsStore.Open(_path);
        store.Bind("Feature", "Untouched", false, "");
        var chosen = store.Bind("Feature", "Chosen", false, "");
        chosen.Value = true;
        chosen.Value = false;
        store.Bind("Feature", "Same", false, "").Value = false;

        store = IniSettingsStore.Open(_path);
        Assert.True(store.Bind("Feature", "Untouched", true, "").Value);
        Assert.False(store.Bind("Feature", "Chosen", true, "").Value);
        Assert.False(store.Bind("Feature", "Same", true, "").Value);
    }

    [Fact]
    public void Legacy_comments_survive_other_bindings_and_custom_values_stay_pinned()
    {
        File.WriteAllText(
            _path,
            """
            [Feature]
            # Default value: 1
            Count = 1
            # Default value: 1
            Custom = 2
            Bare = 2
            """
        );
        var store = IniSettingsStore.Open(_path);
        store.Bind("Other", "New", true, "");
        store = IniSettingsStore.Open(_path);
        Assert.Equal(3, store.Bind("Feature", "Count", 3, "").Value);
        Assert.Equal(2, store.Bind("Feature", "Custom", 2, "").Value);
        store.Bind("Other", "New", true, "").Value = false;
        store = IniSettingsStore.Open(_path);
        Assert.Equal(2, store.Bind("Feature", "Custom", 4, "").Value);
        Assert.Equal(2, store.Bind("Feature", "Bare", 4, "").Value);
    }
}
