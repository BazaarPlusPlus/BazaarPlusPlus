#nullable enable
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Storage.RunLog;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class HistoryRunRowTests : IDisposable
{
    private readonly string root = TestRoot.Create();

    public void Dispose() => TestRoot.Delete(root);

    [Fact]
    public void RunScoresDistinguishMissingTotalsFromZero()
    {
        var path = Path.Combine(root, "scores.sqlite3");
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        RunLogSchema.EnsureInitialized(connection);
        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO runs (run_id, started_at_ms, last_seen_at_ms, status, hero, game_mode, victories, losses, upload_policy)
            VALUES ('imported', 1, 2, 'active', 'Mak', 'Ranked', NULL, NULL, 'history_only'),
                   ('unknown', 1, 2, 'active', 'Mak', 'Ranked', NULL, NULL, 'bundle'),
                   ('partial', 1, 2, 'completed', 'Mak', 'Ranked', 7, NULL, 'bundle'),
                   ('losses', 1, 2, 'completed', 'Mak', 'Ranked', NULL, 2, 'bundle');
            INSERT INTO battles (battle_id, run_id, source, recorded_at_ms, local_payload_state, combat_kind, result, winner_combatant_id)
            VALUES ('a', 'imported', 'LOCAL', 1, 'missing', 'PVPCombat', 'loss', 'Player'),
                   ('b', 'imported', 'LOCAL', 2, 'missing', 'PVPCombat', 'WIN', NULL),
                   ('c', 'unknown', 'LOCAL', 1, 'missing', 'PVPCombat', NULL, NULL),
                   ('d', 'partial', 'LOCAL', 1, 'missing', 'PVPCombat', 'loss', NULL);
            """;
        insert.ExecuteNonQuery();

        var runs = new HistoryPanelRepository(path).ListRuns(new()).Rows.ToDictionary(r => r.RunId);
        string? Score(string id) => HistoryPanelRows.RunScore(runs[id])?.Format((text, _) => text);
        Assert.Equal("2W 0L", Score("imported"));
        Assert.Null(Score("unknown"));
        Assert.Equal("7W", Score("partial"));
        Assert.Equal("2L", Score("losses"));
        Assert.Null(HistoryPanelRows.RunScore(null));
    }

    [Fact]
    public void ReadsRunRows()
    {
        var path = Path.Combine(root, "history-run-rows.sqlite3");
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        RunLogSchema.EnsureInitialized(connection);
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO runs (run_id, started_at_ms, last_seen_at_ms, status, hero, game_mode,
                                  day, hour, player_rank, player_rating, ended_at_ms, final_day,
                                  final_hour, max_health, prestige, level, income, gold,
                                  victories, losses, final_player_rank, final_player_rating,
                                  final_player_rating_delta, upload_policy)
                VALUES ('finished', 1000, 2000, 'completed', 'Vanessa', 'ranked', 5, 4, 'Gold',
                        900, 3000, 9, 6, 120, 8, 7, 11, 13, 10, 3, 'Diamond', 1000, 16, 'bundle'),
                       ('unfinished', 4000, 5000, 'active', 'Mak', 'unranked', 3, 2, 'Silver',
                        700, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
                        NULL, NULL, 'bundle'),
                       ('imported', 7000, 7000, 'active', 'Dooley', 'ranked', NULL, NULL, NULL,
                        NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
                        NULL, NULL, 'history_only');
                """;
            insert.ExecuteNonQuery();
        }

        var runs = new Dictionary<string, HistoryRunRecord>();
        using (var select = connection.CreateCommand())
        {
            select.CommandText = $"SELECT {HistoryRunColumns.Select} FROM runs;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var run = HistoryPanelRowMapper.ReadRun(reader);
                runs[run.RunId] = run;
            }
        }

        var finished = runs["finished"];
        Check(
            finished.FinalDay == 9
                && finished.FinalHour == 6
                && finished.MaxHealth == 120
                && finished.Prestige == 8
                && finished.Level == 7
                && finished.Income == 11
                && finished.Gold == 13
                && finished.PlayerRank == "Diamond"
                && finished.PlayerRating == 1000
                && finished.PlayerRatingDelta == 16
                && finished.Victories == 10
                && finished.Losses == 3
                && finished.EndedAtUtc == DateTimeOffset.FromUnixTimeMilliseconds(3000)
                && finished.LastSeenAtUtc == finished.EndedAtUtc,
            "A finished Run reads its final values and ends where it was last seen."
        );
        Check(
            finished.IsSealProtected
                && !runs["unfinished"].IsSealProtected
                && !runs["imported"].IsSealProtected,
            "Only the completed Ranked Run with its Bundle still owed reads as protected."
        );
        var unfinished = runs["unfinished"];
        Check(
            unfinished.FinalDay == 3
                && unfinished.FinalHour == 2
                && unfinished.PlayerRank == "Silver"
                && unfinished.PlayerRating == 700
                && unfinished.EndedAtUtc == null
                && unfinished.LastSeenAtUtc == DateTimeOffset.FromUnixTimeMilliseconds(5000)
                && unfinished.RawStatus == "active",
            "An unfinished Run falls back to the values it was last seen with and stays active."
        );
        Check(
            runs["imported"].RawStatus == "abandoned",
            "An active Run the mod could not resume reads as abandoned."
        );
        connection.Close();
        SqliteConnection.ClearAllPools();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            Xunit.Assert.Fail(message);
    }
}
