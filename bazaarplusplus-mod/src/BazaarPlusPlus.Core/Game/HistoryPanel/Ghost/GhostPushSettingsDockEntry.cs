#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public sealed class GhostPushSettingsDockEntry(
    Func<GhostPushUiState> readState,
    Action<bool> onToggle
) : ISettingsDockEntry
{
    public int Order => BppSettingsDockOrder.GhostPushNotifications;

    public BppSettingsDockDefinition Build(BppSettings config) =>
        BppSettingsDockDefinition.Toggle(
            "GhostPushNotifications",
            language => Label(readState()).Resolve(language, L.CurrentMode),
            read: () =>
                readState()
                    is GhostPushUiState.Enabled
                        or GhostPushUiState.Enabling
                        or GhostPushUiState.TrayOfflineEnabled,
            write: onToggle,
            isInteractable: () =>
                readState()
                    is not (
                        GhostPushUiState.Enabling
                        or GhostPushUiState.Disabling
                        or GhostPushUiState.SignInRequired
                        or GhostPushUiState.Unavailable
                        or GhostPushUiState.TrayOfflineDisabled
                    ),
            isVisible: _ => readState() != GhostPushUiState.Unavailable
        );

    private static LocalizedTextSet Label(GhostPushUiState state) =>
        state switch
        {
            GhostPushUiState.Enabling => new(
                "Ghost Battle Push (Enabling...)",
                "幽灵战报推送（开启中…）",
                "幽靈戰報推播（開啟中…）"
            ),
            GhostPushUiState.Disabling => new(
                "Ghost Battle Push (Disabling...)",
                "幽灵战报推送（关闭中…）",
                "幽靈戰報推播（關閉中…）"
            ),
            GhostPushUiState.ConflictOtherDevice => new(
                "Ghost Battle Push (Active on another device — toggle to switch)",
                "幽灵战报推送（已在其他设备开启，开启将切换至本机）",
                "幽靈戰報推播（已在其他裝置開啟，開啟將切換至本機）"
            ),
            GhostPushUiState.PermissionDenied => new(
                "Ghost Battle Push (Allow notifications in system settings)",
                "幽灵战报推送（请在系统设置中允许通知）",
                "幽靈戰報推播（請在系統設定中允許通知）"
            ),
            GhostPushUiState.SignInRequired => new(
                "Ghost Battle Push (Sign in to enable)",
                "幽灵战报推送（请先登录游戏）",
                "幽靈戰報推播（請先登入遊戲）"
            ),
            GhostPushUiState.TrayOfflineEnabled => new(
                "Ghost Battle Push (Tray offline — toggle off to pause)",
                "幽灵战报推送（托盘未运行，关闭后不再自动开启）",
                "幽靈戰報推播（系統列未執行，關閉後不再自動開啟）"
            ),
            GhostPushUiState.TrayOfflineDisabled => new(
                "Ghost Battle Push (Off — start installer tray to enable)",
                "幽灵战报推送（已关闭，启动安装器托盘后可开启）",
                "幽靈戰報推播（已關閉，啟動安裝器系統列後可開啟）"
            ),
            _ => new("Ghost Battle Push", "幽灵战报推送", "幽靈戰報推播"),
        };
}
