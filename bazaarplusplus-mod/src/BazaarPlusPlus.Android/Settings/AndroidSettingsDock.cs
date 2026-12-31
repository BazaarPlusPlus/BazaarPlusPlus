using BazaarPlusPlus.Android.Lobby;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.BilingualItemNames;
using BazaarPlusPlus.Game.ChineseTranslations;
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Game.DetailedPreview;
using BazaarPlusPlus.Game.Haptics;
using BazaarPlusPlus.Game.HeroPortraits;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.ItemEnchantPreview;
using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.Game.NameOverride;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Game.RunSkillImpact;
using BazaarPlusPlus.Game.Screenshots;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Game.VoiceSubtitles;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile;
using BazaarPlusPlus.Mobile.Previews;

namespace BazaarPlusPlus.Android.Settings;

internal sealed record AndroidSettingsDockHooks(
    Action<string> ReleaseUpgradePreview,
    Func<bool> HistoryAvailable,
    Action OpenHistory,
    Func<AndroidGameUpdateStatus> GameUpdateStatus,
    Action OpenGameUpdate,
    Action? RefreshPreviews = null,
    Action? ChineseLocaleModeChanged = null,
    Action? TooltipPositionChanged = null,
    Action? RefreshNameOverride = null,
    Action? RefreshRankDisplay = null,
    Action<bool>? HapticFeedbackChanged = null,
    Func<bool>? HapticFeedbackAvailable = null,
    Func<GhostPushUiState>? GhostPushUiState = null,
    Action<bool>? ToggleGhostPush = null
);

internal sealed record AndroidSettingsDockSettings(
    ISetting<bool> UpgradePreview,
    ISetting<int> PreviewTextSize,
    ISetting<bool> FrameRatePriority,
    ISetting<string> FrameRateMode,
    ISetting<bool> KeepScreenAwake,
    ISetting<int> RenderScale,
    ISetting<TooltipPositionPreset> TooltipPosition
);

internal static class AndroidSettingsDock
{
    public static readonly LocalizedTextSet AppUpdated = new(
        "Install the new BazaarPlusPlus App",
        "请安装新版 BazaarPlusPlus App",
        "請安裝新版 BazaarPlusPlus App"
    );
    public static readonly LocalizedTextSet GameUpToDate = new(
        "The game is up to date",
        "游戏已是最新版本",
        "遊戲已是最新版本"
    );
    public static readonly LocalizedTextSet GameNotAdapted = new(
        "BazaarPlusPlus is not adapted to this game version",
        "BazaarPlusPlus 未适配此游戏版本",
        "BazaarPlusPlus 未適配此遊戲版本"
    );
    public static readonly LocalizedTextSet GameUpdateChecking = new(
        "Checking for a game update",
        "正在检查游戏更新",
        "正在檢查遊戲更新"
    );
    public static readonly LocalizedTextSet GameUpdateCheckFailed = new(
        "Could not check for a game update",
        "无法检查游戏更新",
        "無法檢查遊戲更新"
    );

    private static readonly LocalizedTextSet FrameRate = new("Frame rate", "帧率", "幀率");
    private static readonly LocalizedTextSet GameRate = new("Game default", "跟随游戏", "跟隨遊戲");
    internal static readonly LocalizedTextSet AutoRate = new("Auto", "自动", "自動");
    private static readonly LocalizedTextSet KeepAwake = new(
        "Keep screen awake",
        "保持屏幕常亮",
        "保持螢幕常亮"
    );

    public static readonly LocalizedTextSet FrameRatePriorityLabel = new(
        "Frame rate priority",
        "帧率优先",
        "幀率優先"
    );

    public static void Install(
        BppSettings shared,
        AndroidSettingsDockSettings settings,
        AndroidSettingsDockHooks hooks
    )
    {
        var registry = new SettingsDockEntryRegistry();
        Register(registry, settings, hooks);
        BppSettingsDockCatalog.Install(shared, registry);
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.settings.rows_registered"),
            ("rows", BppSettingsDockCatalog.Definitions.Count),
            ("keys", string.Join(",", BppSettingsDockCatalog.Definitions.Select(row => row.Key)))
        );
    }

    public static void Register(
        SettingsDockEntryRegistry registry,
        AndroidSettingsDockSettings settings,
        AndroidSettingsDockHooks hooks
    )
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(hooks);

        registry.Register(
            NameOverrideSettingsDockEntry.Create(enabled =>
            {
                LogChanged("StreamerMode", "EnableNameOverride", enabled);
                hooks.RefreshNameOverride?.Invoke();
            })
        );
        registry.Register(
            BilingualItemNamesSettingsDockEntry.Create(enabled =>
            {
                LogChanged("BilingualItemNames", "Enabled", enabled);
                hooks.RefreshPreviews?.Invoke();
            })
        );
        registry.Register(
            DetailedPreviewSettingsDockEntry.Create(enabled =>
            {
                LogChanged("DetailedPreview", "Enabled", enabled);
                hooks.RefreshPreviews?.Invoke();
            })
        );
        registry.Register(
            RunSkillImpactSettingsDockEntry.Create(enabled =>
            {
                LogChanged("RunSkillImpact", "Enabled", enabled);
                hooks.RefreshPreviews?.Invoke();
            })
        );
        registry.Register(
            TouchPreviewTextSize.DockEntry(
                settings.PreviewTextSize,
                percent =>
                {
                    LogChanged("Touch", "PreviewTextSize", percent);
                    hooks.RefreshPreviews?.Invoke();
                }
            )
        );
        registry.Register(
            TouchTooltipPosition.DockEntry(
                settings.TooltipPosition,
                preset =>
                {
                    LogChanged("Touch", "TooltipPosition", preset);
                    hooks.TooltipPositionChanged?.Invoke();
                }
            )
        );
        registry.Register(
            CyclingSettingsDockEntry<bool>.Toggle(
                BppSettingsDockOrder.BazaarDbUpload,
                "BazaarDbUpload",
                BazaarDbBundleSettingsMenuLabel.Resolve,
                config => config.BazaarDbUploadEnabled.Value,
                (config, enabled) => config.BazaarDbUploadEnabled.Value = enabled,
                enabled => LogChanged("BazaarDB", "UploadScreenshots", enabled)
            )
        );
        registry.Register(
            CombatStatusBarSettingsDockEntry.Create(enabled =>
                LogChanged("CombatStatusBar", "Enabled", enabled)
            )
        );
        registry.Register(
            NetworkLatencySettingsDockEntry.Create(enabled =>
                LogChanged("NetworkLatency", "ShowBadge", enabled)
            )
        );
        registry.Register(
            HapticFeedbackSettingsDockEntry.Create(
                enabled =>
                {
                    LogChanged("HapticFeedback", "Enabled", enabled);
                    hooks.HapticFeedbackChanged?.Invoke(enabled);
                },
                hooks.HapticFeedbackAvailable
            )
        );
        registry.Register(
            ItemEnchantPreviewSettingsDockEntry.Create(mode =>
            {
                LogChanged("EnchantPreview", "Mode", mode);
                hooks.RefreshPreviews?.Invoke();
            })
        );
        registry.Register(
            LegendaryPositionSettingsDockEntry.Create(mode =>
            {
                LogChanged("LegendaryPositionDisplay", "Mode", mode);
                hooks.RefreshRankDisplay?.Invoke();
            })
        );
        registry.Register(
            TouchUpgradePreviewSetting.DockEntry(
                settings.UpgradePreview,
                enabled =>
                {
                    LogChanged("Touch", "UpgradePreview", enabled);
                    if (!enabled)
                        hooks.ReleaseUpgradePreview("switched_off");
                }
            )
        );
        registry.Register(
            ChineseLocaleModeSettingsDockEntry.Create(() =>
            {
                LogChanged("BazaarPlusPlus", "ChineseLocaleMode", L.CurrentMode);
                hooks.ChineseLocaleModeChanged?.Invoke();
            })
        );
        registry.Register(
            new HistoryPanelSettingsDockEntry(
                resolveHotkeyDisplay: null,
                hooks.HistoryAvailable,
                hooks.OpenHistory
            )
        );
        registry.Register(
            new GhostPushSettingsDockEntry(
                hooks.GhostPushUiState
                    ?? (() => BazaarPlusPlus.Game.HistoryPanel.Ghost.GhostPushUiState.Unavailable),
                hooks.ToggleGhostPush ?? (_ => { })
            )
        );
        VoiceSubtitlesSettingsDockEntry.RegisterAll(registry);
        registry.Register(ChineseTranslationSettingsDockEntry.Create());
        registry.Register(new GameUpdateEntry(hooks));
        registry.Register(AnimatedHeroPortraitsSettingsDockEntry.Create());
        registry.Register(
            CyclingSettingsDockEntry<bool>.Toggle(
                BppSettingsDockOrder.FrameRatePriority,
                "FrameRatePriority",
                languageCode => FrameRatePriorityLabel.Resolve(languageCode, L.CurrentMode),
                _ => settings.FrameRatePriority.Value,
                (_, enabled) => settings.FrameRatePriority.Value = enabled,
                enabled => LogChanged("Graphics", "FrameRatePriority", enabled)
            )
        );
        registry.Register(
            new CyclingSettingsDockEntry<string>(
                BppSettingsDockOrder.FrameRateMode,
                "FrameRateMode",
                language => FrameRate.Resolve(language, L.CurrentMode),
                ["Game", "30", "Auto", "60"],
                _ => settings.FrameRateMode.Value,
                (_, mode) => settings.FrameRateMode.Value = mode,
                mode => mode != "Game",
                (mode, language) =>
                    mode switch
                    {
                        "Game" => GameRate.Resolve(language, L.CurrentMode),
                        "Auto" => AutoRate.Resolve(language, L.CurrentMode),
                        _ => mode + " FPS",
                    },
                mode => LogChanged("Graphics", "FrameRateMode", mode)
            )
        );
        registry.Register(
            CyclingSettingsDockEntry<bool>.Toggle(
                BppSettingsDockOrder.KeepScreenAwake,
                "KeepScreenAwake",
                language => KeepAwake.Resolve(language, L.CurrentMode),
                _ => settings.KeepScreenAwake.Value,
                (_, enabled) => settings.KeepScreenAwake.Value = enabled,
                enabled => LogChanged("Graphics", "KeepScreenAwake", enabled)
            )
        );
        registry.Register(
            TouchRenderScaleSetting.DockEntry(
                settings.RenderScale,
                percent => LogChanged("Graphics", "RenderScale", percent)
            )
        );
    }

    private static void LogChanged(string section, string key, object value) =>
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.settings.changed"),
            ("section", section),
            ("key", key),
            ("value", value)
        );

    private sealed class GameUpdateEntry(AndroidSettingsDockHooks hooks) : ISettingsDockEntry
    {
        public int Order => BppSettingsDockOrder.GameUpdate;

        public BppSettingsDockDefinition Build(BppSettings config) =>
            new(
                "GameUpdate",
                languageCode =>
                    Label(hooks.GameUpdateStatus()).Resolve(languageCode, L.CurrentMode),
                () => hooks.GameUpdateStatus() == AndroidGameUpdateStatus.AppUpdated,
                hooks.OpenGameUpdate,
                collapseAfterActivate: false
            );

        private static LocalizedTextSet Label(AndroidGameUpdateStatus status) =>
            status switch
            {
                AndroidGameUpdateStatus.GameUpdated => AndroidTouchText.GameUpdated,
                AndroidGameUpdateStatus.AppUpdated => AppUpdated,
                AndroidGameUpdateStatus.Current => GameUpToDate,
                AndroidGameUpdateStatus.NotAdapted => GameNotAdapted,
                AndroidGameUpdateStatus.CheckFailed => GameUpdateCheckFailed,
                _ => GameUpdateChecking,
            };
    }
}
