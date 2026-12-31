#nullable enable
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Android.Lobby;
using BazaarPlusPlus.Android.Settings;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Haptics;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Previews;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidSettingsDockTests
{
    [Fact]
    public void Rows_follow_the_shared_dock_order()
    {
        var dock = new Dock();
        Assert.Equal(BppSettingsDockOrder.FrameRateMode, dock.Order["FrameRateMode"]);
        Assert.True(dock.Order["FrameRatePriority"] < dock.Order["FrameRateMode"]);
        Assert.Single(dock.Order.Values, order => order == BppSettingsDockOrder.FrameRateMode);

        Assert.Equal(
            new[]
            {
                "NameOverride",
                "BilingualItemNames",
                "DetailedPreview",
                "PreviewTextSize",
                "BazaarDbUpload",
                "CombatStatusBar",
                "EnchantPreview",
                "LegendaryPositionDisplay",
                "ChineseLocaleMode",
                "VoiceSubtitles",
                "VoiceSubtitlesPosition",
                "VoiceSubtitlesEnglishFontScale",
                "VoiceSubtitlesChineseFontScale",
                "GameHistory",
                "UpgradePreview",
                "GameUpdate",
                "AnimatedHeroPortraits",
                "FrameRatePriority",
                "ChineseTranslationImprovements",
                "RenderScale",
                "TooltipPosition",
                "RunSkillImpact",
                "KeepScreenAwake",
                "FrameRateMode",
                "ShowNetworkLatency",
                "HapticFeedback",
                "GhostPushNotifications",
            },
            dock.Rows.Select(row => row.Key)
        );
        Assert.Equal(
            new[]
            {
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Action,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Action,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Choice,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Toggle,
                BppSettingsControlKind.Toggle,
            },
            dock.Rows.Select(row => row.ControlKind)
        );
    }

    [Theory]
    [InlineData("en", false)]
    [InlineData("zh-CN", true)]
    public void The_section_resolves_every_roster_row(string language, bool chineseImprovements)
    {
        var dock = new Dock();

        var states = BppSettingsSectionRules
            .BuildOrder(dock.Rows)
            .Select(row => BppSettingsSectionRules.Resolve(row, language))
            .ToArray();

        Assert.Equal(
            new[]
            {
                "NameOverride",
                "BilingualItemNames",
                "DetailedPreview",
                "BazaarDbUpload",
                "CombatStatusBar",
                "UpgradePreview",
                "AnimatedHeroPortraits",
                "FrameRatePriority",
                "ChineseTranslationImprovements",
                "RunSkillImpact",
                "KeepScreenAwake",
                "ShowNetworkLatency",
                "HapticFeedback",
                "GhostPushNotifications",
                "PreviewTextSize",
                "EnchantPreview",
                "LegendaryPositionDisplay",
                "ChineseLocaleMode",
                "VoiceSubtitles",
                "VoiceSubtitlesPosition",
                "VoiceSubtitlesEnglishFontScale",
                "VoiceSubtitlesChineseFontScale",
                "RenderScale",
                "TooltipPosition",
                "FrameRateMode",
                "GameHistory",
                "GameUpdate",
            },
            states.Select(state => state.Key)
        );
        Assert.All(states, state => Assert.True(state.Resolved));
        Assert.All(states, state => Assert.False(string.IsNullOrEmpty(state.Label)));
        Assert.Equal(
            chineseImprovements,
            states.Single(state => state.Key == "ChineseTranslationImprovements").Visible
        );
        Assert.False(states.Single(state => state.Key == "GhostPushNotifications").Visible);
        Assert.All(
            states.Where(state =>
                state.Key != "ChineseTranslationImprovements"
                && state.Key != "GhostPushNotifications"
            ),
            state => Assert.True(state.Visible)
        );
        Assert.All(
            states.Where(state => state.Kind == BppSettingsControlKind.Choice),
            state =>
            {
                Assert.True(state.Interactable);
                Assert.NotEmpty(state.Options);
            }
        );
        Assert.All(
            states.Where(state => state.Kind == BppSettingsControlKind.Action),
            state => Assert.False(state.Interactable)
        );
        Assert.False(states.Single(state => state.Key == "NameOverride").ToggleOn);
        Assert.True(states.Single(state => state.Key == "DetailedPreview").ToggleOn);
    }

    [Fact]
    public void Subtitle_position_defaults_to_center_and_writes_the_shared_setting()
    {
        var dock = new Dock();
        var row = dock.Row("VoiceSubtitlesPosition");
        var state = row.ResolveChoiceState!("en");
        Assert.Equal(new[] { "Top Left", "Top Right", "Top Center" }, state.Options);
        Assert.Equal(2, state.SelectedIndex);
        Assert.Equal(SubtitlePosition.TopCenter, dock.Shared.VoiceSubtitlesPositionConfig.Value);
        row.SelectStandardChoice!(0);
        Assert.Equal(SubtitlePosition.TopLeft, dock.Shared.VoiceSubtitlesPositionConfig.Value);
        row.SelectStandardChoice(1);
        Assert.Equal(SubtitlePosition.TopRight, dock.Shared.VoiceSubtitlesPositionConfig.Value);
        Assert.Equal(1, row.ResolveChoiceState("en").SelectedIndex);
        Assert.False(dock.Shared.EnableVoiceSubtitlesConfig.Value);
    }

    [Theory]
    [InlineData("VoiceSubtitlesEnglishFontScale", "English Size", 1.75f, 1f)]
    [InlineData("VoiceSubtitlesChineseFontScale", "Chinese Size", 1f, 1.75f)]
    public void Subtitle_sizes_offer_the_shared_ladder_and_change_independently(
        string key,
        string label,
        float english,
        float chinese
    )
    {
        var dock = new Dock();
        var row = dock.Row(key);
        Assert.Equal(label, row.ResolveLabel("en"));
        var state = row.ResolveChoiceState!("en");
        Assert.Equal(
            new[] { "1x", "1.25x", "1.5x", "1.75x", "2x", "2.25x", "2.5x" },
            state.Options
        );
        Assert.Equal(0, state.SelectedIndex);
        row.SelectStandardChoice!(3);
        Assert.Equal(english, dock.Shared.VoiceSubtitlesEnglishFontScaleConfig.Value);
        Assert.Equal(chinese, dock.Shared.VoiceSubtitlesChineseFontScaleConfig.Value);
        Assert.Equal(3, row.ResolveChoiceState("en").SelectedIndex);
        Assert.False(dock.Shared.EnableVoiceSubtitlesConfig.Value);
    }

    [Fact]
    public void Name_override_refreshes_after_each_shared_setting_write()
    {
        var dock = new Dock();
        var row = dock.Row("NameOverride");
        Assert.Equal("Anonymous Mode", row.ResolveLabel("en"));
        Assert.Equal("匿名模式", row.ResolveLabel("zh-Hans"));
        Assert.False(row.ReadToggle!());

        row.WriteToggle!(true);
        Assert.True(dock.Store.Bool("StreamerMode", "EnableNameOverride").Value);
        Assert.True(row.ReadToggle());
        row.WriteToggle(false);
        Assert.False(dock.Shared.EnableNameOverrideConfig.Value);
        Assert.Equal(new[] { "refresh_name:True", "refresh_name:False" }, dock.Calls);
    }

    [Fact]
    public void Tooltip_position_defaults_to_auto_and_labels_the_native_side()
    {
        var dock = new Dock();
        var row = dock.Row("TooltipPosition");
        Assert.Equal("Card info position", row.ResolveLabel("en"));
        Assert.Equal("卡牌信息位置", row.ResolveLabel("zh-Hans"));
        var state = row.ResolveChoiceState!("en");
        Assert.Equal(
            new[] { "Auto (left when covering)", "Right (native)", "Always left" },
            state.Options
        );
        Assert.Equal("右侧（原版）", row.ResolveChoiceState("zh-Hans").Options[1]);
        Assert.Equal(0, state.SelectedIndex);
        Assert.Equal(TooltipPositionPreset.Auto, dock.Store.TooltipPosition.Value);
        Assert.Empty(dock.Calls);
    }

    [Theory]
    [InlineData(1, TooltipPositionPreset.Right)]
    [InlineData(2, TooltipPositionPreset.Left)]
    public void Tooltip_position_writes_the_touch_setting_and_refreshes_once(
        int index,
        TooltipPositionPreset expected
    )
    {
        var dock = new Dock();
        var row = dock.Row("TooltipPosition");
        row.SelectStandardChoice!(index);
        Assert.Equal(expected, dock.Store.TooltipPosition.Value);
        Assert.Equal(index, row.ResolveChoiceState!("en").SelectedIndex);
        Assert.Equal(new[] { "tooltip_position_changed" }, dock.Calls);
    }

    [Fact]
    public void Bazaardb_upload_writes_the_shared_setting_and_starts_off()
    {
        var dock = new Dock();
        var row = dock.Row("BazaarDbUpload");

        Assert.Equal("BazaarDB upload", row.ResolveLabel("en"));
        Assert.False(row.ReadToggle!());

        row.WriteToggle!(true);
        Assert.True(dock.Shared.BazaarDbUploadEnabled.Value);
        Assert.True(row.ReadToggle());
        row.WriteToggle(false);
        Assert.False(dock.Shared.BazaarDbUploadEnabled.Value);
        Assert.Empty(dock.Calls);
    }

    [Fact]
    public void Bilingual_names_default_off_and_refresh_the_preview_after_each_change()
    {
        var dock = new Dock();
        var row = dock.Row("BilingualItemNames");
        Assert.Equal("Bilingual Names", row.ResolveLabel("en"));
        Assert.Equal("双语名称", row.ResolveLabel("zh-CN"));
        Assert.False(row.ReadToggle!());

        row.WriteToggle!(true);
        Assert.True(dock.Store.Bool("BilingualItemNames", "Enabled").Value);
        Assert.True(row.ReadToggle());
        Assert.Equal(new[] { "refresh_previews" }, dock.Calls);

        row.WriteToggle(false);
        Assert.False(dock.Shared.EnableBilingualItemNamesConfig.Value);
        Assert.Equal(new[] { "refresh_previews", "refresh_previews" }, dock.Calls);
    }

    [Fact]
    public void Detailed_preview_defaults_on_and_controls_both_features_with_one_row()
    {
        var dock = new Dock();
        var row = dock.Row("DetailedPreview");
        Assert.Equal("Detailed Preview", row.ResolveLabel("en"));
        Assert.True(row.ReadToggle!());
        row.WriteToggle!(false);
        Assert.False(dock.Shared.EnableDetailedPreviewConfig.Value);
        row.WriteToggle(true);
        Assert.True(dock.Shared.EnableDetailedPreviewConfig.Value);
    }

    [Fact]
    public void Run_skill_impact_defaults_on_and_refreshes_previews_when_toggled()
    {
        var dock = new Dock();
        var row = dock.Row("RunSkillImpact");
        Assert.Equal("Run Skill Impact", row.ResolveLabel("en"));
        Assert.Equal("技能本局收益", row.ResolveLabel("zh-CN"));
        Assert.Equal("技能本局收益", row.ResolveLabel("zh-TW"));
        Assert.True(row.ReadToggle!());
        row.WriteToggle!(false);
        Assert.False(dock.Shared.EnableRunSkillImpactConfig.Value);
        Assert.False(row.ReadToggle());
        row.WriteToggle(true);
        Assert.True(dock.Shared.EnableRunSkillImpactConfig.Value);
        Assert.Equal(new[] { "refresh_previews", "refresh_previews" }, dock.Calls);
    }

    [Fact]
    public void Enchant_preview_offers_every_desktop_mode_and_writes_the_shared_setting()
    {
        var dock = new Dock();
        var row = dock.Row("EnchantPreview");

        var state = row.ResolveChoiceState!("en");
        Assert.Equal(new[] { "OFF", "AUTO", "ON" }, state.Options);
        Assert.Equal(2, state.SelectedIndex);

        row.SelectStandardChoice!(1);

        Assert.Equal(
            PreviewVisibilityMode.AutoOnPedestalChoice,
            dock.Shared.EnchantPreviewModeConfig.Value
        );
        Assert.Equal(1, row.ResolveChoiceState("en").SelectedIndex);
        Assert.Equal(new[] { "refresh_previews" }, dock.Calls);
    }

    [Fact]
    public void Combat_status_writes_the_shared_default_on_setting()
    {
        var dock = new Dock();
        var row = dock.Row("CombatStatusBar");
        Assert.Equal("Combat Status", row.ResolveLabel("en"));
        Assert.True(row.ReadToggle!());
        row.WriteToggle!(false);
        Assert.False(dock.Shared.EnableCombatStatusBarConfig.Value);
        row.WriteToggle(true);
        Assert.True(dock.Shared.EnableCombatStatusBarConfig.Value);
        Assert.Empty(dock.Calls);
    }

    [Fact]
    public void Network_latency_defaults_on_and_writes_the_shared_setting()
    {
        var dock = new Dock();
        var row = dock.Row("ShowNetworkLatency");
        Assert.Equal("Network Latency", row.ResolveLabel("en"));
        Assert.Equal(
            NetworkLatencySettingsDockEntry.Labels.Resolve("zh-Hans", L.CurrentMode),
            row.ResolveLabel("zh-Hans")
        );
        Assert.Equal(
            "网络延迟",
            NetworkLatencySettingsDockEntry.Labels.Resolve("zh-Hans", BppChineseLocaleMode.Mainland)
        );
        Assert.Equal(
            "網路延遲",
            NetworkLatencySettingsDockEntry.Labels.Resolve("zh-Hant", BppChineseLocaleMode.Taiwan)
        );
        Assert.True(row.ReadToggle!());
        row.WriteToggle!(false);
        Assert.False(dock.Shared.ShowNetworkLatencyConfig.Value);
        row.WriteToggle(true);
        Assert.True(dock.Shared.ShowNetworkLatencyConfig.Value);
        Assert.Empty(dock.Calls);
    }

    [Fact]
    public void Haptic_feedback_defaults_on_and_writes_the_shared_mobile_setting()
    {
        var dock = new Dock();
        var row = dock.Row("HapticFeedback");
        Assert.Equal("Haptic Feedback", row.ResolveLabel("en"));
        Assert.Equal(
            HapticFeedbackSettingsDockEntry.Labels.Resolve("zh-Hans", L.CurrentMode),
            row.ResolveLabel("zh-Hans")
        );
        Assert.Equal(
            "触觉震动",
            HapticFeedbackSettingsDockEntry.Labels.Resolve("zh-Hans", BppChineseLocaleMode.Mainland)
        );
        Assert.Equal(
            "觸覺震動",
            HapticFeedbackSettingsDockEntry.Labels.Resolve("zh-Hant", BppChineseLocaleMode.Taiwan)
        );
        Assert.True(row.ReadToggle!());
        row.WriteToggle!(false);
        Assert.False(dock.Shared.EnableHapticFeedbackConfig!.Value);
        row.WriteToggle(true);
        Assert.True(dock.Shared.EnableHapticFeedbackConfig.Value);
        Assert.Empty(dock.Calls);
    }

    [Fact]
    public void Switching_upgrade_preview_off_releases_its_tooltip()
    {
        var dock = new Dock();
        var row = dock.Row("UpgradePreview");
        Assert.Equal("Upgrade preview", row.ResolveLabel("en"));
        Assert.False(dock.Store.Bool("Touch", "UpgradePreview").Value);
        Assert.False(row.ReadToggle!());

        row.WriteToggle!(true);
        Assert.True(dock.Store.Bool("Touch", "UpgradePreview").Value);
        Assert.Empty(dock.Calls);

        row.WriteToggle(false);
        Assert.False(dock.Store.Bool("Touch", "UpgradePreview").Value);
        Assert.Equal(new[] { "release_upgrade_preview:switched_off" }, dock.Calls);
    }

    [Fact]
    public void Preview_text_size_starts_at_the_old_size_and_refreshes_the_preview()
    {
        var dock = new Dock();
        var row = dock.Row("PreviewTextSize");
        Assert.Equal("Preview text size", row.ResolveLabel("en"));
        Assert.Equal("预览字号", row.ResolveLabel("zh-Hans"));

        var state = row.ResolveChoiceState!("en");
        Assert.Equal(new[] { "75%", "90%", "100%" }, state.Options);
        Assert.Equal(0, state.SelectedIndex);

        row.SelectStandardChoice!(2);

        Assert.Equal(100, dock.Store.Int("Touch", "PreviewTextSize").Value);
        Assert.Equal(2, row.ResolveChoiceState("en").SelectedIndex);
        Assert.Equal(new[] { "refresh_previews" }, dock.Calls);
    }

    [Theory]
    [InlineData(75, "<size=75%>x</size>")]
    [InlineData(100, "<size=100%>x</size>")]
    [InlineData(0, "<size=50%>x</size>")]
    [InlineData(400, "<size=150%>x</size>")]
    public void Preview_text_size_wraps_within_a_readable_range(int percent, string expected) =>
        Assert.Equal(expected, TouchPreviewTextSize.Wrap("x", percent));

    [Fact]
    public void Animated_portraits_start_off_and_follow_the_shared_setting()
    {
        var dock = new Dock();
        var row = dock.Row("AnimatedHeroPortraits");
        Assert.Equal("Animated Portraits", row.ResolveLabel("en"));
        Assert.Equal("动态英雄头像", row.ResolveLabel("zh-Hans"));
        Assert.False(row.ReadToggle!());

        row.WriteToggle!(true);
        Assert.True(dock.Store.Bool("AnimatedHeroPortraits", "Enabled").Value);
        Assert.True(row.ReadToggle());
        dock.Shared.EnableAnimatedHeroPortraitsConfig.Value = false;
        Assert.False(row.ReadToggle());
        Assert.Empty(dock.Calls);
    }

    [Fact]
    public void Frame_mode_and_sleep_are_independent_of_legacy_priority()
    {
        var dock = new Dock();
        var mode = dock.Row("FrameRateMode");
        Assert.Equal("Game", dock.Android.FrameRateMode.Value);
        Assert.Equal(
            new[] { "Game default", "30 FPS", "Auto", "60 FPS" },
            mode.ResolveChoiceState!("en").Options
        );
        Assert.Equal("自动", mode.ResolveChoiceState("zh-Hans").Options[2]);
        Assert.Equal(
            "自動",
            AndroidSettingsDock.AutoRate.Resolve("zh-Hant", BppChineseLocaleMode.Taiwan)
        );
        mode.SelectStandardChoice!(2);
        Assert.Equal("Auto", dock.Android.FrameRateMode.Value);
        Assert.True(dock.Android.FrameRatePriority.Value);
        var awake = dock.Row("KeepScreenAwake");
        Assert.False(awake.ReadToggle!());
        awake.WriteToggle!(true);
        Assert.True(dock.Android.KeepScreenAwake.Value);
    }

    [Fact]
    public void Frame_rate_priority_starts_on_and_writes_the_android_setting()
    {
        var dock = new Dock();
        var row = dock.Row("FrameRatePriority");
        Assert.Equal("Frame rate priority", row.ResolveLabel("en"));
        Assert.Equal("帧率优先", row.ResolveLabel("zh-Hans"));
        Assert.True(row.ReadToggle!());

        row.WriteToggle!(false);
        Assert.False(dock.Android.FrameRatePriority.Value);
        row.WriteToggle(true);
        Assert.True(dock.Android.FrameRatePriority.Value);
        Assert.Empty(dock.Calls);
    }

    [Fact]
    public void Render_scale_starts_native_and_writes_the_android_setting()
    {
        var dock = new Dock();
        var row = dock.Row("RenderScale");
        Assert.Equal("Render scale", row.ResolveLabel("en"));
        Assert.Equal("渲染比例", row.ResolveLabel("zh-Hans"));
        var state = row.ResolveChoiceState!("en");
        Assert.Equal(new[] { "100%", "80%", "67%", "50%" }, state.Options);
        Assert.Equal(0, state.SelectedIndex);

        row.SelectStandardChoice!(3);

        Assert.Equal(50, dock.Android.RenderScale.Value);
        Assert.Equal(50, dock.Store.Int("Graphics", "RenderScale").Value);
        Assert.Empty(dock.Calls);
    }

    [Fact]
    public void Chinese_locale_writes_the_shared_setting_and_tells_the_host()
    {
        var dock = new Dock();
        var row = dock.Row("ChineseLocaleMode");

        var state = row.ResolveChoiceState!("en");
        Assert.Equal(new[] { "CN", "TW" }, state.Options);
        Assert.Equal(0, state.SelectedIndex);

        row.SelectStandardChoice!(1);

        Assert.Equal(BppChineseLocaleMode.Taiwan, dock.Shared.ChineseLocaleModeConfig.Value);
        Assert.Equal(new[] { "locale_changed" }, dock.Calls);
    }

    [Fact]
    public void Game_history_has_no_hotkey_and_follows_history_availability()
    {
        var dock = new Dock { HistoryAvailable = true };
        var row = dock.Row("GameHistory");

        Assert.Equal("Game History", row.ResolveLabel("en"));
        Assert.True(row.CollapseAfterActivate);
        Assert.True(row.IsActive());
        row.Activate!();
        Assert.Equal(new[] { "open_history" }, dock.Calls);

        dock.HistoryAvailable = false;
        Assert.False(row.IsActive());
    }

    [Fact]
    public void The_new_android_app_is_offered_only_while_the_release_needs_it()
    {
        var dock = new Dock { GameUpdateStatus = AndroidGameUpdateStatus.Current };
        var row = dock.Row("GameUpdate");

        Assert.False(row.IsActive());
        Assert.Equal("The game is up to date", row.ResolveLabel("en"));
        Assert.False(row.CollapseAfterActivate);

        dock.GameUpdateStatus = AndroidGameUpdateStatus.AppUpdated;
        Assert.True(row.IsActive());
        Assert.Equal("Install the new BazaarPlusPlus App", row.ResolveLabel("en"));
        Assert.Equal("请安装新版 BazaarPlusPlus App", row.ResolveLabel("zh-Hans"));
        row.Activate!();
        Assert.Equal(new[] { "open_game_update" }, dock.Calls);
    }

    [Fact]
    public void A_newer_game_is_named_but_offers_no_download()
    {
        var dock = new Dock { GameUpdateStatus = AndroidGameUpdateStatus.GameUpdated };
        var row = dock.Row("GameUpdate");

        Assert.False(row.IsActive());
        Assert.Equal("The Bazaar has an update: get it from its store", row.ResolveLabel("en"));
        Assert.Equal("The Bazaar 有更新，请从它的商店更新", row.ResolveLabel("zh-Hans"));
    }

    [Fact]
    public void A_game_the_release_does_not_adapt_is_named_but_offers_no_download()
    {
        var dock = new Dock { GameUpdateStatus = AndroidGameUpdateStatus.NotAdapted };
        var row = dock.Row("GameUpdate");

        Assert.False(row.IsActive());
        Assert.Equal("BazaarPlusPlus is not adapted to this game version", row.ResolveLabel("en"));
        Assert.Equal("BazaarPlusPlus 未适配此游戏版本", row.ResolveLabel("zh-Hans"));
    }

    [Theory]
    [InlineData(nameof(AndroidGameUpdateStatus.Checking), "Checking for a game update")]
    [InlineData(nameof(AndroidGameUpdateStatus.CheckFailed), "Could not check for a game update")]
    public void Game_update_without_an_answer_is_not_up_to_date(string status, string label)
    {
        var dock = new Dock { GameUpdateStatus = Enum.Parse<AndroidGameUpdateStatus>(status) };
        var row = dock.Row("GameUpdate");

        Assert.False(row.IsActive());
        Assert.Equal(label, row.ResolveLabel("en"));
        Assert.NotEqual("游戏已是最新版本", row.ResolveLabel("zh-Hans"));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    [InlineData(65536, null)]
    [InlineData(8765, "http://127.0.0.1:8765/latest/android-aarch64.json")]
    public void The_dev_manifest_seam_is_off_by_default_and_loopback_only(
        int port,
        string? expected
    )
    {
        var uri = AndroidVersionCheck.DevManifest(port);

        Assert.Equal(expected, uri?.ToString());
        if (uri != null)
            Assert.True(uri.IsLoopback);
    }

    [Fact]
    public void The_dev_manifest_port_defaults_to_off()
    {
        var android = new AndroidSettings(new MemoryStore());

        Assert.Equal(0, android.DevReleaseManifestPort.Value);
        Assert.Null(AndroidVersionCheck.DevManifest(android.DevReleaseManifestPort.Value));
    }

    [Fact]
    public void Frame_stats_run_only_when_the_developer_setting_is_on()
    {
        Assert.Null(AndroidFrameStats.Create(null));

        var store = new MemoryStore();
        Assert.False(AndroidFrameStats.Bind(store).Value);
        var path = Path.Combine(Path.GetTempPath(), $"bpp-frame-stats-{Guid.NewGuid():N}.cfg");
        try
        {
            File.WriteAllText(path, "[AndroidDev]\nFrameStats = true\n");
            Assert.NotNull(AndroidFrameStats.Create(IniSettingsStore.Open(path)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class Dock
    {
        public Dock()
        {
            Shared = new BppSettings(Store, SettingsPlatform.Mobile);
            Android = new AndroidSettings(Store);
            var registry = new SettingsDockEntryRegistry();
            AndroidSettingsDock.Register(
                registry,
                new AndroidSettingsDockSettings(
                    TouchUpgradePreviewSetting.Bind(Store),
                    TouchPreviewTextSize.Bind(Store),
                    Android.FrameRatePriority,
                    Android.FrameRateMode,
                    Android.KeepScreenAwake,
                    Android.RenderScale,
                    TouchTooltipPosition.Bind(Store)
                ),
                new AndroidSettingsDockHooks(
                    reason => Calls.Add($"release_upgrade_preview:{reason}"),
                    () => HistoryAvailable,
                    () => Calls.Add("open_history"),
                    () => GameUpdateStatus,
                    () => Calls.Add("open_game_update"),
                    () => Calls.Add("refresh_previews"),
                    () => Calls.Add("locale_changed"),
                    TooltipPositionChanged: () => Calls.Add("tooltip_position_changed"),
                    RefreshNameOverride: () =>
                        Calls.Add($"refresh_name:{Shared.EnableNameOverrideConfig.Value}"),
                    GhostPushUiState: () => GhostPushState,
                    ToggleGhostPush: enabled => Calls.Add($"toggle_ghost_push:{enabled}")
                )
            );
            var entries = registry.MaterializeWithOrder(Shared);
            Order = entries.ToDictionary(row => row.Definition.Key, row => row.Order);
            Rows = entries.OrderBy(row => row.Order).Select(row => row.Definition).ToArray();
        }

        public GhostPushUiState GhostPushState { get; set; } = GhostPushUiState.Unavailable;

        public MemoryStore Store { get; } = new();

        public BppSettings Shared { get; }

        public AndroidSettings Android { get; }

        public IReadOnlyDictionary<string, int> Order { get; }

        public IReadOnlyList<BppSettingsDockDefinition> Rows { get; }

        public List<string> Calls { get; } = new();

        public bool HistoryAvailable { get; set; }

        public AndroidGameUpdateStatus GameUpdateStatus { get; set; }

        public BppSettingsDockDefinition Row(string key) => Rows.Single(row => row.Key == key);
    }

    private sealed class MemoryStore : IBppSettingsStore
    {
        private readonly Dictionary<(string, string), object> _bound = new();

        public ISetting<T> Bind<T>(
            string section,
            string key,
            T defaultValue,
            string description,
            SettingRange<T>? acceptableRange = null
        )
            where T : IComparable
        {
            var setting = new Setting<T> { Value = defaultValue };
            _bound[(section, key)] = setting;
            return setting;
        }

        public ISetting<TooltipPositionPreset> TooltipPosition =>
            (ISetting<TooltipPositionPreset>)_bound[("Touch", "TooltipPosition")];

        public ISetting<bool> Bool(string section, string key) =>
            (ISetting<bool>)_bound[(section, key)];

        public ISetting<int> Int(string section, string key) =>
            (ISetting<int>)_bound[(section, key)];

        private sealed class Setting<T> : ISetting<T>
        {
            public T Value { get; set; } = default!;
        }
    }
}
