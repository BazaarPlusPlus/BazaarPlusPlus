#nullable enable
using BazaarPlusPlus.Storage.RunLog;
using BazaarPlusPlus.TestSupport;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class RunLogSchemaInitializationTests
{
    [Fact]
    public async Task CreatesFreshCurrentVersionAndSupportsConcurrentInitialization()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"bpp-schema-fresh-{Guid.NewGuid():N}.db"
        );
        try
        {
            await Task.WhenAll(
                Enumerable
                    .Range(0, 8)
                    .Select(_ =>
                        Task.Run(() =>
                        {
                            using var connection = new SqliteConnection(
                                $"Data Source={databasePath}"
                            );
                            connection.Open();
                            RunLogSchema.EnsureInitialized(connection);
                        })
                    )
                    .ToArray()
            );

            using var verify = new SqliteConnection($"Data Source={databasePath}");
            verify.Open();
            Equal(1L, Scalar(verify, "PRAGMA user_version;"), "fresh V7 schema version");
            Equal(
                2L,
                Scalar(
                    verify,
                    "SELECT cid FROM pragma_table_info('runs') WHERE name='player_peak_rating';"
                )
                    - Scalar(
                        verify,
                        "SELECT cid FROM pragma_table_info('runs') WHERE name='player_rank';"
                    ),
                "player_peak_rating immediately follows player_rating"
            );
            Equal(
                1L,
                Scalar(
                    verify,
                    "SELECT cid FROM pragma_table_info('runs') WHERE name='final_player_peak_rating';"
                )
                    - Scalar(
                        verify,
                        "SELECT cid FROM pragma_table_info('runs') WHERE name='final_player_rating';"
                    ),
                "final_player_peak_rating immediately follows final_player_rating"
            );
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    [Fact]
    public void RejectsV6V1DatabaseWithoutMutation()
    {
        WithTempDatabase(databasePath =>
        {
            using (var seed = new SqliteConnection($"Data Source={databasePath}"))
            {
                seed.Open();
                Execute(seed, BuildLegacyV6SchemaSql(includePeakRatings: false, userVersion: 1));
                Execute(
                    seed,
                    """
                    INSERT INTO runs(
                        run_id, started_at_ms, last_seen_at_ms, status, hero, game_mode,
                        player_rating, bundle_screenshot_requested
                    ) VALUES ('v6-v1-run', 1711, 1823, 'completed', 'Vanessa', 'Ranked', 937, 1);
                    INSERT INTO bundle_seal_jobs(
                        run_id, state, screenshot_requested, screenshot_state, input_deadline_at_ms
                    ) VALUES ('v6-v1-run', 'waiting', 1, 'waiting', 1949);
                    INSERT INTO bundle_outbox(
                        bundle_id, run_id, file_name, content_sha256_hex, content_digest,
                        total_bytes, has_screenshot, sealed_at_ms, status
                    ) VALUES ('v6-v1-bundle', 'v6-v1-run', 'v6-v1.bundle', 'aa', 'sha-256=:aa:', 512, 1, 2053, 'pending');
                    """
                );
            }
            SqliteConnection.ClearAllPools();
            var beforeBytes = TestInputs.ScratchBytes(databasePath);

            using (var connection = new SqliteConnection($"Data Source={databasePath}"))
            {
                connection.Open();
                Throws<InvalidOperationException>(
                    () => RunLogSchema.EnsureInitialized(connection),
                    "V6 v1 database"
                );
                Equal(1L, Scalar(connection, "PRAGMA user_version;"), "V6 v1 version retained");
                Equal(
                    0L,
                    Scalar(
                        connection,
                        "SELECT COUNT(*) FROM pragma_table_info('runs') WHERE name LIKE '%peak_rating';"
                    ),
                    "no peak columns added"
                );
                Equal(
                    1L,
                    Scalar(
                        connection,
                        "SELECT bundle_screenshot_requested FROM runs WHERE run_id='v6-v1-run';"
                    ),
                    "V6 v1 bundle_screenshot_requested preserved"
                );
                Equal(
                    937L,
                    Scalar(connection, "SELECT player_rating FROM runs WHERE run_id='v6-v1-run';"),
                    "V6 v1 player_rating preserved"
                );
                Equal(
                    1L,
                    Scalar(
                        connection,
                        "SELECT has_screenshot FROM bundle_outbox WHERE bundle_id='v6-v1-bundle';"
                    ),
                    "V6 v1 has_screenshot preserved"
                );
            }
            SqliteConnection.ClearAllPools();
            Equal(
                true,
                beforeBytes.SequenceEqual(TestInputs.ScratchBytes(databasePath)),
                "V6 v1 database bytes untouched"
            );
        });
    }

    [Fact]
    public void RejectsV6V2DatabaseWithoutMutation()
    {
        WithTempDatabase(databasePath =>
        {
            using (var seed = new SqliteConnection($"Data Source={databasePath}"))
            {
                seed.Open();
                Execute(seed, BuildLegacyV6SchemaSql(includePeakRatings: true, userVersion: 2));
                Execute(
                    seed,
                    """
                    INSERT INTO runs(
                        run_id, started_at_ms, last_seen_at_ms, status, hero, game_mode,
                        player_rating, player_peak_rating, final_player_rating,
                        final_player_peak_rating, bundle_screenshot_requested
                    ) VALUES ('v6-v2-run', 2413, 2597, 'completed', 'Mak', 'Ranked', 1142, 1289, 1173, 1317, 1);
                    """
                );
            }
            SqliteConnection.ClearAllPools();
            var beforeBytes = TestInputs.ScratchBytes(databasePath);

            using (var connection = new SqliteConnection($"Data Source={databasePath}"))
            {
                connection.Open();
                Throws<InvalidOperationException>(
                    () => RunLogSchema.EnsureInitialized(connection),
                    "V6 v2 database"
                );
                Equal(2L, Scalar(connection, "PRAGMA user_version;"), "V6 v2 version retained");
                Equal(
                    1289L,
                    Scalar(
                        connection,
                        "SELECT player_peak_rating FROM runs WHERE run_id='v6-v2-run';"
                    ),
                    "V6 v2 player_peak_rating preserved"
                );
                Equal(
                    1317L,
                    Scalar(
                        connection,
                        "SELECT final_player_peak_rating FROM runs WHERE run_id='v6-v2-run';"
                    ),
                    "V6 v2 final_player_peak_rating preserved"
                );
            }
            SqliteConnection.ClearAllPools();
            Equal(
                true,
                beforeBytes.SequenceEqual(TestInputs.ScratchBytes(databasePath)),
                "V6 v2 database bytes untouched"
            );
        });
    }

    [Fact]
    public void RejectsUnknownFutureVersionWithoutMutation()
    {
        WithTempDatabase(databasePath =>
        {
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            Execute(connection, "PRAGMA user_version=99; CREATE TABLE sentinel(value TEXT);");

            Throws<InvalidOperationException>(
                () => RunLogSchema.EnsureInitialized(connection),
                "unknown future version"
            );
            Equal(99L, Scalar(connection, "PRAGMA user_version;"), "future version retained");
            Equal(
                0L,
                Scalar(
                    connection,
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='runs';"
                ),
                "future schema is not mutated"
            );
        });
    }

    [Fact]
    public void RejectsAV5DatabaseWithoutMutation()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, "PRAGMA user_version=3; CREATE TABLE runs(run_id TEXT PRIMARY KEY);");

        Throws<InvalidOperationException>(
            () => RunLogSchema.EnsureInitialized(connection),
            "V5 version 3"
        );
        Equal(3L, Scalar(connection, "PRAGMA user_version;"), "V5 version retained");
        Equal(
            0L,
            Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name='battles';"),
            "V5 schema is not mutated"
        );
    }

    [Fact]
    public void RejectsUnversionedNonEmptyDatabaseWithoutMutation()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(
            connection,
            "PRAGMA user_version=0; CREATE TABLE sentinel(id INTEGER PRIMARY KEY); INSERT INTO sentinel VALUES (73);"
        );

        Throws<InvalidOperationException>(
            () => RunLogSchema.EnsureInitialized(connection),
            "unversioned non-empty database"
        );
        Equal(0L, Scalar(connection, "PRAGMA user_version;"), "user_version 0 retained");
        Equal(
            0L,
            Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name='runs';"),
            "unversioned database is not mutated"
        );
        Equal(73L, Scalar(connection, "SELECT id FROM sentinel;"), "sentinel row preserved");
    }

    private static string BuildLegacyV6SchemaSql(bool includePeakRatings, int userVersion)
    {
        var peakColumns = includePeakRatings
            ? """
                    ,
                    player_peak_rating INTEGER NULL,
                    final_player_peak_rating INTEGER NULL
                """
            : string.Empty;
        var v7 = TestInputs.Fixture("src/BazaarPlusPlus.Storage/history-database-v7.schema.sql");
        // Keep the unchanged V7 tables (battles, battle_snapshots, combat_replay_videos,
        // favorite_battles, run_events, run_screenshots) and replace runs, bundle_seal_jobs,
        // and bundle_outbox with the exact V6 v1 / V6 v2 table definitions.
        using var scratch = new SqliteConnection("Data Source=:memory:");
        scratch.Open();
        Execute(scratch, v7);
        Execute(
            scratch,
            $"""
            DROP TABLE bundle_seal_jobs;
            DROP TABLE bundle_outbox;
            DROP TABLE run_events;
            DROP TABLE battle_snapshots;
            DROP TABLE battles;
            DROP TABLE runs;

            CREATE TABLE runs (
                run_id TEXT PRIMARY KEY,
                started_at_ms INTEGER NOT NULL,
                last_seen_at_ms INTEGER NOT NULL,
                status TEXT NOT NULL,
                hero TEXT NOT NULL,
                game_mode TEXT NOT NULL,
                player_rank TEXT NULL,
                player_rating INTEGER NULL,
                day INTEGER NULL,
                hour INTEGER NULL,
                max_health INTEGER NULL,
                prestige INTEGER NULL,
                level INTEGER NULL,
                income INTEGER NULL,
                gold INTEGER NULL,
                last_seq INTEGER NOT NULL DEFAULT 0,
                ended_at_ms INTEGER NULL,
                final_day INTEGER NULL,
                final_hour INTEGER NULL,
                victories INTEGER NULL,
                losses INTEGER NULL,
                final_player_rank TEXT NULL,
                final_player_rating INTEGER NULL,
                final_player_rating_delta INTEGER NULL,
                reason TEXT NULL,
                build_channel TEXT NULL,
                player_account_id TEXT NULL,
                bundle_screenshot_requested INTEGER NOT NULL DEFAULT 0,
                mod_version TEXT NULL,
                upload_policy TEXT NOT NULL DEFAULT 'bundle'{peakColumns},
                CHECK (status IN ('active', 'completed', 'abandoned')),
                CHECK (upload_policy IN ('bundle', 'history_only'))
            );

            CREATE TABLE bundle_seal_jobs (
                run_id TEXT PRIMARY KEY,
                state TEXT NOT NULL DEFAULT 'waiting',
                player_account_id TEXT NULL,
                screenshot_requested INTEGER NOT NULL,
                screenshot_state TEXT NOT NULL DEFAULT 'waiting',
                input_deadline_at_ms INTEGER NOT NULL,
                bundle_id TEXT NULL UNIQUE,
                created_at_ms INTEGER NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                last_attempt_at_ms INTEGER NULL,
                last_error_code TEXT NULL,
                last_error_detail TEXT NULL,
                FOREIGN KEY (run_id) REFERENCES runs(run_id) ON DELETE CASCADE,
                CHECK (state IN ('waiting', 'sealing', 'terminal_failure')),
                CHECK (screenshot_state IN ('not_requested', 'waiting', 'available', 'unavailable', 'timed_out'))
            );

            CREATE TABLE bundle_outbox (
                bundle_id TEXT PRIMARY KEY,
                run_id TEXT NOT NULL,
                file_name TEXT NOT NULL UNIQUE,
                content_sha256_hex TEXT NOT NULL,
                content_digest TEXT NOT NULL,
                total_bytes INTEGER NOT NULL,
                has_screenshot INTEGER NOT NULL,
                sealed_at_ms INTEGER NOT NULL,
                status TEXT NOT NULL DEFAULT 'pending',
                attempts INTEGER NOT NULL DEFAULT 0,
                last_attempt_at_ms INTEGER NULL,
                next_attempt_at_ms INTEGER NULL,
                failed_at_ms INTEGER NULL,
                last_error_code TEXT NULL,
                last_error_detail TEXT NULL,
                server_request_id TEXT NULL,
                server_outcome TEXT NULL,
                uploaded_at_ms INTEGER NULL,
                CHECK (status IN ('pending', 'uploaded', 'permanent_failure'))
            );
            """
        );
        // Re-apply unchanged tables from V7 via IF NOT EXISTS, then set user_version.
        using var cmd = scratch.CreateCommand();
        cmd.CommandText =
            "SELECT sql FROM sqlite_master WHERE type='table' AND sql IS NOT NULL AND name NOT LIKE 'sqlite_%';";
        var ddl = new System.Text.StringBuilder();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                ddl.AppendLine(reader.GetString(0) + ";");
        }
        // Add back run_events, battles, battle_snapshots from v7 without overwriting runs/jobs/outbox.
        foreach (var table in new[] { "run_events", "battles", "battle_snapshots" })
        {
            using var v7Scratch = new SqliteConnection("Data Source=:memory:");
            v7Scratch.Open();
            Execute(v7Scratch, v7);
            using var tableCmd = v7Scratch.CreateCommand();
            tableCmd.CommandText =
                "SELECT sql FROM sqlite_master WHERE type='table' AND name=$name;";
            tableCmd.Parameters.AddWithValue("$name", table);
            ddl.AppendLine((string)tableCmd.ExecuteScalar()! + ";");
        }
        ddl.AppendLine($"PRAGMA user_version={userVersion};");
        return ddl.ToString();
    }

    private static void WithTempDatabase(Action<string> body)
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"bpp-schema-init-{Guid.NewGuid():N}.db"
        );
        try
        {
            body(databasePath);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            Xunit.Assert.Fail($"Expected {label} to be '{expected}', got '{actual}'.");
    }

    private static void Throws<T>(Action action, string label)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        Xunit.Assert.Fail($"Expected {label} to throw {typeof(T).Name}.");
    }
}
