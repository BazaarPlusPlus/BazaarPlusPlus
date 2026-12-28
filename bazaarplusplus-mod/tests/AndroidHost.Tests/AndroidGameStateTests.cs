using Architecture.Tests;
using BazaarPlusPlus.Android.FullRunReplay;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.FullRunReplay;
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

    [Theory]
    [InlineData(FullRunReplayPhase.Idle, false)]
    [InlineData(FullRunReplayPhase.Starting, false)]
    [InlineData(FullRunReplayPhase.Ready, true)]
    [InlineData(FullRunReplayPhase.Stepping, false)]
    [InlineData(FullRunReplayPhase.PlayingPvp, true)]
    [InlineData(FullRunReplayPhase.PlayingPve, true)]
    [InlineData(FullRunReplayPhase.Exiting, false)]
    [InlineData(FullRunReplayPhase.Faulted, true)]
    public void Scene_loss_exits_active_full_run_playback(
        FullRunReplayPhase phase,
        bool expected
    ) => Assert.Equal(expected, AndroidFullRunReplayRuntime.ShouldExitOnSceneLoss(phase));

    [Fact]
    public void Replay_applies_spawn_identity_and_unregisters_before_synthetic_identity()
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
    }

    [Fact]
    public void Only_an_owned_opponent_is_cleared_and_ownership_is_consumed_before_cleanup()
    {
        using var host = OpenHost();
        var setup = Body(host, "AndroidReplayOpponent", "EnsureOpponentIdentity");
        var claim = setup.Single(i =>
            i.OpCode == OpCodes.Stfld
            && i.Operand is FieldReference { Name: "_ownsOpponentIdentity" }
        );
        var spawn = setup.Single(i => i.Operand is MethodReference { Name: "get_PvpOpponent" });
        var participants = setup.First(i =>
            i.Operand is MethodReference { Name: "get_Participants" }
        );
        // A spawn opponent bypasses missing participants and still claims ownership.
        Assert.Contains(
            setup,
            i =>
                i.Offset > spawn.Offset
                && i.Offset < participants.Offset
                && i.OpCode.Code is Code.Brtrue or Code.Brtrue_S
                && i.Operand is Instruction target
                && target.Offset > participants.Offset
                && target.Offset <= claim.Offset
        );
        Assert.Equal(OpCodes.Ldc_I4_1, claim.Previous.OpCode);
        Assert.True(
            claim.Offset
                < setup
                    .Single(i => i.Operand is MethodReference { Name: "ApplySimPvpOpponent" })
                    .Offset
        );

        var cleanup = Body(host, "AndroidReplayOpponent", "Cleanup");
        var read = cleanup.Single(i =>
            i.OpCode == OpCodes.Ldfld
            && i.Operand is FieldReference { Name: "_ownsOpponentIdentity" }
        );
        var reset = cleanup.Single(i => i.OpCode == OpCodes.Stfld && i.Operand == read.Operand);
        var clear = cleanup.Single(i =>
            i.Operand is MethodReference { Name: "set_SimPvpOpponent" }
        );
        var unregister = cleanup.Single(i =>
            i.Operand is MethodReference { Name: "UnregisterOpponentCollectibles" }
        );
        var portrait = cleanup.First(i =>
            i.OpCode == OpCodes.Ldfld && i.Operand is FieldReference { Name: "_portrait" }
        );
        Assert.Equal(OpCodes.Ldc_I4_0, reset.Previous.OpCode);
        Assert.True(reset.Offset < clear.Offset && clear.Offset < unregister.Offset);
        Assert.Contains(
            cleanup,
            i =>
                i.Offset > read.Offset
                && i.Offset < reset.Offset
                && i.OpCode.Code is Code.Brfalse or Code.Brfalse_S
                && i.Operand is Instruction target
                && target.Offset > unregister.Offset
                && target.Offset <= portrait.Offset
        );
    }

    [Fact]
    public void Hero_override_is_mode_gated_and_cleared_before_menu_restoration()
    {
        using var host = OpenHost();
        var prefix = Calls(host, "AndroidReplaySelectedHeroPatch", "Prefix");
        Assert.Contains("get_Mode", prefix);
        Assert.Contains(
            Body(host, "AndroidReplaySelectedHeroPatch", "Prefix"),
            i =>
                i.Operand
                    is MethodReference
                    {
                        Name: "get_Current",
                        DeclaringType.Name: "AndroidReplayPlayerHeroOverride"
                    }
        );
        var apply = Body(host, "AndroidReplayPlayerHeroOverride", "Apply");
        Assert.Contains(
            apply,
            i => i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference { Name: "_active" }
        );
        var restore = Body(host, "AndroidReplayPlayerHeroOverride", "Restore");
        var clear = restore.Single(i =>
            i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference { Name: "_active" }
        );
        var owner = restore.Single(i => i.OpCode == OpCodes.Ldsfld && i.Operand == clear.Operand);
        Assert.Contains(
            restore,
            i =>
                i.Offset > owner.Offset
                && i.Offset < clear.Offset
                && i.OpCode.FlowControl == FlowControl.Cond_Branch
        );
        Assert.Equal(OpCodes.Ldnull, clear.Previous.OpCode);
        Assert.True(
            clear.Offset
                < restore.Single(i => i.Operand is MethodReference { Name: "SetHero" }).Offset
        );
    }

    [Fact]
    public void Menu_restore_compares_current_hero_with_captured_override_before_writing()
    {
        using var host = OpenHost();
        var body = Body(host, "AndroidReplayPlayerHeroOverride", "Restore").ToArray();
        var calls = body.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name);
        Assert.Equal(
            ["get_ReplayHero", "set_ReplayHero", "get_Hero", "SetHero"],
            calls.Where(n => n is "get_ReplayHero" or "set_ReplayHero" or "get_Hero" or "SetHero")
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
