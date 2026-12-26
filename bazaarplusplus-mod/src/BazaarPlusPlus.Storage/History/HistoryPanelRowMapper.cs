#nullable enable
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Storage.BundleQueue;
using BazaarPlusPlus.Storage.RunLog;
using Microsoft.Data.Sqlite;

namespace BazaarPlusPlus.Game.HistoryPanel.Storage;

public static class HistoryRunColumns
{
    // Unfinished History-Only Runs are abandoned because the mod can never resume them.
    private static readonly string RunStatusColumn =
        $"CASE WHEN status = 'active' AND NOT {RunLogStore.ResumableRunCondition(RunLogSchema.RunsTableName)} "
        + "THEN 'abandoned' ELSE status END AS run_status";

    // Active and unfinished History-Only runs have no final totals. Count across all
    // local battles, independent of the current page. SUM stays NULL without a known outcome.
    private static string RunTotal(string column, int outcome) =>
        "CASE WHEN victories IS NULL AND losses IS NULL THEN "
        + $"(SELECT SUM(NULLIF(({RunLogSchema.HistoryRecorderOutcome}), 0) = {outcome}) "
        + "FROM battles INDEXED BY idx_battles_history_local WHERE source = 'LOCAL' AND battles.run_id = runs.run_id) "
        + $"ELSE {column} END AS {column}";

    public static readonly string Select =
        "run_id, hero, game_mode, started_at_ms, last_seen_at_ms, player_rank, player_rating, "
        + RunStatusColumn
        + ", day, hour, final_day, final_hour, max_health AS final_max_health, "
        + "prestige AS final_prestige, level AS final_level, income AS final_income, gold AS final_gold, "
        + RunTotal("victories", 1)
        + ", "
        + RunTotal("losses", -1)
        + ", ended_at_ms, "
        + "player_peak_rating, final_player_peak_rating, final_player_rank, final_player_rating, final_player_rating_delta, "
        + $"CASE WHEN {BundleQueueStore.ProtectedRunCondition(RunLogSchema.RunsTableName)} THEN 1 ELSE 0 END AS seal_protected, "
        + $"EXISTS (SELECT 1 FROM run_events e WHERE e.run_id = runs.run_id AND e.kind = '{RunMessageStreamKinds.Message}') AS has_full_run_replay";
}

public static class HistoryPanelRowMapper
{
    public static HistoryRunRecord ReadRun(SqliteDataReader reader)
    {
        var startedAt = DateTimeOffset.FromUnixTimeMilliseconds(
            reader.GetInt64(reader.GetOrdinal("started_at_ms"))
        );
        var endedAt = GetNullableDateTimeOffset(reader, "ended_at_ms");
        var finalDay = GetNullableInt32(reader, "final_day") ?? GetNullableInt32(reader, "day");
        var finalHour = GetNullableInt32(reader, "final_hour") ?? GetNullableInt32(reader, "hour");
        var lastSeen = endedAt ?? GetNullableDateTimeOffset(reader, "last_seen_at_ms") ?? startedAt;
        var rawStatus = reader.GetString(reader.GetOrdinal("run_status"));

        var rating = GetNullableInt32(reader, "final_player_rating");
        var delta = GetNullableInt32(reader, "final_player_rating_delta");
        var startPeak = GetNullableInt32(reader, "player_peak_rating");
        var peak = GetNullableInt32(reader, "final_player_peak_rating");
        return new HistoryRunRecord(
            reader.GetString(reader.GetOrdinal("run_id")),
            reader.GetString(reader.GetOrdinal("hero")),
            reader.GetString(reader.GetOrdinal("game_mode")),
            startedAt,
            endedAt,
            lastSeen,
            finalDay,
            finalHour,
            GetNullableInt32(reader, "final_max_health"),
            GetNullableInt32(reader, "final_prestige"),
            GetNullableInt32(reader, "final_level"),
            GetNullableInt32(reader, "final_income"),
            GetNullableInt32(reader, "final_gold"),
            GetNullableString(reader, "final_player_rank")
                ?? GetNullableString(reader, "player_rank"),
            rating ?? GetNullableInt32(reader, "player_rating"),
            delta,
            GetNullableInt32(reader, "victories"),
            GetNullableInt32(reader, "losses"),
            rawStatus
        )
        {
            PlayerPeakRating = peak ?? startPeak,
            IsNewPeak =
                peak.HasValue
                && rating == peak
                && (startPeak.HasValue ? peak > startPeak : delta > 0),
            HasFullRunReplay = reader.GetInt64(reader.GetOrdinal("has_full_run_replay")) != 0,
            IsSealProtected = reader.GetInt64(reader.GetOrdinal("seal_protected")) != 0,
        };
    }

    public static HistoryBattleRecord ReadLocalBattle(SqliteDataReader reader, string battleId) =>
        ReadLocalBattle(
            reader,
            battleId,
            ReplayAvailabilityCodec.FromLocalPayload(
                GetNullableString(reader, "local_payload_state")
            )
        );

    public static HistoryBattleRecord ReadGhostBattle(SqliteDataReader reader) =>
        ReadGhostBattle(
            reader,
            ReplayAvailabilityCodec.Parse(GetNullableString(reader, "ghost_replay_state"))
        );

    // The favorite's replay availability comes from its own copy, independent of its origin.
    public static HistoryFavoriteRecord ReadFavorite(SqliteDataReader reader)
    {
        var battleId = reader.GetString(reader.GetOrdinal("battle_id"));
        var replay = ReplayAvailabilityCodec.FromFavoritePayload(
            reader.GetString(reader.GetOrdinal("favorite_payload_state"))
        );
        var battle =
            reader.GetString(reader.GetOrdinal("source")) == "GHOST"
                ? ReadGhostBattle(reader, replay)
                : ReadLocalBattle(reader, battleId, replay);
        return new HistoryFavoriteRecord(
            battle,
            DateTimeOffset.FromUnixTimeMilliseconds(
                reader.GetInt64(reader.GetOrdinal("favorited_at_ms"))
            ),
            reader.GetString(reader.GetOrdinal("note"))
        );
    }

    private static HistoryBattleRecord ReadLocalBattle(
        SqliteDataReader reader,
        string battleId,
        ReplayAvailability replay
    )
    {
        return new HistoryBattleRecord(
            battleId,
            reader.GetString(reader.GetOrdinal("run_id")),
            DateTimeOffset.FromUnixTimeMilliseconds(
                reader.GetInt64(reader.GetOrdinal("recorded_at_ms"))
            ),
            GetNullableInt32(reader, "day"),
            GetNullableInt32(reader, "hour"),
            GetNullableString(reader, "encounter_id"),
            GetNullableString(reader, "player_hero"),
            GetNullableString(reader, "player_rank"),
            GetNullableInt32(reader, "player_rating"),
            GetNullableInt32(reader, "player_level"),
            GetNullableInt32(reader, "player_prestige"),
            GetNullableInt32(reader, "player_victories"),
            GetNullableString(reader, "opponent_name"),
            GetNullableString(reader, "opponent_hero"),
            GetNullableString(reader, "opponent_rank"),
            GetNullableInt32(reader, "opponent_rating"),
            GetNullableInt32(reader, "opponent_level"),
            GetNullableInt32(reader, "opponent_prestige"),
            GetNullableInt32(reader, "opponent_victories"),
            GetNullableString(reader, "opponent_account_id"),
            GetNullableString(reader, "combat_kind"),
            GetNullableString(reader, "result"),
            GetNullableString(reader, "winner_combatant_id"),
            GetNullableString(reader, "loser_combatant_id"),
            default,
            isFinalBattle: false,
            source: HistoryBattleSource.Local,
            replay
        );
    }

    private static HistoryBattleRecord ReadGhostBattle(
        SqliteDataReader reader,
        ReplayAvailability replay
    )
    {
        var battleId = SafeGetNullableString(reader, "battle_id") ?? "unknown";
        return GhostBattleLocalProjector.CreateHistoryBattleRecord(
            battleId,
            DateTimeOffset.FromUnixTimeMilliseconds(
                reader.GetInt64(reader.GetOrdinal("recorded_at_ms"))
            ),
            GetNullableInt32(reader, "day"),
            GetNullableInt32(reader, "hour"),
            GetNullableString(reader, "encounter_id"),
            GetNullableString(reader, "player_name"),
            GetNullableString(reader, "player_account_id"),
            GetNullableString(reader, "player_hero"),
            GetNullableString(reader, "player_rank"),
            GetNullableInt32(reader, "player_rating"),
            GetNullableInt32(reader, "player_level"),
            GetNullableInt32(reader, "player_prestige"),
            GetNullableInt32(reader, "player_victories"),
            GetNullableString(reader, "opponent_hero"),
            GetNullableString(reader, "opponent_rank"),
            GetNullableInt32(reader, "opponent_rating"),
            GetNullableInt32(reader, "opponent_level"),
            GetNullableInt32(reader, "opponent_prestige"),
            GetNullableInt32(reader, "opponent_victories"),
            GetNullableString(reader, "combat_kind"),
            GetNullableString(reader, "result"),
            GetNullableString(reader, "winner_combatant_id"),
            GetNullableString(reader, "loser_combatant_id"),
            ReadGhostSnapshotCounts(reader),
            isFinalBattle: GetNullableInt32(reader, "is_final_battle") == 1,
            replay
        );
    }

    private static HistoryBattleSnapshotCounts ReadGhostSnapshotCounts(SqliteDataReader reader)
    {
        var playerHand = GetNullableInt32(reader, "player_hand_item_count");
        var playerSkills = GetNullableInt32(reader, "player_skill_count");
        var opponentHand = GetNullableInt32(reader, "opponent_hand_item_count");
        var opponentSkills = GetNullableInt32(reader, "opponent_skill_count");
        if (
            !playerHand.HasValue
            || !playerSkills.HasValue
            || !opponentHand.HasValue
            || !opponentSkills.HasValue
        )
            return HistoryBattleSnapshotCounts.Unknown;

        return new HistoryBattleSnapshotCounts(
            playerHand.Value,
            playerSkills.Value,
            opponentHand.Value,
            opponentSkills.Value
        );
    }

    public static string? GetNullableString(SqliteDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    public static string? SafeGetNullableString(SqliteDataReader reader, string columnName)
    {
        try
        {
            return GetNullableString(reader, columnName);
        }
        catch
        {
            return null;
        }
    }

    public static int? GetNullableInt32(SqliteDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    public static DateTimeOffset? GetNullableDateTimeOffset(
        SqliteDataReader reader,
        string columnName
    )
    {
        var ordinal = reader.GetOrdinal(columnName);
        return reader.IsDBNull(ordinal)
            ? null
            : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(ordinal));
    }
}
