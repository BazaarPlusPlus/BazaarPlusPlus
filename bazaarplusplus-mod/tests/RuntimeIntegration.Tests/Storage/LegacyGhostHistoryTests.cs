using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Storage.RunLog;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class LegacyGhostHistoryTests : IDisposable
{
    private const string Sdk = "9223372036854775807";
    private const string Legacy = "12345678-abcd-4abc-8ABC-123456789012";
    private readonly string _path = Path.Combine(
        Path.GetTempPath(),
        $"ghost-{Guid.NewGuid():N}.db"
    );
    private readonly HistoryPanelRepository _history;

    public LegacyGhostHistoryTests()
    {
        using var db = new SqliteConnection($"Data Source={_path}");
        db.Open();
        RunLogSchema.EnsureInitialized(db);
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO battles (battle_id,source,remote_battle_id,uploader_account_id,local_player_account_id,recorded_at_ms,combat_kind,ghost_replay_state,day,result,deleted_at_ms,bundle_id)
            SELECT id,'GHOST',id,'uploader',owner,time,'PVPCombat',state,day,result,deleted,'bundle' FROM (
                SELECT 'a' id, $sdk owner, 1 time, 'remote_available' state, 9 day, 'win' result, NULL deleted
                UNION ALL SELECT 'b',$legacy,2,'local_ready',10,'loss',NULL
                UNION ALL SELECT 'c',$sdk,2,'local_ready',10,'win',NULL
                UNION ALL SELECT 'd','abcdef01-2345-6789-abcd-ef0123456789',3,'local_ready',9,'win',NULL
                UNION ALL SELECT 'e',$legacy,4,'remote_available',10,'win',NULL
                UNION ALL SELECT 'f',$legacy,5,'expired',10,'win',NULL
                UNION ALL SELECT 'g',$legacy,6,'unavailable_payload',10,'win',NULL
                UNION ALL SELECT 'h',$legacy,7,NULL,10,'win',NULL
                UNION ALL SELECT 'i','12345',8,'local_ready',10,'win',NULL
                UNION ALL SELECT 'j','z2345678-abcd-4abc-8abc-123456789012',9,'local_ready',10,'win',NULL
                UNION ALL SELECT 'k','12345678-abcd-4abc-8abc-12345678901-',10,'local_ready',10,'win',NULL
                UNION ALL SELECT 'l',$legacy,11,'local_ready',10,'win',1
                UNION ALL SELECT 'm','12345',12,'local_ready',10,'win',1
            );
            """;
        command.Parameters.AddWithValue("$sdk", Sdk);
        command.Parameters.AddWithValue("$legacy", Legacy);
        command.ExecuteNonQuery();
        _history = new(_path);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    [Theory]
    [InlineData(null, false, "dcba")]
    [InlineData(null, true, "cb")]
    [InlineData(1, false, "dca")]
    [InlineData(1, true, "c")]
    [InlineData(-1, false, "b")]
    [InlineData(-1, true, "b")]
    public void NumericAccountIncludesOnlyDownloadedLegacyGhosts(int? outcome, bool day, string ids)
    {
        var page = _history.ListGhostBattles(Sdk, outcome, day, new());
        Assert.Equal(ids, string.Concat(page.Rows.Select(row => row.BattleId)));
        Assert.Equal(ids.Length, page.TotalCount);

        using var db = new SqliteConnection($"Data Source={_path}");
        db.Open();
        var query = HistoryPageQuery.Ghosts(Sdk, outcome, day);
        var index =
            "idx_battles_history_ghost" + (day ? "_day" : "") + (outcome != null ? "_outcome" : "");
        foreach (
            var sql in new[]
            {
                query.RowsSql("*", false, true, false),
                query.CountSql,
                query.CountNewerSql,
            }
        )
        {
            using var command = db.CreateCommand();
            query.Bind(command);
            command.CommandText = "EXPLAIN QUERY PLAN " + sql;
            command.Parameters.AddWithValue("$time", 2);
            command.Parameters.AddWithValue("$id", "c");
            command.Parameters.AddWithValue("$limit", 2);
            using var reader = command.ExecuteReader();
            var plan = new List<string>();
            while (reader.Read())
                plan.Add(reader.GetString(3));
            Assert.Contains(plan, line => line.Contains($"SEARCH battles USING INDEX {index} ("));
            Assert.Contains(plan, line => line.Contains("idx_battles_history_legacy_ghost"));
            Assert.DoesNotContain(plan, line => line.Contains("TEMP B-TREE"));
        }
    }

    [Fact]
    public void SeeksAcrossOwnersWithTiedTimesAndRestoresOnlyEligibleGhosts()
    {
        var first = _history.ListGhostBattles(Sdk, null, false, new(Limit: 2));
        var second = _history.ListGhostBattles(Sdk, null, false, new(first.Last, Limit: 2));
        Assert.Equal(3, second.FirstPosition);
        Assert.Equal(4, second.TotalCount);
        Assert.Equal("ba", string.Concat(second.Rows.Select(row => row.BattleId)));
        var back = _history.ListGhostBattles(
            Sdk,
            null,
            false,
            new(second.First, Newer: true, Limit: 2)
        );
        Assert.Equal(1, back.FirstPosition);
        Assert.Equal("dc", string.Concat(back.Rows.Select(row => row.BattleId)));
        var anchored = _history.ListGhostBattles(Sdk, null, false, new(AnchorId: "b"));
        Assert.Equal(3, anchored.FirstPosition);
        Assert.Equal("l", Assert.Single(_history.ListHiddenGhosts(Sdk, null).Rows).Cursor.Id);
    }

    [Theory]
    [InlineData(Legacy, "hgfeb")]
    [InlineData("0", "")]
    [InlineData("01", "")]
    [InlineData("-1", "")]
    [InlineData("9223372036854775808", "")]
    [InlineData("account", "")]
    public void NonSdkAccountsSeeOnlyTheirOwnRows(string account, string ids)
    {
        var page = _history.ListGhostBattles(account, null, false, new());
        Assert.Equal(ids, string.Concat(page.Rows.Select(row => row.BattleId)));
        Assert.Equal(ids.Length, page.TotalCount);
    }
}
