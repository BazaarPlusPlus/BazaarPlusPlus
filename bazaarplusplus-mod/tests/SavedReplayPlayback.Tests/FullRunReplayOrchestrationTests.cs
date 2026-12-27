using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Tests.SavedReplays;
using Xunit;

public sealed partial class FullRunReplayTests
{
    [Theory]
    [InlineData(FullRunReplayPhase.Ready, true)]
    [InlineData(FullRunReplayPhase.Faulted, true)]
    [InlineData(FullRunReplayPhase.PlayingPvp, true)]
    [InlineData(FullRunReplayPhase.Starting, false)]
    [InlineData(FullRunReplayPhase.Stepping, false)]
    [InlineData(FullRunReplayPhase.Idle, false)]
    [InlineData(FullRunReplayPhase.Exiting, false)]
    public void SceneLossOnlyExitsSettledScenesAndCombat(FullRunReplayPhase phase, bool exit) =>
        Assert.Equal(exit, FullRunReplayRuntimeController.ShouldExitOnSceneLoss(phase));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DesktopRechecksLobbyAndSavedPlaybackAfterLoading(bool leaveLobby)
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var read = new ManualResetEventSlim();
        using var runtime = new Runtime(storage, new Store(read));
        var start = runtime.Start();
        try
        {
            Assert.False(await runtime.Start());
            runtime.Lobby = !leaveLobby;
            runtime.SavedSession = !leaveLobby;
        }
        finally
        {
            read.Set();
        }
        Assert.False(await start);
        Assert.Empty(runtime.Events);
        runtime.Lobby = true;
        runtime.SavedSession = false;
        Assert.True(await runtime.Start());
        Assert.False(await runtime.Start());
    }

    [Fact]
    public async Task ReservedLoadCanExitBeforeRecordArrives()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var read = new ManualResetEventSlim();
        using var runtime = new Runtime(storage, new Store(read), reserve: true);
        var start = runtime.Start();
        try
        {
            Assert.True(runtime.Active);
            Assert.False(await runtime.Start());
            await runtime.Exit();
            Assert.False(runtime.Active);
        }
        finally
        {
            read.Set();
        }
        Assert.False(await start);
        Assert.Empty(runtime.Events);
        Assert.True(await runtime.Start());
    }

    [Fact]
    public async Task HudAndExitErrorsAreReportedAndReleaseTheGuard()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        Assert.True(await runtime.Start());
        runtime.Events.Clear();
        runtime.FailHud = runtime.Host.FailRelease = true;
        runtime.Tick();
        Assert.Equal(
            ["tick", "hud error", "clear", "release", "forget", "clear", "dispose", "exit error"],
            runtime.Events
        );
        Assert.False(runtime.Active);
        runtime.Lobby = true;
        runtime.FailHud = runtime.Host.FailRelease = false;
        Assert.True(await runtime.Start());
        runtime.GameLoaded = false;
        runtime.Tick();
        Assert.False(runtime.Active);
    }

    [Fact]
    public async Task LobbyReturnClearsHighlightBeforeReleasingTheScene()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store(), reserve: true);
        Assert.True(await runtime.Start());
        runtime.Events.Clear();
        runtime.Lobby = true;
        runtime.Tick();
        Assert.Equal(["clear", "clear", "release", "forget", "clear", "dispose"], runtime.Events);
        Assert.False(runtime.Active);
    }

    [Fact]
    public async Task InvalidSetupDoesNotEnterOrReleaseAnUnownedScene()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        var run = Run() with { Events = [Msg(2)] };
        Assert.False(await runtime.Playback.StartAsync(run));
        Assert.Equal(["clear", "forget", "clear", "dispose"], runtime.Events);
        Assert.False(runtime.Active);
    }

    [Fact]
    public async Task SetupAndRewindBatchCardsAndFilterDamagedFrames()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        Assert.True(await runtime.Start());
        Assert.Equal(
            ["bootstrap", "clear", "setup 2", "snapshot", "setup 3", "setup 4", "reconcile"],
            runtime.Events
        );
        var timeline = FullRunReplayTimelineBuilder.Build(Run(), Inspect);
        var step = timeline.Steps[1] with
        {
            Messages =
            [
                new(1, [97], default),
                new(2, [98], new(FullRunMessageKind.Error)),
                new(3, [3], Inspect([3])),
                new(4, [6], Inspect([6])),
            ],
        };
        runtime.Events.Clear();
        await runtime.Host.ApplyStepAsync(step, false, default);
        Assert.Equal(["clear", "snapshot", "live 3", "reconcile", "live 6"], runtime.Events);
        runtime.Events.Clear();
        await runtime.Host.ResetToStepAsync(timeline, 1, default);
        Assert.Equal(
            [
                "clear",
                "snapshot",
                "reset",
                "clear",
                "fold 2",
                "fold 3",
                "fold 4",
                "clear",
                "fold 6",
                "reconcile",
            ],
            runtime.Events
        );
        runtime.Events.Clear();
        await runtime.Host.ApplyStepAsync(step, true, default);
        await runtime.Host.ApplyStepAsync(timeline.Steps[1], false, default);
        Assert.Equal(
            ["clear", "snapshot", "fold 3", "fold 6", "clear", "refresh", "live 6"],
            runtime.Events
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CombatLeaseCoversCleanupAndOnlySkipRebuildsTheBoard(bool exit)
    {
        using var storage = new SavedReplayPlaybackHarness();
        storage.Save("battle");
        using var runtime = new Runtime(storage, new Store());
        Assert.True(await runtime.Start());
        await StepToPvpAsync(runtime.Playback);
        runtime.Events.Clear();
        var playing = runtime.Playback.StepNextAsync();
        Assert.Equal(["clear", "decode", "opponent", "inject"], runtime.Events);
        var navigation = exit ? runtime.Exit() : runtime.Playback.StepNextAsync();
        await runtime.Host.Leaving.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (exit)
            await runtime.Exit().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(navigation.IsCompleted);
        Assert.False(storage.LeaseIsFree());
        Assert.Equal("leave", runtime.Events.Last());
        runtime.Host.AllowLeave.SetResult();
        await Task.WhenAll(playing, navigation);
        Assert.True(storage.LeaseIsFree());
        Assert.Equal(["cleanup battle", "clear"], runtime.Events.Skip(5).Take(2));
        if (exit)
        {
            Assert.DoesNotContain("reset", runtime.Events);
            Assert.Equal(
                ["clear", "release", "forget", "clear", "dispose"],
                runtime.Events.Skip(7)
            );
            Assert.False(runtime.Active);
        }
        else
        {
            Assert.Contains("reset", runtime.Events);
            Assert.Equal(["reconcile", "clear", "live 20"], runtime.Events.TakeLast(3));
            Assert.Equal(8, runtime.Playback.Snapshot.CurrentIndex);
        }
    }

    private sealed class Store(ManualResetEventSlim? read = null) : IFullRunReplayStore
    {
        public FullRunReplayRecord LoadFullRunReplay(string runId)
        {
            read?.Wait(TimeSpan.FromSeconds(5));
            return Run();
        }
    }

    private sealed class HighlightLog : IFullRunReplayHighlight
    {
        public List<string> Events { get; } = [];

        public bool Update(string? targetInstanceId) => false;

        public void Clear() => Events.Add("clear");
    }

    private sealed class Runtime : FullRunReplayRuntimeController
    {
        public Runtime(SavedReplayPlaybackHarness storage, Store store, bool reserve = false)
            : base(store, new HighlightLog())
        {
            ReserveWhileLoading = reserve;
            Host = new(storage, this);
            Session = new(Host);
        }

        public List<string> Events => ((HighlightLog)Highlight).Events;
        public RecordingHost Host { get; }
        public FullRunReplaySession Playback => Session;
        public bool Lobby = true;
        public bool GameLoaded = true;
        public bool SavedSession;
        public bool FailHud;
        protected override bool ReserveWhileLoading { get; }
        protected override bool ClearHighlightOnSceneLoss => true;
        protected override FullRunReplaySession Session { get; }
        protected override bool InLobby => Lobby;
        protected override bool GameSceneLoaded => GameLoaded;
        protected override bool SavedReplayAllowsStart => !SavedSession;

        public Task<bool> Start() => StartReplayAsync("run");

        public Task Exit() => ExitAsync();

        public void Tick() => TickReplay();

        protected override void TickHud()
        {
            Events.Add("tick");
            if (FailHud)
                throw new InvalidOperationException();
        }

        protected override void DisposeHud() => Events.Add("dispose");

        protected override void ReportHudError(Exception error) => Events.Add("hud error");

        protected override void ReportExitError(Exception error) => Events.Add("exit error");
    }

    private sealed class RecordingHost(SavedReplayPlaybackHarness storage, Runtime owner)
        : FullRunReplayHostCoordinator<object, PvpReplayPayload>(
            storage.Catalog,
            storage.Gate,
            owner
        )
    {
        public bool FailRelease;
        public TaskCompletionSource Leaving { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowLeave { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override FullRunMessageMetadata InspectMessage(byte[] bytes) => Inspect(bytes);

        private Task Log(string entry)
        {
            owner.Events.Add(entry);
            return Task.CompletedTask;
        }

        protected override Task BootstrapAsync(FullRunReplayRecord run)
        {
            owner.Lobby = false;
            return Log("bootstrap");
        }

        protected override object SnapshotCards()
        {
            owner.Events.Add("snapshot");
            return new object();
        }

        protected override Task ApplyFrameAsync(byte[] bytes, bool setup, bool fastForward) =>
            Log($"{(fastForward ? "fold" : setup ? "setup" : "live")} {bytes[0]}");

        protected override Task ReconcileAsync(object previous, bool reset) =>
            Log(reset ? "refresh" : "reconcile");

        protected override Task ResetBoardAsync() => Log("reset");

        protected override PvpReplayPayload DecodeCombat(PvpReplayPayload payload)
        {
            owner.Events.Add("decode");
            return payload;
        }

        protected override Task PrepareOpponentAsync(
            PvpBattleManifest manifest,
            PvpReplayPayload sequence,
            ReplayPlaybackLogOperation outcome
        ) => Log("opponent");

        protected override Task InjectAndWaitAsync(
            PvpBattleManifest manifest,
            PvpReplayPayload sequence,
            ReplayPlaybackLogOperation outcome,
            CancellationToken ct
        )
        {
            owner.Events.Add("inject");
            return Task.Delay(Timeout.Infinite, ct);
        }

        protected override Task LeaveCombatAsync()
        {
            owner.Events.Add("leave");
            Leaving.SetResult();
            return AllowLeave.Task;
        }

        protected override void CleanupCombat(string battleId) =>
            owner.Events.Add("cleanup " + battleId);

        protected override void ReleaseScene()
        {
            owner.Events.Add("release");
            if (FailRelease)
                throw new InvalidOperationException();
        }

        protected override void ClearContext() => owner.Events.Add("forget");
    }
}
