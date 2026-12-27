using System.Reflection;
using BazaarGameShared.Core;
using BazaarGameShared.Domain.Runs;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Patches.Combat;
using BazaarPlusPlus.Patches.RunLogging;
using HarmonyLib;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed partial class CombatReplayStagingCompatibilityTests
{
    [Fact]
    public void FullRunCoversAllGameCommandsAndLeavesLiveCheatsUnrecorded()
    {
        var client = Assembly.Load("TheBazaarRuntime").GetType("Networking.HttpGameClient", true)!;
        var commands = client
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m =>
                m.Name.StartsWith("Send", StringComparison.Ordinal)
                || m.Name == "ReestablishSession"
            )
            .OrderBy(m => m.Name)
            .ToArray();
        var targets =
            (IEnumerable<MethodBase>)
                AccessTools
                    .DeclaredMethod(typeof(RunMessageStreamCommandPatch), "TargetMethods")
                    .Invoke(null, null)!;
        Assert.Equal<MethodBase>(commands, targets.OrderBy(m => m.Name));
        var cheat = Assert.Single(commands, m => m.Name == "SendCheat");
        Task<Result<INetMessage>> response = null!;
        Assert.False(FullRunReplayGuard.IsActive);
        Assert.True(RunMessageStreamCommandPatch.Prefix(cheat, [], out var number, ref response));
        Assert.Null(number);
        Assert.Null(response);
    }

    [Fact]
    public void FullRunSanitizesCombatAndTerminalEventsWithoutLosingChoices()
    {
        var choice = new GameSimEventStateTransitioned(ERunState.Choice, "shop");
        var sim = new NetMessageGameSim(
            new GameSim
            {
                Events =
                [
                    new GameSimEventStateTransitioned(ERunState.Combat),
                    new GameSimEventStateTransitioned(ERunState.PVPCombat),
                    choice,
                    new GameSimEventStateTransitioned(ERunState.EndRunVictory),
                    new GameSimEventStateTransitioned(ERunState.EndRunDefeat),
                    new GameSimEventRunCompleted(null!),
                ],
            }
        );
        AccessTools
            .DeclaredMethod(typeof(DesktopFullRunReplayHost), "SanitizeSimEvents")
            .Invoke(null, [sim]);
        Assert.Same(choice, Assert.Single(sim.Data.Events));
    }

    [Fact]
    public async Task FullRunSandboxBlocksCommandsAndSuppressesRecordingOnlyDuringPlayback()
    {
        var observed = false;
        Assert.True(FullRunReplayBoardViewPatch.Prefix(ref observed));
        using (FullRunReplayGuard.Begin("desktop-test"))
        {
            Assert.True(CombatReplayPatchGuard.IsReplayStartOrPlaybackActive);
            Assert.False(FullRunReplayBoardViewPatch.Prefix(ref observed));
            Assert.True(observed);
            Task<Result<INetMessage>> response = null!;
            Assert.False(
                RunMessageStreamCommandPatch.Prefix(null!, [], out var number, ref response)
            );
            Assert.Null(number);
            Assert.True((await response).IsFail);
            Assert.Null(RunMessageStreamTap.OnCommand("SendInitializeRun", "{}"));
            var sim = new NetMessageGameSim(new GameSim());
            RunMessageStreamTap.OnReceived(sim);
            RunMessageStreamTap.OnResponse(1, sim, false);
        }
        Assert.True(FullRunReplayBoardViewPatch.Prefix(ref observed));
    }

    [Fact]
    public void FullRunRestoresReadOnlyBoardAndSyncsItemsBeforePresentation()
    {
        var host = typeof(DesktopFullRunReplayHost);
        AssertAsyncOrder(
            host,
            "StartRunSceneAsync",
            "ReplayPlayerHeroOverride.Apply",
            "ReplayBootstrap.EnsureBootstrapReadyAsync",
            "DesktopFullRunReplayHost.SetReadOnlyInspectionMode",
            "ReplayBootstrap.ResolveDependencies",
            "DesktopFullRunReplayHost.ApplyStepAsync"
        );
        AssertAsyncOrder(
            host,
            "ReconcileAsync",
            "DesktopFullRunReplayHost.SyncItems",
            "DesktopFullRunReplayHost.ReconcilePresentationAfterStateSyncAsync",
            "AppStateHandlerInstaller.RebuildSkillPresentationAsync",
            "DesktopFullRunReplayHost.SetReadOnlyInspectionMode"
        );
        var exit = Instructions(host.GetMethod("ExitRunSceneAsync")!);
        var disable = exit.FindIndex(i =>
            i.operand is MethodInfo { Name: "SetReadOnlyInspectionMode" }
        );
        Assert.True(disable > 0);
        Assert.Equal(System.Reflection.Emit.OpCodes.Ldc_I4_0, exit[disable - 1].opcode);
        Assert.Contains(
            exit,
            i =>
                i.operand
                    is MethodInfo
                    {
                        Name: "Restore",
                        DeclaringType.Name: "ReplayPlayerHeroOverride"
                    }
        );
        Assert.Contains(exit, i => i.operand is MethodInfo { Name: "ReturnToMainMenu" });
    }

    [Fact]
    public void FullRunOptionalBoardMethodsMatchInstalledSnapshotAndSkipMissingOrWrongShapes()
    {
        var assembly = Assembly.Load("TheBazaarRuntime");
        var board = assembly.GetType("BoardManager", true)!;
        var handler = assembly.GetType("TheBazaar.GameStateHandler", true)!;
        var sync = DesktopFullRunReplayHost.ResolveSyncItems(handler);
        var modern = sync.GetParameters().Length == 2;
        foreach (var name in new[] { "IsObservedBoardViewActive", "IsObservedBoardSyncActive" })
        {
            Assert.Equal(modern, FullRunReplayBoardViewPatch.Resolve(board, name) != null);
            Assert.Null(FullRunReplayBoardViewPatch.Resolve(typeof(object), name));
        }
        Assert.Null(
            FullRunReplayBoardViewPatch.Resolve(typeof(string), nameof(string.IsNullOrEmpty))
        );
        Assert.Null(
            FullRunReplayBoardViewPatch.Resolve(typeof(object), nameof(object.GetHashCode))
        );
    }

    [Fact]
    public async Task DesktopHistoryForwardsRunIdAndHudProjectsTheUpcomingTarget()
    {
        var dependencies = HistoryPanelFactory.Create(
            new RunContextStore(),
            null,
            () => null,
            "",
            "",
            "",
            launchFullRunReplay: runId => Task.FromResult(runId == "chosen-run")
        );
        Assert.True(await dependencies.LaunchFullRunReplay!("chosen-run"));
        Assert.Contains(
            Members(typeof(HistoryPanelMount).GetMethod("Mount")!),
            m => m.DeclaringType == typeof(DesktopFullRunReplayRuntime) && m.Name == "StartAsync"
        );
        var hud = typeof(DesktopFullRunReplayHud);
        Assert.Equal(
            145,
            (int)
                hud.GetField("FallbackSortingOrder", BindingFlags.Static | BindingFlags.NonPublic)!
                    .GetRawConstantValue()!
        );
        Assert.Contains(
            Members(AccessTools.DeclaredMethod(hud, "Tick")),
            m => m.Name == "get_HighlightInstanceId"
        );
        Assert.Contains(
            Members(AccessTools.DeclaredMethod(hud, "Highlight")),
            m => m.Name == "WorldToScreenPoint"
        );
        var hudMembers = hud.GetMethods(
                BindingFlags.Instance
                    | BindingFlags.Static
                    | BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.DeclaredOnly
            )
            .Where(m => m.GetMethodBody() != null)
            .SelectMany(Members)
            .Select(m => $"{m.DeclaringType?.Name}.{m.Name}")
            .ToArray();
        foreach (
            var expected in new[]
            {
                "DesktopNativeSkin.Request",
                "DesktopNativeSkin.Poll",
                "DesktopKit.Tick",
                "ObjectLayers.get_aboveBoardLayer",
                "TouchNativeHud.FindSettingsButton",
                "TouchNativeArt.RoundArtFor",
                "DesktopExitPlacementKey.Create",
                "Canvas.get_scaleFactor",
                "Canvas.get_renderMode",
                "Canvas.get_worldCamera",
                "FullRunReplayDrawerState.Toggle",
                "FullRunReplayDrawerState.OnPhaseChanged",
            }
        )
            Assert.Contains(expected, hudMembers);

        var host = typeof(DesktopFullRunReplayHost);
        var hostHighlightMembers = host.GetNestedTypes(BindingFlags.NonPublic)
            .SelectMany(t =>
                t.GetMethods(
                    BindingFlags.Instance
                        | BindingFlags.Static
                        | BindingFlags.Public
                        | BindingFlags.NonPublic
                        | BindingFlags.DeclaredOnly
                )
            )
            .Where(m => m.GetMethodBody() != null)
            .SelectMany(Members)
            .Select(m => $"{m.DeclaringType?.Name}.{m.Name}")
            .ToArray();
        foreach (
            var expected in new[]
            {
                "EncounterCardVFXController.highlightEffect",
                "EncounterCardVFXController.OnHoverEnter",
                "EncounterCardVFXController.OnHoverExit",
                "CardVFXController.PlayHintEffectVFX",
                "CardVFXController.StopHintEffectVFX",
                "ParticleSystem.get_isPlaying",
                "ParticleSystem.Play",
                "FocusIndicator.icon",
                "FocusIndicator._worldTarget",
                "FocusIndicator.Show",
                "FocusIndicator.Hide",
            }
        )
            Assert.Contains(expected, hostHighlightMembers);

        var keys = Members(AccessTools.DeclaredMethod(hud, "HandleKeys"))
            .Select(m => m.Name)
            .ToList();
        foreach (
            var key in new[]
            {
                "get_isFocused",
                "get_escapeKey",
                "get_spaceKey",
                "get_leftArrowKey",
                "get_rightArrowKey",
            }
        )
            Assert.Contains(key, keys);
    }
}
