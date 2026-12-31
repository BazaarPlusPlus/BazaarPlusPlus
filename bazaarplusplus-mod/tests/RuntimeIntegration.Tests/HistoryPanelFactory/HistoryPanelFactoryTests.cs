#nullable enable
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.Storage.RunLog;
using BazaarPlusPlus.Tests;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class HistoryPanelFactoryTests
{
    // Copy UnityEngine.CoreModule so Create can resolve CombatReplayRuntime in its signature.

    [Fact]
    public void TestEmptyDbPathDegradesRepositoryAndGhostSync()
    {
        AssertDegradedChain(BuildDataServiceForDbPath(string.Empty), "empty");
    }

    [Fact]
    public void TestWhitespaceDbPathDegradesRepositoryAndGhostSync()
    {
        AssertDegradedChain(BuildDataServiceForDbPath("   "), "whitespace");
    }

    [Fact]
    public void DesktopUsesFinalRunScoreEvenWhenTheRecordedBattleWasALoss()
    {
        var path = Path.GetTempFileName();
        L.Install(() => "en", () => BppChineseLocaleMode.Mainland);
        try
        {
            using var db = new SqliteConnection($"Data Source={path}");
            db.Open();
            RunLogSchema.EnsureInitialized(db);
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT INTO runs (run_id, hero, game_mode, status, started_at_ms, last_seen_at_ms, victories, losses)
                VALUES ('finished', 'Vanessa', 'Ranked', 'completed', 1, 2, 10, 0);
                INSERT INTO battles (battle_id, run_id, source, recorded_at_ms, local_payload_state, combat_kind, result)
                VALUES ('battle', 'finished', 'LOCAL', 1, 'missing', 'PVPCombat', 'loss');
                """;
            command.ExecuteNonQuery();
            var run = BuildDataServiceForDbPath(path).LoadRuns(new(), null).Rows.Single();
            var score = HistoryPanelRows.RunScore(run);
            Assert(
                score?.Format((text, tone) => $"{tone}({text})") == "Won(10W) Lost(0L)",
                "The score must keep a known zero and the two outcome colors."
            );
        }
        finally
        {
            LocalizationTestBootstrap.Install();
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    private static HistoryPanelDataService BuildDataServiceForDbPath(string runLogDatabasePath)
    {
        using var session = ModApiSession.TryCreate(
            "https://api.invalid",
            "0.0.0-test",
            platformKey: null,
            "HistoryPanelFactory.Tests",
            TimeSpan.FromSeconds(1)
        )!;
        return HistoryPanelFactory
            .Create(
                new FakeRunContext(),
                session,
                () => null,
                runLogDatabasePath,
                combatReplayDirectoryPath: string.Empty,
                combatReplayVideoDirectoryPath: string.Empty
            )
            .DataService;
    }

    private static void AssertDegradedChain(HistoryPanelDataService dataService, string pathKind)
    {
        Assert(
            !dataService.IsAvailable,
            $"A {pathKind} db path should leave DataService.IsAvailable false (repository null)."
        );
        Assert(
            !dataService.CanSyncGhostBattles,
            $"A {pathKind} db path should leave DataService.CanSyncGhostBattles false (no ghost sync)."
        );
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            Xunit.Assert.Fail(message);
    }
}

internal sealed class FakeRunContext : IRunContext
{
    public bool IsInGameRun { get; set; }

    public string? CurrentServerRunId { get; set; }

    public RunExitKind LastRunExitKind { get; set; }
}
