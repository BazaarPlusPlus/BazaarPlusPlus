#nullable enable
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Infrastructure;
using CombatStatusBarFeature = BazaarPlusPlus.Game.CombatStatusBar.CombatStatusBar;

namespace BazaarPlusPlus.Game.OverlayPanels;

internal static class BppUiChromeSuppression
{
    public static IDisposable? Begin(BppUiChromeSuppressionMode mode)
    {
        return mode switch
        {
            BppUiChromeSuppressionMode.Screenshot => UiSuppressionScope.Begin(
                BppPanelDockButtonsController.BeginScreenshotSuppression,
                TouchShortcutSuppression.Begin,
                CombatStatusBarFeature.BeginScreenshotSuppression,
                DesktopNetworkLatencyHud.BeginScreenshotSuppression,
                DesktopGhostLobbyNoticeHud.BeginScreenshotSuppression
            ),
            BppUiChromeSuppressionMode.ReplayRecording => UiSuppressionScope.Begin(
                BppPanelDockButtonsController.BeginScreenshotSuppression,
                DesktopNetworkLatencyHud.BeginScreenshotSuppression,
                DesktopGhostLobbyNoticeHud.BeginScreenshotSuppression
            ),
            _ => throw new ArgumentOutOfRangeException(
                nameof(mode),
                mode,
                "Unknown BPP UI chrome suppression mode."
            ),
        };
    }
}
