#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Game.RunLifecycle;
using BazaarPlusPlus.Game.Screenshots;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.RunLifecycle;
using BazaarPlusPlus.Patches;
using BazaarPlusPlus.Storage.Paths;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class TournamentSpectateCompatibilityTests
{
    static TournamentSpectateCompatibilityTests()
    {
        var managed = typeof(TournamentSpectateCompatibilityTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Fact]
    public void TournamentSpectateState_detects_native_types_and_guards_destroyed_objects()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var serviceType = runtime.GetType("Networking.TournamentSpectatorService", false);
        var startStateType = runtime.GetType("TheBazaar.StartTournamentSpectateAppState", false);
        var defeatFlowType = runtime.GetType("TheBazaar.TournamentDefeatSpectateFlow", false);

        Assert.Equal(
            serviceType != null && startStateType != null,
            TournamentSpectateState.HasNativeSpectateTypes
        );
        Assert.Equal(defeatFlowType != null, TournamentSpectateState.HasNativeDeferredEndRunTypes);
        Assert.False(TournamentSpectateState.IsSpectating(null, null));

        if (!TournamentSpectateState.HasNativeSpectateTypes)
        {
            Assert.False(TournamentSpectateState.HasDeferredEndRun());
            Assert.Null(TournamentSpectateState.TryReadDeferredEndRun());
            return;
        }

        var startState = RuntimeHelpers.GetUninitializedObject(startStateType!);
        Assert.True(TournamentSpectateState.IsStartSpectateAppState(startState));
        Assert.True(TournamentSpectateState.IsSpectating(startState, null));

        var service = RuntimeHelpers.GetUninitializedObject(serviceType!);
        var isSpectatingSetter = serviceType!
            .GetProperty(
                "IsSpectating",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!
            .SetMethod!;

        var serviceMap = new Dictionary<Type, object> { [serviceType] = service };

        // Real UnityEngine.Object.op_Inequality sees m_CachedPtr == IntPtr.Zero as destroyed and returns false.
        isSpectatingSetter.Invoke(service, [true]);
        Assert.False(TournamentSpectateState.IsSpectating(null, serviceMap));
        Assert.False(TournamentSpectateState.IsSpectating(null, serviceMap, static _ => false));
        Assert.True(TournamentSpectateState.IsSpectating(null, serviceMap, static _ => true));

        isSpectatingSetter.Invoke(service, [false]);
        Assert.False(TournamentSpectateState.IsSpectating(null, serviceMap, static _ => true));
        Assert.False(TournamentSpectateState.IsSpectating(null, serviceMap));

        // Replacing the service instance rebinds the cached instance delegate cleanly.
        var replacement = RuntimeHelpers.GetUninitializedObject(serviceType);
        isSpectatingSetter.Invoke(replacement, [true]);
        serviceMap[serviceType] = replacement;
        Assert.True(TournamentSpectateState.IsSpectating(null, serviceMap, static _ => true));
        isSpectatingSetter.Invoke(replacement, [false]);
        Assert.False(TournamentSpectateState.IsSpectating(null, serviceMap, static _ => true));
    }

    [Fact]
    public void EndOfRunCaptureWorkflow_throttles_steady_frame_context_refreshes_and_refreshes_immediately_on_transitions()
    {
        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "bpp-eor-throttle-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempRoot);
        try
        {
            var now = 10f;
            var appState = new object();
            var spectateReads = 0;
            var snapshotProbe = new FakeRunSnapshotProbe
            {
                Basics = new RunBasicsSnapshot
                {
                    Day = 1,
                    Victories = 0,
                    Hero = "Vanessa",
                },
            };
            var services = new FakeBppServices(tempRoot, snapshotProbe);
            services.RunContext.CurrentServerRunId = "run-1";

            using var workflow = new EndOfRunCaptureWorkflow(
                services,
                () =>
                {
                    spectateReads++;
                    return false;
                },
                static () => false,
                static () => null,
                static () => EHero.Vanessa,
                () => now,
                () => appState
            );

            Assert.Equal(1, spectateReads);

            // Steady frames within 1 second reuse buffered context without re-polling spectate/run state.
            for (var i = 0; i < 30; i++)
            {
                now += 0.016f;
                var ctx = workflow.ReadFrameContext();
                Assert.Equal("run-1", ctx.RunId);
                Assert.Equal("Vanessa", ctx.HeroName);
            }
            Assert.Equal(1, spectateReads);

            // Reaching the 1 second interval refreshes once.
            now = 11.05f;
            workflow.ReadFrameContext();
            Assert.Equal(2, spectateReads);

            // AppState change refreshes immediately even within the 1 second window.
            now = 11.10f;
            appState = new object();
            workflow.ReadFrameContext();
            Assert.Equal(3, spectateReads);

            // Lifecycle transitions and explicit ReadContext always refresh immediately.
            now = 11.15f;
            workflow.OnEndOfRunInitializing();
            workflow.ReadFrameContext();
            Assert.Equal(4, spectateReads);

            now = 11.20f;
            workflow.ReadContext();
            Assert.Equal(5, spectateReads);

            // A brief spectating pulse observed by the driver latches spectating and blocks stale observed Data.Run.
            workflow.ObserveSpectating();
            snapshotProbe.Basics = new RunBasicsSnapshot
            {
                Day = 14,
                Victories = 9,
                Hero = "Pygmalien",
            };
            now = 11.25f;
            var afterPulse = workflow.ReadFrameContext();
            Assert.Equal("run-1", afterPulse.RunId);
            Assert.Equal("Vanessa", afterPulse.HeroName);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void GameStateProbe_returns_false_while_spectating_even_during_run_app_state()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var appStateType = runtime.GetType("TheBazaar.AppState", throwOnError: true)!;
        var startRunType = runtime.GetType("TheBazaar.StartRunAppState", throwOnError: true)!;
        var currentStateProp = appStateType.GetProperty(
            "CurrentState",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        var previousState = currentStateProp.GetValue(null);

        try
        {
            currentStateProp.SetValue(null, RuntimeHelpers.GetUninitializedObject(startRunType));

            var normalProbe = new GameStateProbe(() => false);
            var spectatingProbe = new GameStateProbe(() => true);

            Assert.True(normalProbe.ComputeIsInGameRun());
            Assert.False(spectatingProbe.ComputeIsInGameRun());
        }
        finally
        {
            currentStateProp.SetValue(null, previousState);
        }
    }

    [Fact]
    public void GameRunLifecycleSource_suppresses_RunStarted_while_spectating_and_disposes_cleanly()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var triggerRunStarted = CreateRunStartedTrigger(runtime);

        var isSpectating = true;
        var startedCount = 0;
        var endedCount = 0;
        var interruptedCount = 0;
        var source = new GameRunLifecycleSource(() => isSpectating);

        using (source.Subscribe(() => startedCount++, () => endedCount++, () => interruptedCount++))
        {
            triggerRunStarted();
            Assert.Equal(0, startedCount);

            isSpectating = false;
            triggerRunStarted();
            Assert.Equal(1, startedCount);
        }

        // Disposing must remove the wrapped listener so subsequent triggers are ignored.
        triggerRunStarted();
        Assert.Equal(1, startedCount);
        Assert.Equal(0, endedCount);
        Assert.Equal(0, interruptedCount);
    }

    [Fact]
    public void RunLifecycleModule_and_saved_replay_host_guard_native_tournament_spectate()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var serviceType = runtime.GetType("Networking.TournamentSpectatorService", false);
        var startSpectateType = runtime.GetType("TheBazaar.StartTournamentSpectateAppState", false);
        if (serviceType == null || startSpectateType == null)
            return;

        var servicesType = runtime.GetType("TheBazaar.AppFramework.Services", throwOnError: true)!;
        var serviceMap =
            (Dictionary<Type, object>)
                servicesType
                    .GetField("_serviceMap", BindingFlags.Static | BindingFlags.Public)!
                    .GetValue(null)!;
        var appStateType = runtime.GetType("TheBazaar.AppState", throwOnError: true)!;
        var startRunType = runtime.GetType("TheBazaar.StartRunAppState", throwOnError: true)!;
        var currentStateProp = appStateType.GetProperty(
            "CurrentState",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        var triggerRunStarted = CreateRunStartedTrigger(runtime);

        var hadExistingService = serviceMap.TryGetValue(serviceType, out var existingService);
        var previousState = currentStateProp.GetValue(null);

        try
        {
            var eventBus = new InMemoryBppEventBus();
            var runContext = new RunContextStore();
            var publishedChanges = new List<RunLifecycleChanged>();
            using var sub = eventBus.Subscribe<RunLifecycleChanged>(publishedChanges.Add);

            // 1. Default parameterless wiring via StartTournamentSpectateAppState (no Unity native pointer needed).
            currentStateProp.SetValue(
                null,
                RuntimeHelpers.GetUninitializedObject(startSpectateType)
            );
            var defaultReplayHost = new DesktopSavedReplayHost(
                (SavedReplayCatalog)
                    RuntimeHelpers.GetUninitializedObject(typeof(SavedReplayCatalog)),
                new OpponentPortraitController(static _ => { }),
                static () => { }
            );
            var defaultModule = new RunLifecycleModule(
                eventBus,
                new GameStateProbe(),
                runContext,
                new GameRunLifecycleSource()
            );
            defaultModule.Start();
            try
            {
                triggerRunStarted();
                defaultModule.RefreshRunStateFromCurrentState();

                Assert.False(runContext.IsInGameRun);
                Assert.Empty(publishedChanges);
                Assert.True(NetMessageDispatchSeam.IsSpectatePlayback([new object(), false]));
                Assert.True(defaultReplayHost.IsSpectating);
            }
            finally
            {
                defaultModule.Stop();
            }

            // 2. Native TournamentSpectatorService.IsSpectating transition in Services._serviceMap while in a RunAppState.
            var spectatorService = RuntimeHelpers.GetUninitializedObject(serviceType);
            var isSpectatingSetter = serviceType
                .GetProperty(
                    "IsSpectating",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                )!
                .SetMethod!;
            isSpectatingSetter.Invoke(spectatorService, [true]);
            serviceMap[serviceType] = spectatorService;
            currentStateProp.SetValue(null, RuntimeHelpers.GetUninitializedObject(startRunType));

            bool ReadLiveSpectating() =>
                TournamentSpectateState.IsSpectating(
                    currentStateProp.GetValue(null),
                    serviceMap,
                    static _ => true
                );

            var replayHost = new DesktopSavedReplayHost(
                (SavedReplayCatalog)
                    RuntimeHelpers.GetUninitializedObject(typeof(SavedReplayCatalog)),
                new OpponentPortraitController(static _ => { }),
                static () => { },
                ReadLiveSpectating
            );
            var module = new RunLifecycleModule(
                eventBus,
                new GameStateProbe(ReadLiveSpectating),
                runContext,
                new GameRunLifecycleSource(ReadLiveSpectating)
            );
            module.Start();
            try
            {
                triggerRunStarted();
                module.RefreshRunStateFromCurrentState();

                Assert.False(runContext.IsInGameRun);
                Assert.Empty(publishedChanges);
                Assert.True(replayHost.IsSpectating);

                isSpectatingSetter.Invoke(spectatorService, [false]);
                Assert.False(replayHost.IsSpectating);

                triggerRunStarted();
                Assert.True(runContext.IsInGameRun);
                Assert.Single(publishedChanges);
            }
            finally
            {
                module.Stop();
            }
        }
        finally
        {
            currentStateProp.SetValue(null, previousState);
            if (hadExistingService && existingService != null)
                serviceMap[serviceType] = existingService;
            else
                serviceMap.Remove(serviceType);
        }
    }

    [Fact]
    public void Deferred_end_of_run_capture_preserves_local_context_across_spectating_another_hero()
    {
        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "bpp-deferred-eor-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempRoot);
        try
        {
            var isSpectating = false;
            var hasDeferredEndRun = false;
            (EHero? Hero, int? Victories)? deferredSnapshot = null;
            EHero? livePlayerHero = EHero.Vanessa;

            var snapshotProbe = new FakeRunSnapshotProbe
            {
                Basics = new RunBasicsSnapshot
                {
                    Day = 11,
                    Hour = 6,
                    Victories = 6,
                    Losses = 4,
                    Hero = null,
                    GameMode = "Tournament",
                },
                Rank = new RankSnapshot { Rank = "Gold", Rating = 1420 },
                LeaderboardPosition = 42,
            };
            var services = new FakeBppServices(tempRoot, snapshotProbe);
            services.RunContext.CurrentServerRunId = "local-tournament-run-1";
            services.RunContext.IsInGameRun = true;

            using var workflow = new EndOfRunCaptureWorkflow(
                services,
                () => isSpectating,
                () => hasDeferredEndRun,
                () => deferredSnapshot,
                () => livePlayerHero
            );

            // 1. Local Tournament run initializes and buffers local context.
            workflow.ObserveRunInitialized(
                new RunInitializedObserved { RunId = "local-tournament-run-1", BuildId = "build-1" }
            );
            var localContext = workflow.ReadContext();
            Assert.Equal("local-tournament-run-1", localContext.RunId);
            Assert.Equal("Vanessa", localContext.HeroName);

            // 2. Player is eliminated: native flow captures deferred local end-of-run, ends local run, and enters spectate.
            hasDeferredEndRun = true;
            deferredSnapshot = (EHero.Vanessa, 6);
            services.RunContext.CurrentServerRunId = null;
            services.RunContext.IsInGameRun = false;
            isSpectating = true;

            // Observed player's board replaces Data.Run with a different hero/day/victories, and native fires RunStarted.
            livePlayerHero = EHero.Pygmalien;
            snapshotProbe.Basics = new RunBasicsSnapshot
            {
                Day = 14,
                Hour = 3,
                Victories = 9,
                Losses = 1,
                Hero = "Pygmalien",
                GameMode = "Tournament",
            };
            workflow.OnRunStarted();
            Assert.False(
                EndOfRunCaptureDriver.CanScanForActiveScreen(
                    isSpectating: true,
                    hasDeferredEndRun: true,
                    currentAppState: null
                )
            );

            // 3. Player exits spectate to deferred EndOfRun summary: StopSpectating + AppState.CleanUp (CurrentState == null).
            // Data.Run still holds the last observed player (Pygmalien, Day 14, Victories 9).
            isSpectating = false;
            Assert.True(
                EndOfRunCaptureDriver.CanScanForActiveScreen(
                    isSpectating: false,
                    hasDeferredEndRun: true,
                    currentAppState: null
                )
            );
            Assert.False(
                EndOfRunCaptureDriver.CanScanForActiveScreen(
                    isSpectating: false,
                    hasDeferredEndRun: false,
                    currentAppState: null
                )
            );

            // The deferred hero can be available before victories or a matching basics snapshot.
            deferredSnapshot = (EHero.Vanessa, null);
            Assert.Equal("Vanessa", workflow.CaptureMetadata().Hero);
            Assert.Equal("Vanessa", snapshotProbe.RankHero);
            deferredSnapshot = (EHero.Vanessa, 6);
            var deferredContext = workflow.ReadContext();
            Assert.Equal("local-tournament-run-1", deferredContext.RunId);
            Assert.Equal("Vanessa", deferredContext.HeroName);

            var deferredMetadata = workflow.CaptureMetadata();
            Assert.Equal("Vanessa", deferredMetadata.Hero);
            Assert.Equal(6, deferredMetadata.Victories);
            Assert.Equal(11, deferredMetadata.Day);
            Assert.Equal("Gold", deferredMetadata.Rank);
            Assert.Equal(1420, deferredMetadata.Rating);
            Assert.Equal(42, deferredMetadata.Position);

            // 4. Even after ClearDeferredEndRun runs, stale observed Data.Run must not overwrite context until next local run.
            hasDeferredEndRun = false;
            deferredSnapshot = null;
            var postClearContext = workflow.ReadContext();
            Assert.Equal("local-tournament-run-1", postClearContext.RunId);
            Assert.Equal("Vanessa", postClearContext.HeroName);
            var postClearMetadata = workflow.CaptureMetadata();
            Assert.Equal("Vanessa", postClearMetadata.Hero);
            Assert.Equal(6, postClearMetadata.Victories);
            Assert.Equal(11, postClearMetadata.Day);

            // 5. Starting the next real local run resets the spectate latch and picks up the new run cleanly.
            services.RunContext.CurrentServerRunId = "local-run-2";
            services.RunContext.IsInGameRun = true;
            livePlayerHero = EHero.Dooley;
            snapshotProbe.Basics = new RunBasicsSnapshot
            {
                Day = 2,
                Hour = 1,
                Victories = 1,
                Losses = 0,
                Hero = "Dooley",
                GameMode = "Ranked",
            };
            workflow.OnRunStarted();
            var nextContext = workflow.ReadContext();
            Assert.Equal("local-run-2", nextContext.RunId);
            Assert.Equal("Dooley", nextContext.HeroName);
            var nextMetadata = workflow.CaptureMetadata();
            Assert.Equal("Dooley", nextMetadata.Hero);
            Assert.Equal(1, nextMetadata.Victories);
            Assert.Equal(2, nextMetadata.Day);
        }
        finally
        {
            // Pooled connections keep bazaarplusplus.db open on Windows.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void TournamentSpectateState_reads_native_deferred_end_run_flow_on_staging()
    {
        if (!TournamentSpectateState.HasNativeDeferredEndRunTypes)
            return;

        var runtime = Assembly.Load("TheBazaarRuntime");
        var client = Assembly.Load("BazaarGameClient");
        var flowType = runtime.GetType("TheBazaar.TournamentDefeatSpectateFlow", true)!;
        var playerType = client.GetType("BazaarGameClient.Domain.Models.Player", true)!;

        var hasProp = flowType.GetProperty(
            "HasDeferredEndRun",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        var playerProp = flowType.GetProperty(
            "DeferredFinalPlayer",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        var victoriesProp = flowType.GetProperty(
            "DeferredVictories",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;

        var prevHas = hasProp.GetValue(null);
        var prevPlayer = playerProp.GetValue(null);
        var prevVictories = victoriesProp.GetValue(null);

        try
        {
            var player = RuntimeHelpers.GetUninitializedObject(playerType);
            playerType
                .GetProperty("Hero", BindingFlags.Instance | BindingFlags.Public)!
                .SetValue(player, EHero.Vanessa);

            hasProp.SetValue(null, false);
            Assert.False(TournamentSpectateState.HasDeferredEndRun());
            Assert.Null(TournamentSpectateState.TryReadDeferredEndRun());

            playerProp.SetValue(null, player);
            victoriesProp.SetValue(null, 7u);
            hasProp.SetValue(null, true);

            Assert.True(TournamentSpectateState.HasDeferredEndRun());
            var snapshot = TournamentSpectateState.TryReadDeferredEndRun();
            Assert.NotNull(snapshot);
            Assert.Equal(EHero.Vanessa, snapshot!.Value.Hero);
            Assert.Equal(7, snapshot.Value.Victories);
        }
        finally
        {
            hasProp.SetValue(null, prevHas);
            playerProp.SetValue(null, prevPlayer);
            victoriesProp.SetValue(null, prevVictories);
        }
    }

    private static Action CreateRunStartedTrigger(Assembly runtime)
    {
        var eventsType = runtime.GetType("TheBazaar.Events", throwOnError: true)!;
        var runStartedEvent = eventsType
            .GetField("RunStarted", BindingFlags.Static | BindingFlags.Public)!
            .GetValue(null)!;
        var triggerMethod = runStartedEvent
            .GetType()
            .GetMethod(
                "Trigger",
                BindingFlags.Instance
                    | BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.FlattenHierarchy
            )!;
        var args = triggerMethod.GetParameters().Length == 0 ? null : new object?[] { null };
        return () => triggerMethod.Invoke(runStartedEvent, args);
    }

    private sealed class FakeRunSnapshotProbe : IRunSnapshotProbe
    {
        public RunBasicsSnapshot? Basics { get; set; }
        public RankSnapshot? Rank { get; set; }
        public string? RankHero { get; private set; }
        public int? LeaderboardPosition { get; set; }

        public bool TryGetRunBasics(out RunBasicsSnapshot basics)
        {
            basics = Basics!;
            return Basics != null;
        }

        public bool TryGetPlayerStats(out PlayerStatsSnapshot stats)
        {
            stats = null!;
            return false;
        }

        public bool TryGetRankSnapshot(string? hero, out RankSnapshot rank)
        {
            RankHero = hero;
            rank = Rank!;
            return Rank != null;
        }

        public bool TryGetLeaderboardPosition(out int? position)
        {
            position = LeaderboardPosition;
            return LeaderboardPosition.HasValue;
        }
    }

    private sealed class FakeBppServices(string dataRoot, IRunSnapshotProbe runSnapshot)
        : IBppServices
    {
        public BppSettings Config => null!;
        public IPathProvider Paths { get; } = new FixedPaths(dataRoot);
        public IBppEventBus EventBus { get; } = new InMemoryBppEventBus();
        public IRunContext RunContext { get; } = new RunContextStore();
        public IGameStateProbe GameStateProbe => null!;
        public IEncounterStateProbe EncounterState => null!;
        public IRunSnapshotProbe RunSnapshot { get; } = runSnapshot;
        public GameBuildInfo GameBuild => null!;

        private sealed class FixedPaths(string dataRoot) : IPathProvider
        {
            public string? DataRootDirectoryPath => dataRoot;
        }
    }
}
