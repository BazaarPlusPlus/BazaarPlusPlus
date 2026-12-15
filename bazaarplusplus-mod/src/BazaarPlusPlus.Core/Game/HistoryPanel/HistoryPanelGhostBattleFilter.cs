#nullable enable
using BazaarPlusPlus.Game.HistoryPanel.Data;

namespace BazaarPlusPlus.Game.HistoryPanel;

public enum HistoryPanelGhostBattleOutcome
{
    Unknown,
    Won,
    Lost,
}

public static class HistoryPanelGhostBattleFilter
{
    public static HistoryPanelGhostBattleOutcome ResolveOutcome(HistoryBattleRecord battle)
    {
        if (
            string.Equals(
                battle.WinnerCombatantId?.Trim(),
                "Player",
                StringComparison.OrdinalIgnoreCase
            )
        )
            return HistoryPanelGhostBattleOutcome.Won;

        if (
            string.Equals(
                battle.WinnerCombatantId?.Trim(),
                "Opponent",
                StringComparison.OrdinalIgnoreCase
            )
        )
            return HistoryPanelGhostBattleOutcome.Lost;

        var result = battle.Result?.Trim();
        if (string.Equals(result, "win", StringComparison.OrdinalIgnoreCase))
            return HistoryPanelGhostBattleOutcome.Won;

        if (string.Equals(result, "loss", StringComparison.OrdinalIgnoreCase))
            return HistoryPanelGhostBattleOutcome.Lost;

        return HistoryPanelGhostBattleOutcome.Unknown;
    }
}
