using Architecture.Tests;
using BazaarPlusPlus.Android.Host;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidGameStateTests
{
    [Theory]
    [InlineData("Production", false)]
    [InlineData("Staging", true)]
    [InlineData("Ptr", true)]
    [InlineData("Unknown", null)]
    [InlineData(null, null)]
    public void Sdk_environment_isolates_preview_runs(string? environment, bool? expected) =>
        Assert.Equal(expected, AndroidHostRuntime.IsPreviewEnvironment(environment));

    [Fact]
    public void Sdk_probe_precedes_legacy_server_option()
    {
        using var host = OpenHost();
        var strings = Body(host, "AndroidHostRuntime", "LogBuildChannelProbe")
            .Select(i => i.Operand)
            .OfType<string>();
        Assert.Equal(
            ["GetSdkEnvironment", "sdk_environment", "ServerOption"],
            strings.Where(s => s is "GetSdkEnvironment" or "sdk_environment" or "ServerOption")
        );
    }

    [Fact]
    public void Snapshot_reads_nullable_overall_ranking()
    {
        using var host = OpenHost();
        var probe = Calls(host, "AndroidRunSnapshotProbe", "TryGetLeaderboardPosition");
        Assert.Contains("TryGetPlayerLeaderboardPosition", probe);
        var cache = Calls(host, "AndroidClientCache", "TryGetPlayerLeaderboardPosition");
        Assert.Contains("get_RatingRanking", cache);
        Assert.Contains("Unboxed", cache);
        Assert.Contains(
            host.GetTypes().SelectMany(t => t.Methods),
            m =>
                m.Name.Contains("<TryGetPlayerLeaderboardPosition>")
                && m.Body.Instructions.Any(i =>
                    i.Operand is MethodReference { Name: "get_Position" }
                )
        );
    }

    [Fact]
    public void Replay_applies_spawn_identity_and_unregisters_before_synthetic_identity_and_on_exit()
    {
        using var host = OpenHost();
        var calls = Calls(host, "AndroidReplayOpponent", "EnsureOpponentIdentity");
        Assert.Equal(
            ["ApplySimPvpOpponent", "UnregisterOpponentCollectibles", "set_SimPvpOpponent"],
            calls.Where(n =>
                n
                    is "ApplySimPvpOpponent"
                        or "UnregisterOpponentCollectibles"
                        or "set_SimPvpOpponent"
            )
        );
        var cleanup = Calls(host, "AndroidReplayOpponent", "Cleanup");
        Assert.Contains("set_SimPvpOpponent", cleanup);
        Assert.Contains("UnregisterOpponentCollectibles", cleanup);
    }

    [Fact]
    public void Hero_override_is_mode_gated_and_cleared_before_menu_restoration()
    {
        using var host = OpenHost();
        var prefix = Calls(host, "AndroidReplaySelectedHeroPatch", "Prefix");
        Assert.Contains("get_Mode", prefix);
        Assert.Contains("get_ReplayPlayerHeroOverride", prefix);
        Assert.Contains(
            "set_ReplayPlayerHeroOverride",
            Calls(host, "AndroidReplayOpponent", "ApplySelectedHeroOverride")
        );
        var restore = Calls(host, "AndroidReplayOpponent", "RestoreSelectedHeroOverride");
        Assert.Equal(
            "set_ReplayPlayerHeroOverride",
            restore.First(n => n is "set_ReplayPlayerHeroOverride" or "SetHero")
        );
    }

    [Fact]
    public void Menu_restore_compares_current_hero_with_captured_override_before_writing()
    {
        using var host = OpenHost();
        var body = Body(host, "AndroidReplayOpponent", "RestoreSelectedHeroOverride").ToArray();
        var calls = body.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name);
        Assert.Equal(
            ["get_ReplayPlayerHeroOverride", "set_ReplayPlayerHeroOverride", "get_Hero", "SetHero"],
            calls.Where(n =>
                n
                    is "get_ReplayPlayerHeroOverride"
                        or "set_ReplayPlayerHeroOverride"
                        or "get_Hero"
                        or "SetHero"
            )
        );
        var read = body.Single(i => i.Operand is MethodReference { Name: "get_Hero" });
        var write = body.Single(i => i.Operand is MethodReference { Name: "SetHero" });
        Assert.Contains(
            body,
            i =>
                i.Offset > read.Offset
                && i.Offset < write.Offset
                && i.OpCode.FlowControl == FlowControl.Cond_Branch
                && i.Operand is Instruction target
                && target.Offset > write.Offset
        );
    }

    [Theory]
    [InlineData("ReadEndOfRunRankData")]
    [InlineData("ResolveMainMenuHero")]
    public void Common_run_hero_branches_to_selection(string method)
    {
        using var host = OpenHost();
        var body = Body(host, "AndroidRankDisplay", method);
        var hero = body.Single(i => i.Operand is MethodReference { Name: "get_Hero" });
        var selected = body.Single(i => i.Operand is MethodReference { Name: "get_SelectedHero" });
        Assert.Contains(
            body,
            i =>
                i.Offset > hero.Offset
                && i.Offset < selected.Offset
                && i.OpCode.FlowControl == FlowControl.Cond_Branch
        );
    }

    private static ModuleDefinition OpenHost() =>
        ModuleDefinition.ReadModule(CompiledArtifacts.Metadata("BppAndroidHostAssembly"));

    private static IEnumerable<Instruction> Body(
        ModuleDefinition host,
        string type,
        string method
    ) =>
        host
            .Types.Single(t => t.Name == type)
            .Methods.Single(m => m.Name == method)
            .Body.Instructions;

    private static string[] Calls(ModuleDefinition host, string type, string method) =>
        Body(host, type, method)
            .Select(i => i.Operand)
            .OfType<MethodReference>()
            .Select(m => m.Name)
            .ToArray();
}
