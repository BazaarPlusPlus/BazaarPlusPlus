using BazaarPlusPlus.Game.PvpBattles;

namespace BazaarPlusPlus.Game.FullRunReplay;

public static class FullRunPveManifest
{
    public static PvpBattleManifest Create<TMessage>(
        FullRunPveBattleRef battle,
        TMessage spawn,
        IPvpBattleReads<TMessage> reads
    )
        where TMessage : class
    {
        var attributes = reads.PlayerAttributes(spawn);
        int? Attribute(string name) =>
            attributes != null && attributes.TryGetValue(name, out var value) ? value : null;
        return new()
        {
            BattleId = battle.BattleId,
            RunId = FullRunReplayGuard.ActiveRunId,
            Day = battle.Day,
            Hour = battle.Hour,
            EncounterId =
                battle.EncounterId ?? reads.OpeningText(spawn, PvpOpeningText.EncounterId),
            CombatKind = "Combat",
            Outcome = new() { WinnerCombatantId = battle.Winner },
            Participants = new()
            {
                PlayerHero = reads.PlayerText(PvpPlayerText.Hero),
                PlayerLevel = Attribute("Level"),
                PlayerPrestige = Attribute("Prestige"),
                PlayerGold = Attribute("Gold"),
                PlayerIncome = Attribute("Income"),
                OpponentHero = "Common",
            },
            Snapshots = new()
            {
                PlayerHand = Capture(reads.PlayerBoard(PvpSnapshotSection.Hand)),
                PlayerSkills = Capture(reads.PlayerBoard(PvpSnapshotSection.Skills)),
                OpponentHand = Capture(reads.OpponentBoard(spawn, PvpSnapshotSection.Hand)),
                OpponentSkills = Capture(reads.OpponentBoard(spawn, PvpSnapshotSection.Skills)),
                PlayerAttributes = attributes,
                PlayerUnlockedHandSockets = reads.PlayerUnlockedHandSockets(),
                PlayerUnlockedStashSockets = reads.PlayerUnlockedStashSockets(),
            },
        };
    }

    private static PvpBattleCardSetCapture Capture(IReadOnlyList<PvpBattleCardSnapshot> cards) =>
        new()
        {
            Items = cards.ToList(),
            Status =
                cards.Count == 0
                    ? PvpBattleCaptureStatus.CapturedEmpty
                    : PvpBattleCaptureStatus.Captured,
            Source = PvpBattleCaptureSource.OpeningMessage,
        };
}
