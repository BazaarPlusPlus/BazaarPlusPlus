using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Storage.RunLog;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static BazaarPlusPlus.Game.HistoryPanel.Storage.HistoryPanelRowMapper;

namespace BazaarPlusPlus.Game.HistoryPanel.Storage;

public interface IFullRunReplayStore
{
    FullRunReplayRecord? LoadFullRunReplay(string runId);
}

public sealed partial class HistoryPanelRepository : IFullRunReplayStore
{
    // Without the hint SQLite picks idx_battles_source_recorded and reads every local battle.
    internal const string FullRunReplayBattlesSql = """
        SELECT battle_id, day, hour, opponent_name, opponent_hero, result, local_payload_state
        FROM battles INDEXED BY idx_battles_history_local WHERE run_id = $run AND source = 'LOCAL'
        ORDER BY day IS NULL, day, hour IS NULL, hour, recorded_at_ms;
        """;

    public FullRunReplayRecord? LoadFullRunReplay(string runId)
    {
        if (!DatabaseExists || string.IsNullOrWhiteSpace(runId))
            return null;
        try
        {
            return ReadFullRunReplay(runId);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        {
            // Incomplete history imports may lack a table or column required for replay.
            return null;
        }
    }

    private FullRunReplayRecord? ReadFullRunReplay(string runId)
    {
        using var connection = OpenConnection(ensureSchema: true);
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 5;
        command.Parameters.AddWithValue("$run", runId);
        command.CommandText = $"""
            SELECT hero, game_mode, final_day, victories, losses, status FROM runs WHERE run_id = $run;
            SELECT seq, ts_at_ms, kind, payload_json FROM run_events
            WHERE run_id = $run AND kind IN ('{RunMessageStreamKinds.Command}',
                '{RunMessageStreamKinds.Message}', 'pve_combat_recorded')
            ORDER BY seq;
            {FullRunReplayBattlesSql}
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        var events = new List<FullRunStreamEventRecord>();
        var battles = new List<FullRunPvpBattleRecord>();
        var record = new FullRunReplayRecord(
            runId,
            reader.GetString(0),
            reader.GetString(1),
            GetNullableInt32(reader, "final_day"),
            GetNullableInt32(reader, "victories"),
            GetNullableInt32(reader, "losses"),
            reader.GetString(5),
            events,
            battles
        );
        reader.NextResult();
        while (reader.Read())
            if (ReadStreamEvent(reader) is { } entry)
                events.Add(entry);
        reader.NextResult();
        while (reader.Read())
            battles.Add(
                new(
                    reader.GetString(0),
                    GetNullableInt32(reader, "day"),
                    GetNullableInt32(reader, "hour"),
                    GetNullableString(reader, "opponent_name"),
                    GetNullableString(reader, "opponent_hero"),
                    GetNullableString(reader, "result"),
                    GetNullableString(reader, "local_payload_state")
                )
            );
        return record;
    }

    private static FullRunStreamEventRecord? ReadStreamEvent(SqliteDataReader reader)
    {
        var seq = reader.GetInt64(0);
        var kind = reader.GetString(2);
        var json = reader.GetString(3);
        try
        {
            var body = JObject.Parse(json);
            byte[]? bytes = null;
            if (kind == RunMessageStreamKinds.Message)
            {
                if (
                    body["message"] is not JValue { Value: string encoded }
                    || string.IsNullOrWhiteSpace(encoded)
                )
                    return null;
                bytes = Convert.FromBase64String(encoded);
            }
            // The writer replaces transient command numbers with durable event sequences.
            return new(
                seq,
                reader.GetInt64(1),
                kind,
                body["command"]?.Value<string>(),
                kind == RunMessageStreamKinds.Command
                    ? body.Value<long?>("command_number") ?? seq
                    : null,
                (body["command_args"] as JObject)?.ToString(Formatting.None),
                bytes,
                body.Value<long?>("responds_to_seq") ?? body.Value<long?>("responds_to_command"),
                // Only the PvE summary is read again. A message row would hold its bytes twice,
                // the second time as Base64 text, for the whole replay.
                kind == "pve_combat_recorded"
                    ? new JObject(
                        body.Properties()
                            .Where(p =>
                                p.Name
                                    is "day"
                                        or "hour"
                                        or "winner"
                                        or "frame_count"
                                        or "encounter_id"
                                && p.Value is JValue
                            )
                    ).ToString(Formatting.None)
                    : "{}"
            );
        }
        catch (Exception ex)
            when (ex
                    is JsonException
                        or FormatException
                        or InvalidCastException
                        or OverflowException
            )
        {
            // A corrupt frame should not hide the remaining history.
            return null;
        }
    }
}
