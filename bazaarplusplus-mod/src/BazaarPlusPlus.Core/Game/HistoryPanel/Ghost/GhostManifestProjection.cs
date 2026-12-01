#nullable enable
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.ModApi.Bundle;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public static class GhostManifestProjection
{
    internal static PvpBattleManifest BuildRecorderPerspectiveManifest(
        GhostBundleReference reference,
        string runId,
        RunBattleV6 battle,
        IPvpBattleEvidenceBinding evidence
    ) => BuildUploaderManifest(reference.LocalBattleId, runId, battle, evidence);

    /// <summary>Ghost import and History Sampler both read the Bundle in the recorder's perspective.</summary>
    public static PvpBattleManifest BuildUploaderManifest(
        string battleId,
        string runId,
        RunBattleV6 battle,
        IPvpBattleEvidenceBinding evidence
    ) =>
        new()
        {
            BattleId = battleId,
            RunId = runId,
            RecordedAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(battle.Facts.RecordedAtMs),
            CombatKind = battle.Facts.CombatKind,
            Day = battle.Facts.Day,
            Hour = battle.Facts.Hour,
            EncounterId = battle.Facts.EncounterId,
            Participants = new PvpBattleParticipants
            {
                PlayerName = battle.Participants.Player.DisplayName,
                PlayerAccountId = battle.Participants.Player.AccountId,
                PlayerHero = battle.Participants.Player.HeroName,
                PlayerRank = battle.Participants.Player.Rank,
                PlayerRating = battle.Participants.Player.Rating,
                PlayerLevel = battle.Participants.Player.Level,
                PlayerPrestige = battle.Participants.Player.Prestige,
                PlayerIncome = battle.Participants.Player.Income,
                PlayerGold = battle.Participants.Player.Gold,
                PlayerVictories = battle.Participants.Player.Victories,
                OpponentName = battle.Participants.Opponent.DisplayName,
                OpponentAccountId = battle.Participants.Opponent.AccountId,
                OpponentHero = battle.Participants.Opponent.HeroName,
                OpponentRank = battle.Participants.Opponent.Rank,
                OpponentRating = battle.Participants.Opponent.Rating,
                OpponentLevel = battle.Participants.Opponent.Level,
                OpponentPrestige = battle.Participants.Opponent.Prestige,
                OpponentVictories = battle.Participants.Opponent.Victories,
            },
            Outcome = new PvpBattleOutcome
            {
                Result = battle.Facts.Result,
                WinnerCombatantId = battle.Facts.WinnerCombatantId,
                LoserCombatantId = battle.Facts.LoserCombatantId,
            },
            Snapshots = new PvpBattleSnapshots
            {
                PlayerHand = BuildCapture(battle.Snapshots, "player_hand", evidence),
                PlayerSkills = BuildCapture(battle.Snapshots, "player_skills", evidence),
                OpponentHand = BuildCapture(battle.Snapshots, "opponent_hand", evidence),
                OpponentSkills = BuildCapture(battle.Snapshots, "opponent_skills", evidence),
            },
        };

    internal static List<PvpBattleCardDocument>? BuildCardDocuments(
        IReadOnlyList<BattleCardV6>? items,
        IPvpBattleEvidenceBinding evidence
    ) =>
        items == null
            ? null
            : PvpBattleSnapshotsCodec.ToCardDocuments(
                items.Select(item => MapCard(item, evidence)).OfType<PvpBattleCardSnapshot>()
            );

    private static PvpBattleCardSetCapture BuildCapture(
        BattleCardSnapshotsV6? snapshots,
        string label,
        IPvpBattleEvidenceBinding evidence
    )
    {
        var source = snapshots?.CardSets?.FirstOrDefault(set =>
            string.Equals(set.Label, label, StringComparison.Ordinal)
        );
        if (source == null)
            return new PvpBattleCardSetCapture { Status = PvpBattleCaptureStatus.Missing };
        return new PvpBattleCardSetCapture
        {
            Status = ParseEnum(source.Status, PvpBattleCaptureStatus.Missing),
            Source = ParseEnum(source.Source, PvpBattleCaptureSource.Unknown),
            Items = source
                .Items.Select(item => MapCard(item, evidence))
                .OfType<PvpBattleCardSnapshot>()
                .ToList(),
        };
    }

    // Bundle cards carry native enum integers. Size zero means the game supplied no size.
    private static PvpBattleCardSnapshot? MapCard(
        BattleCardV6 item,
        IPvpBattleEvidenceBinding evidence
    )
    {
        if (!TryFacet<CardType>(evidence, PvpCardEnum.CardType, item.Type, out var type))
            return Dropped(PvpCardEnum.CardType, item.Type);
        CardSize? size = null;
        if (item.Size != 0)
        {
            if (!TryFacet<CardSize>(evidence, PvpCardEnum.CardSize, item.Size, out var known))
                return Dropped(PvpCardEnum.CardSize, item.Size);
            size = known;
        }
        return new PvpBattleCardSnapshot
        {
            InstanceId = item.InstanceId,
            TemplateId = item.TemplateId,
            Type = type,
            Size = size,
            Section =
                item.Section is { } section
                && TryFacet<CardSection>(
                    evidence,
                    PvpCardEnum.InventorySection,
                    section,
                    out var cardSection
                )
                    ? cardSection
                    : null,
            Socket =
                item.Socket is { } socket
                && TryFacet<CardSocket>(
                    evidence,
                    PvpCardEnum.ContainerSocket,
                    socket,
                    out var cardSocket
                )
                    ? cardSocket
                    : null,
            Name = item.Name,
            Tier = item.Tier,
            Enchant = item.Enchant,
            Tags = item.Tags.ToList(),
            HiddenTags = item.HiddenTags?.ToList(),
            Attributes = new Dictionary<string, int>(item.Attributes),
        };
    }

    private static bool TryFacet<TFacet>(
        IPvpBattleEvidenceBinding evidence,
        PvpCardEnum kind,
        int value,
        out TFacet facet
    )
        where TFacet : struct, Enum
    {
        facet = default;
        return evidence.TryCardEnumName(kind, value, out var name)
            && PvpBattleSnapshotsCodec.TryParseFacet(name, out facet);
    }

    private static PvpBattleCardSnapshot? Dropped(PvpCardEnum kind, int value)
    {
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.HistoryPanel,
                "history_panel.ghost_manifest.card_dropped",
                storm: ["kind"]
            ),
            ("kind", kind),
            ("value", value)
        );
        return null;
    }

    private static TEnum ParseEnum<TEnum>(string? value, TEnum fallback)
        where TEnum : struct =>
        !string.IsNullOrWhiteSpace(value)
        && Enum.TryParse<TEnum>(value.Trim(), true, out var parsed)
            ? parsed
            : fallback;
}
