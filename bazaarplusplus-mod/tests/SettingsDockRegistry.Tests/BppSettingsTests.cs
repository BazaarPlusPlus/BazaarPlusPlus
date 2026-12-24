using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.TestSupport;
using BepInEx.Configuration;
using Xunit;

namespace BazaarPlusPlus.Tests.SettingsDockRegistry;

public class BppSettingsTests
{
    [Fact]
    public void Desktop_defers_migration_and_choice_writes_when_auto_save_is_disabled()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            const string legacy = "[AnimatedHeroPortraits]\nEnabled = false\n";
            File.WriteAllText(path, legacy);
            var file = new ConfigFile(path, saveOnInit: false) { SaveOnConfigSet = false };
            var settings = new BppSettings(new BepInExSettingsStore(file));
            Assert.True(settings.EnableAnimatedHeroPortraitsConfig.Value);
            settings.EnableAnimatedHeroPortraitsConfig.Value = false;
            Assert.Equal(legacy, TestInputs.Scratch(path));

            file.Save();
            Assert.True(SettingsSnapshot.Read(path).IsExplicit("AnimatedHeroPortraits", "Enabled"));
            var next = new BppSettings(new BepInExSettingsStore(new ConfigFile(path, false)));
            Assert.False(next.EnableAnimatedHeroPortraitsConfig.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Desktop_enables_portraits_once_even_after_an_explicit_opt_out()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            BepInExSettingsStore Open() => new(new ConfigFile(path, true));
            var old = Open();
            old.Bind("AnimatedHeroPortraits", "Enabled", true, "").Value = false;
            old.Bind("CombatStatusBar", "Enabled", true, "").Value = false;

            var upgraded = new BppSettings(Open(), SettingsPlatform.Desktop);
            Assert.True(upgraded.EnableAnimatedHeroPortraitsConfig.Value);
            Assert.False(upgraded.EnableCombatStatusBarConfig.Value);
            Assert.False(
                SettingsSnapshot.Read(path).IsExplicit("AnimatedHeroPortraits", "Enabled")
            );

            upgraded.EnableAnimatedHeroPortraitsConfig.Value = false;
            var next = new BppSettings(Open(), SettingsPlatform.Desktop);
            Assert.False(next.EnableAnimatedHeroPortraitsConfig.Value);
            Assert.True(SettingsSnapshot.Read(path).IsExplicit("AnimatedHeroPortraits", "Enabled"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Desktop_migrates_legacy_defaults_and_retains_explicit_choices_across_hosts()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var old = new ConfigFile(path, true);
            old.Bind("Feature", "Untouched", false, "");
            old.Bind("Feature", "Chosen", false, "");
            old.Bind("Feature", "Edited", true, "").Value = false;

            var store = new BepInExSettingsStore(new ConfigFile(path, true));
            Assert.True(store.Bind("Feature", "Untouched", true, "").Value);
            var chosen = store.Bind("Feature", "Chosen", false, "");
            chosen.Value = true;
            chosen.Value = false;
            Assert.False(store.Bind("Feature", "Edited", true, "").Value);

            store = new BepInExSettingsStore(new ConfigFile(path, true));
            Assert.False(store.Bind("Feature", "Chosen", true, "").Value);
            Assert.False(store.Bind("Feature", "Untouched", false, "").Value);
            Assert.False(IniSettingsStore.Open(path).Bind("Feature", "Chosen", true, "").Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RunSkillImpact_defaults_on_and_persists_both_toggle_values()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bpp-run-skill-{Guid.NewGuid():N}.cfg");
        try
        {
            var file = new ConfigFile(path, saveOnInit: false);
            var config = new BppSettings(new BepInExSettingsStore(file));
            Assert.True(config.EnableRunSkillImpactConfig.Value);
            foreach (var enabled in new[] { false, true })
            {
                config.EnableRunSkillImpactConfig.Value = enabled;
                file.Save();
                file = new ConfigFile(path, saveOnInit: false);
                config = new BppSettings(new BepInExSettingsStore(file));
                Assert.Equal(enabled, config.EnableRunSkillImpactConfig.Value);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CombatStatusBarToggle_persists_visibility_without_resetting_speed()
    {
        var configPath = Path.Combine(
            Path.GetTempPath(),
            $"bpp-combat-status-{Guid.NewGuid():N}.cfg"
        );
        try
        {
            var file = new ConfigFile(configPath, saveOnInit: false);
            var config = new BppSettings(new BepInExSettingsStore(file));
            var toggle = CombatStatusBarSettingsDockEntry.Create().Build(config);
            Assert.True(toggle.ReadToggle!());

            config.CombatStatusBarSpeedMultiplierConfig.Value = 0.67f;
            toggle.WriteToggle!(false);
            file.Save();

            var reloaded = new BppSettings(
                new BepInExSettingsStore(new ConfigFile(configPath, saveOnInit: false))
            );
            Assert.False(CombatStatusBarSettingsDockEntry.Create().Build(reloaded).ReadToggle!());
            Assert.Equal(0.67f, reloaded.CombatStatusBarSpeedMultiplierConfig.Value);
        }
        finally
        {
            if (File.Exists(configPath))
                File.Delete(configPath);
        }
    }

    [Fact]
    public void DetailedPreviewConfig_defaults_on_with_one_key()
    {
        var configPath = Path.Combine(
            Path.GetTempPath(),
            $"bpp-quest-preview-default-{Guid.NewGuid():N}.cfg"
        );
        try
        {
            var configFile = new ConfigFile(configPath, saveOnInit: false);
            var config = new BppSettings(new BepInExSettingsStore(configFile));

            Assert.True(config.EnableDetailedPreviewConfig.Value);
            var entry = configFile[new ConfigDefinition("DetailedPreview", "Enabled")];
            config.EnableDetailedPreviewConfig.Value = false;
            Assert.Equal(false, entry.BoxedValue);
            Assert.Contains("quest completion reward effects", entry.Description.Description);
            Assert.Contains("aggregate-item missing-type hints", entry.Description.Description);
        }
        finally
        {
            if (File.Exists(configPath))
                File.Delete(configPath);
        }
    }

    [Fact]
    public void Ranged_settings_clamp_writes_to_their_acceptable_range()
    {
        var configPath = Path.Combine(
            Path.GetTempPath(),
            $"bpp-ranged-settings-{Guid.NewGuid():N}.cfg"
        );
        try
        {
            var config = new BppSettings(
                new BepInExSettingsStore(new ConfigFile(configPath, saveOnInit: false))
            );

            config.GraphicsUpscalingSharpnessConfig.Value = 2f;
            config.VoiceSubtitlesEnglishFontScaleConfig.Value = 0.5f;

            Assert.Equal(1f, config.GraphicsUpscalingSharpnessConfig.Value);
            Assert.Equal(1f, config.VoiceSubtitlesEnglishFontScaleConfig.Value);
        }
        finally
        {
            if (File.Exists(configPath))
                File.Delete(configPath);
        }
    }
}
