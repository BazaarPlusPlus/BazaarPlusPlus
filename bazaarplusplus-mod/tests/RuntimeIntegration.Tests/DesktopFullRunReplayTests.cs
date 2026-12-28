using System.Reflection;
using System.Runtime.CompilerServices;
using BazaarGameShared;
using BazaarGameShared.Core;
using BazaarGameShared.Domain.Runs;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Patches;
using BazaarPlusPlus.Patches.Combat;
using BazaarPlusPlus.Patches.RunLogging;
using BazaarPlusPlus.Storage.Paths;
using HarmonyLib;
using MessagePack;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed partial class CombatReplayStagingCompatibilityTests
{
    private sealed class TimerServices : IBppServices
    {
        public IBppEventBus EventBus { get; } = new InMemoryBppEventBus();
        public BppSettings Config => null!;
        public IPathProvider Paths => null!;
        public IRunContext RunContext => null!;
        public IGameStateProbe GameStateProbe => null!;
        public IEncounterStateProbe EncounterState => null!;
        public IRunSnapshotProbe RunSnapshot => null!;
        public GameBuildInfo GameBuild => null!;
    }

    [Fact]
    public void ClockLayoutDoesNotBranchOnReplayAndTheHudReadsItsFinalBounds()
    {
        var layout = Members(AccessTools.DeclaredMethod(typeof(CombatStatusBar), "RefreshLayout"));
        Assert.DoesNotContain(layout, m => m.DeclaringType == typeof(FullRunReplayGuard));
        Assert.Contains(layout, m => m.Name == "set_VisibleBounds");
        var place = Members(
            AccessTools.DeclaredMethod(typeof(DesktopFullRunReplayHud), "PlaceBottomDock")
        );
        Assert.Contains(
            place,
            m => m.DeclaringType == typeof(CombatStatusBar) && m.Name == "get_VisibleBounds"
        );
    }

    [Fact]
    public void FullRunTimerReceivesNativeFramesAndReplaysTheSameMessageAfterReset()
    {
        using var guard = FullRunReplayGuard.Begin("timer");
        var services = new TimerServices();
        var module = new CombatStatusBarModule(services.EventBus);
        var state = CombatStatusBar.State;
        var message = new NetMessageCombatSim(new CombatSim { Frames = [new(), new()] });
        var simulate = AccessTools.DeclaredMethod(typeof(CombatSimPatch), "Prefix");
        var advance = AccessTools.DeclaredMethod(typeof(CombatFrameAdvancePatch), "Postfix");
        var field = AccessTools.Field(typeof(BppPatchHost), "_services");
        var previous = field.GetValue(null);
        try
        {
            field.SetValue(null, services);
            module.Start();
            for (var visit = 0; visit < 2; visit++)
            {
                state.ResetPlayback();
                Assert.Equal("0:00.00", state.GetDisplayedTimeText());
                Assert.True((bool)simulate.Invoke(null, [null, message, null, null])!);
                Assert.Equal(2, state.TotalCombatFrames);
                state.BeginCombatPlayback();
                advance.Invoke(null, null);
                Assert.Equal("0:00.00", state.GetDisplayedTimeText());
                advance.Invoke(null, null);
                Assert.Equal("0:00.05", state.GetDisplayedTimeText());
                state.EndCombatPlayback();
                Assert.Equal("0:00.05", state.GetDisplayedTimeText());
            }
        }
        finally
        {
            module.Stop();
            state.ResetPlayback();
            field.SetValue(null, previous);
        }
        var host = (DesktopFullRunReplayHost)
            RuntimeHelpers.GetUninitializedObject(typeof(DesktopFullRunReplayHost));
        Assert.Same(state, AccessTools.Property(host.GetType(), "CombatStatus").GetValue(host));
    }

    [Fact]
    public void FullRunAmbushReplacesTheParentEventAndRecreatesAMissingMonsterPortrait()
    {
        var parent = Guid.NewGuid();
        var monster = Guid.NewGuid();
        var spawn = new NetMessageGameSim(
            new GameSim
            {
                Events =
                [
                    new GameSimEventStateTransitioned(ERunState.Encounter, parent.ToString()),
                    new GameSimEventStateTransitioned(ERunState.Combat, monster.ToString()),
                ],
            }
        );
        var host = (DesktopFullRunReplayHost)
            RuntimeHelpers.GetUninitializedObject(typeof(DesktopFullRunReplayHost));
        var metadata = host.InspectMessage(
            MessagePackSerializer.Serialize<INetMessage>(spawn, MessagePackConfig.Options)
        );
        Assert.Equal(
            monster,
            FullRunReplayBoard.MonsterPortraitToRestore(metadata.EncounterId, parent)
        );
        Assert.Equal(
            monster,
            FullRunReplayBoard.MonsterPortraitToRestore(metadata.EncounterId, null)
        );
        Assert.Null(FullRunReplayBoard.MonsterPortraitToRestore(metadata.EncounterId, monster));
        Assert.Null(FullRunReplayBoard.MonsterPortraitToRestore(null, parent));
        AssertAsyncOrder(
            typeof(DesktopFullRunReplayHost),
            "RestoreMonsterPortraitAsync",
            "FullRunReplayBoard.MonsterPortraitToRestore",
            "DesktopFullRunReplayHost.SetEncounter",
            "Data.GetOrCreateCard",
            "Card.set_LeftSocketId"
        );
    }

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
    public void FullRunDecodesStreamUnionsAndPreservesMonsterRewardThresholds()
    {
        static byte[] Encode(INetMessage message) =>
            MessagePackSerializer.Serialize(message, MessagePackConfig.Options);

        var spawn = new NetMessageGameSim(
            new GameSim { Events = [new GameSimEventStateTransitioned(ERunState.Combat, "wolf")] }
        );
        var combat = new NetMessageCombatSim(
            new CombatSim
            {
                OpponentHealthThresholdsForGold = [0.75f, 0.25f],
                OpponentHealthThresholdsForXp = [0.5f],
            }
        );
        var despawn = new NetMessageGameSim(
            new GameSim
            {
                Events =
                [
                    new GameSimEventStateTransitioned(ERunState.Loot),
                    new GameSimEventRunCompleted(null!),
                ],
            }
        );
        var battle = new FullRunPveBattleRef(
            "run-pve01",
            1,
            2,
            "wolf",
            "Player",
            1,
            Encode(spawn),
            Encode(combat),
            Encode(despawn)
        );
        var host = (DesktopFullRunReplayHost)
            RuntimeHelpers.GetUninitializedObject(typeof(DesktopFullRunReplayHost));
        Assert.Equal(
            FullRunMessageKind.CombatSim,
            host.InspectMessage(battle.CombatMessageBytes).MessageKind
        );
        Assert.Equal("wolf", host.InspectMessage(battle.SpawnMessageBytes).EncounterId);
        var sequence = DesktopFullRunReplayHost.DecodePveSequence(battle);
        Assert.Empty(sequence.SpawnMessage.Data.Events);
        Assert.IsType<GameSimEventStateTransitioned>(
            Assert.Single(sequence.DespawnMessage.Data.Events)
        );
        Assert.Equal([0.75f, 0.25f], sequence.CombatMessage.Data.OpponentHealthThresholdsForGold);
        Assert.Equal([0.5f], sequence.CombatMessage.Data.OpponentHealthThresholdsForXp);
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
        var blocked = true;
        Assert.True(FullRunReplayStoragePatch.Prefix(ref blocked));
        var observed = false;
        Assert.True(FullRunReplayBoardViewPatch.Prefix(ref observed));
        using (FullRunReplayGuard.Begin("desktop-test"))
        {
            Assert.True(CombatReplayPatchGuard.IsReplayStartOrPlaybackActive);
            Assert.False(FullRunReplayBoardViewPatch.Prefix(ref observed));
            Assert.True(observed);
            Assert.False(FullRunReplayStoragePatch.Prefix(ref blocked));
            Assert.False(blocked);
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
        var coordinator = host.BaseType!;
        Assert.Equal(
            typeof(FullRunReplayHostCoordinator<,>),
            coordinator.GetGenericTypeDefinition()
        );
        // Harmony needs the closed async state machine to resolve generic field tokens.
        var start = coordinator
            .GetMethod("StartRunSceneAsync")!
            .GetCustomAttribute<AsyncStateMachineAttribute>()!
            .StateMachineType.MakeGenericType(coordinator.GetGenericArguments());
        Assert.Equal(
            ["BootstrapAsync", "ApplyStepAsync"],
            Members(AccessTools.DeclaredMethod(start, "MoveNext"))
                .OfType<MethodInfo>()
                .Where(m =>
                    m.DeclaringType == coordinator && m.Name is "BootstrapAsync" or "ApplyStepAsync"
                )
                .Select(m => m.Name)
        );
        AssertAsyncOrder(
            host,
            "BootstrapAsync",
            "ReplayPlayerHeroOverride.Apply",
            "ReplayBootstrap.EnsureBootstrapReadyAsync",
            "DesktopFullRunReplayHost.SetReadOnlyInspectionMode",
            "ReplayBootstrap.ResolveDependencies"
        );
        AssertAsyncOrder(
            host,
            "ReconcileAsync",
            "DesktopFullRunReplayHost.SyncItems",
            "DesktopFullRunReplayHost.ReconcilePresentationAfterStateSyncAsync",
            "AppStateHandlerInstaller.RebuildSkillPresentationAsync",
            "DesktopFullRunReplayHost.SetReadOnlyInspectionMode"
        );
        var exitMachine = coordinator
            .GetMethod("ExitRunSceneAsync")!
            .GetCustomAttribute<AsyncStateMachineAttribute>()!
            .StateMachineType.MakeGenericType(coordinator.GetGenericArguments());
        Assert.Equal(
            ["SetStorageOpenAsync", "ReleaseScene"],
            Members(AccessTools.DeclaredMethod(exitMachine, "MoveNext"))
                .Where(m => m.Name is "SetStorageOpenAsync" or "ReleaseScene")
                .Select(m => m.Name)
        );
        var exit = Instructions(AccessTools.DeclaredMethod(host, "ReleaseScene"));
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
        const string storage = "IsStorageOpeningBlocked";
        Assert.Equal(
            modern,
            FullRunReplayBoardViewPatch.Resolve(board, storage, BindingFlags.Instance) != null
        );
        Assert.Null(
            FullRunReplayBoardViewPatch.Resolve(typeof(object), storage, BindingFlags.Instance)
        );
        Assert.Null(FullRunReplayBoardViewPatch.Resolve(board, storage));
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
            m => m.Name == "TargetHint"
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
                "FullRunDock.Upper",
                "FullRunReplayDrawerState.get_ShowAction",
                "FullRunReplayHudSnapshot.get_StepProgress",
                "FullRunProgressBar.Set",
                "FullRunProgressBar.Tick",
                "FullRunReplayDrawerState.Toggle",
                "FullRunReplayDrawerState.OnPhaseChanged",
            }
        )
            Assert.Contains(expected, hudMembers);

        var hostHighlightMembers = typeof(DesktopFullRunReplayHighlightAdapter)
            .GetMethods(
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

    [Fact]
    public void DesktopExitPlacementKeyInvalidatesOnScaleModeCameraOrRectChange()
    {
        var baseline = DesktopExitPlacementKey.Create(
            2560,
            1440,
            renderMode: 0,
            worldCameraId: 0,
            scaleFactor: 1.0f,
            rootWidth: 1920f,
            rootHeight: 1080f,
            leftEdge: 2400f,
            centerY: 1380f,
            gearWidth: 64f,
            gearHeight: 64f
        );
        Assert.Equal(
            baseline,
            DesktopExitPlacementKey.Create(
                2560,
                1440,
                0,
                0,
                1.0f,
                1920f,
                1080f,
                2400f,
                1380f,
                64f,
                64f
            )
        );
        Assert.NotEqual(
            baseline,
            DesktopExitPlacementKey.Create(
                2560,
                1440,
                0,
                0,
                1.333f,
                1920f,
                1080f,
                2400f,
                1380f,
                64f,
                64f
            )
        );
        Assert.NotEqual(
            baseline,
            DesktopExitPlacementKey.Create(
                2560,
                1440,
                1,
                42,
                1.0f,
                1920f,
                1080f,
                2400f,
                1380f,
                64f,
                64f
            )
        );
        Assert.NotEqual(
            baseline,
            DesktopExitPlacementKey.Create(
                2560,
                1440,
                0,
                0,
                1.0f,
                2560f,
                1440f,
                2400f,
                1380f,
                64f,
                64f
            )
        );
    }
}
