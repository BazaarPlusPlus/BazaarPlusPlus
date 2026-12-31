using Architecture.Tests;
using BazaarPlusPlus.Android.FullRunReplay;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.LegendaryPosition;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidGameStateTests
{
    [Fact]
    public void PriceChangesAreSilentOnlyInsideManagedReplay()
    {
        var mode = typeof(AndroidPatchHost).GetProperty(nameof(AndroidPatchHost.Mode))!;
        var previous = AndroidPatchHost.Mode;
        try
        {
            mode.SetValue(null, AndroidPatchMode.Enabled);
            Assert.True(AndroidReplayPriceTagVfxPatch.Prefix());
            using (FullRunReplayGuard.Begin("tag"))
                Assert.False(AndroidReplayPriceTagVfxPatch.Prefix());
            Assert.True(AndroidReplayPriceTagVfxPatch.Prefix());
        }
        finally
        {
            mode.SetValue(null, previous);
        }
    }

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
    [InlineData(FullRunReplayPhase.Stepping, true)]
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
    public void CleanupFailureNeverClearsAnotherOpponent()
    {
        var ownership = new ReplayOpponentOwnership();
        Assert.True(ownership.TryClaim(true, false));
        Assert.Throws<InvalidOperationException>(() =>
            ownership.Release(() => throw new InvalidOperationException())
        );
        ownership.Release(() => Assert.Fail("already released"));
        Assert.True(ownership.TryClaim(false, true));
        int clears = 0;
        ownership.Release(() => clears++);
        Assert.Equal(1, clears);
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
    public void MenuRestoreOnlyOverwritesTheCapturedReplayHero()
    {
        Assert.True(ReplayIdentity.ShouldRestoreMenu<EHero>(EHero.Jules, EHero.Jules));
        Assert.False(ReplayIdentity.ShouldRestoreMenu<EHero>(EHero.Vanessa, EHero.Jules));
        Assert.False(ReplayIdentity.ShouldRestoreMenu<EHero>(EHero.Common, null));
    }

    [Fact]
    public void RankPrefersAPlayableRunHero()
    {
        Assert.Equal(
            EHero.Jules,
            RankDisplayFormatter.ResolveHero<EHero>(
                EHero.Jules,
                EHero.Common,
                () => throw new InvalidOperationException()
            )
        );
        Assert.Equal(
            EHero.Vanessa,
            RankDisplayFormatter.ResolveHero<EHero>(EHero.Common, EHero.Common, () => EHero.Vanessa)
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
