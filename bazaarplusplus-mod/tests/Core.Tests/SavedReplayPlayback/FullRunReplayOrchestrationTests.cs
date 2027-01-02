using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatStatusBar;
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
    [InlineData(FullRunReplayPhase.PlayingPve, true)]
    [InlineData(FullRunReplayPhase.Starting, false)]
    [InlineData(FullRunReplayPhase.Stepping, true)]
    [InlineData(FullRunReplayPhase.Idle, false)]
    [InlineData(FullRunReplayPhase.Exiting, false)]
    public void SceneLossExitsOwnedScenes(FullRunReplayPhase phase, bool exit) =>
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
        using var runtime = new Runtime(storage, new Store(read));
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
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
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
        using var runtime = new Runtime(storage, new Store());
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
                new(15, [15], new(FullRunMessageKind.CombatSim)),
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
            ["clear", "snapshot", "reset", "fold 2", "fold 3", "fold 4", "fold 6", "reconcile"],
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
    [InlineData(false, false, 0, true)]
    [InlineData(true, false, 0, false)]
    [InlineData(false, true, 0, false)]
    [InlineData(false, false, 3, false)]
    [InlineData(false, false, 1, false)]
    public void StashWaitsForBothBoardAndChoiceAnimations(
        bool moving,
        bool hiding,
        int choices,
        bool ready
    ) => Assert.Equal(ready, FullRunReplayBoard.IsStorageReady(moving, hiding, choices));

    [Theory]
    [InlineData("next")]
    [InlineData("rewind")]
    [InlineData("exit")]
    public async Task CompletedTimerSurvivesCleanupAndBoardRestorationUntilNavigation(string action)
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        var session = runtime.Playback;
        Assert.True(await session.StartAsync(MonsterRun()));
        await session.StepNextAsync();
        runtime.Host.FinishNaturally = true;
        runtime.Host.AllowLeave.SetResult();
        await session.StepNextAsync();
        var status = runtime.Host.Status;
        Assert.Contains("cleanup run-pve01", runtime.Events);
        Assert.Contains("reset", runtime.Events);
        Assert.Equal(FullRunReplayPhase.Ready, session.Snapshot.Phase);
        Assert.Equal(TimeSpan.FromMilliseconds(100), status.LastCombatLogicalElapsed);
        Assert.Equal("0:00.10", status.GetDisplayedTimeText());

        if (action == "next")
            await session.StepNextAsync();
        else if (action == "rewind")
            await session.JumpToStepAsync(session.Snapshot.CurrentIndex - 1);
        else
            await runtime.Exit();
        Assert.False(status.HasCompletedCombatPlayback);
        Assert.Equal(TimeSpan.Zero, status.LastCombatLogicalElapsed);
        Assert.Equal("0:00.00", status.GetDisplayedTimeText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausedSkipAndExitResumeBeforeNativeCancellation(bool exit)
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        var session = runtime.Playback;
        Assert.True(await session.StartAsync(MonsterRun()));
        await session.StepNextAsync();
        var play = session.StepNextAsync();
        var status = runtime.Host.Status;
        Assert.True(status.SetCombatPaused(true));
        var navigation = exit ? runtime.Exit() : session.StepNextAsync();
        await runtime.Host.Leaving.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(runtime.Host.PausedOnLeave);
        Assert.False(status.IsCombatPaused);
        runtime.Host.AllowLeave.SetResult();
        await Task.WhenAll(play, navigation);
        Assert.False(status.IsCombatPlaybackActive);
        Assert.Equal(0, status.ProcessedCombatFrames);
        Assert.Equal("0:00.00", status.GetDisplayedTimeText());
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
        runtime.Host.StorageOpen = true;
        runtime.Events.Clear();
        var playing = runtime.Playback.StepNextAsync();
        await runtime.Host.Injected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["clear", "close stash", "decode", "opponent", "inject"], runtime.Events);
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
        Assert.Equal(["cleanup battle", "clear"], runtime.Events.Skip(6).Take(2));
        if (exit)
        {
            Assert.DoesNotContain("reset", runtime.Events);
            Assert.Equal(
                ["clear", "release", "forget", "clear", "dispose"],
                runtime.Events.Skip(8)
            );
            Assert.False(runtime.Active);
        }
        else
        {
            Assert.Contains("reset", runtime.Events);
            Assert.Equal(["fold 20", "reconcile"], runtime.Events.TakeLast(2));
            Assert.Single(runtime.Events, e => e == "reset");
            Assert.Equal(8, runtime.Playback.Snapshot.CurrentIndex);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void SkipOrExitDuringTheCombatReadKeepsTheLeaseAndStillCleansUp(
        bool exit,
        bool decodeOffThread
    )
    {
        using var storage = new SavedReplayPlaybackHarness();
        storage.Save("battle");
        using var runtime = new Runtime(storage, new Store());
        runtime.Host.DecodeOffThread = decodeOffThread;
        using var context = new ReplayTestContext(alwaysQueue: true);
        Finish(context, runtime.Start());
        Finish(context, StepToPvpAsync(runtime.Playback));
        runtime.Events.Clear();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        storage.BeforeCatalogRead = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        var playing = runtime.Playback.StepNextAsync();
        Task navigation;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(playing.IsCompleted);
            Assert.Equal(FullRunReplayPhase.PlayingPvp, runtime.Playback.Snapshot.Phase);
            navigation = exit ? runtime.Exit() : runtime.Playback.StepNextAsync();
            Assert.False(navigation.IsCompleted);
            Assert.False(storage.LeaseIsFree());
            Assert.Equal(["clear"], runtime.Events);
        }
        finally
        {
            release.Set();
        }
        runtime.Host.AllowLeave.SetResult();
        Finish(context, Task.WhenAll(playing, navigation));

        Assert.True(storage.LeaseIsFree());
        Assert.DoesNotContain("opponent", runtime.Events);
        Assert.DoesNotContain("inject", runtime.Events);
        Assert.Equal(
            ["leave", "cleanup battle"],
            runtime.Events.Where(e => e is "leave" or "cleanup battle")
        );
        Assert.DoesNotContain("reset", runtime.Events);
        Assert.Equal(exit, runtime.Events.Contains("release"));
        Assert.Equal(exit, !runtime.Active);
        if (!exit)
        {
            Assert.Equal(FullRunReplayPhase.Ready, runtime.Playback.Snapshot.Phase);
            Assert.Equal(8, runtime.Playback.Snapshot.CurrentIndex);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AbandonedCombatReadReleasesTheGateWithoutPumpingTheHost(bool dispose)
    {
        using var storage = new SavedReplayPlaybackHarness();
        storage.Save("battle");
        using var runtime = new Runtime(storage, new Store());
        using var context = new ReplayTestContext(alwaysQueue: true);
        Finish(context, runtime.Start());
        Finish(context, StepToPvpAsync(runtime.Playback));
        var step = runtime.Playback.Snapshot.CurrentStep!;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        storage.BeforeCatalogRead = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };

        // Session exit normally waits for combat. Also exercise scene teardown directly
        // with a read that does not hold the session's navigation gate.
        var playing = dispose
            ? runtime.Playback.StepNextAsync()
            : runtime.Host.PlayPvpCombatAsync(step, step.PvpBattle!, default);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            if (dispose)
                runtime.Dispose();
            else
                Finish(context, runtime.Exit());
            Assert.False(storage.LeaseIsFree());
        }
        finally
        {
            release.Set();
        }

        // No Host continuation runs between unblocking the catalog and acquiring maintenance.
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var maintenance = storage.Gate.AcquireMaintenance(timeout.Token);
            Assert.False(playing.IsCompleted);
        }
        finally
        {
            // Drain late work to release the session guard. It must not enter the adapter.
            runtime.Host.AllowLeave.SetResult();
            Finish(context, playing);
            context.Drain();
        }
        Assert.False(runtime.Active);
        Assert.DoesNotContain("decode", runtime.Events);
        Assert.DoesNotContain("inject", runtime.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CombatReadLeavesTheHostThreadAndPlaybackResumesOnIt(bool decodeOffThread)
    {
        using var storage = new SavedReplayPlaybackHarness();
        storage.Save("battle");
        using var runtime = new Runtime(storage, new Store());
        runtime.Host.DecodeOffThread = decodeOffThread;
        runtime.Host.FinishNaturally = true;
        runtime.Host.AllowLeave.SetResult();
        using var context = new ReplayTestContext(alwaysQueue: true);
        var hostThread = Environment.CurrentManagedThreadId;
        Finish(context, runtime.Start());
        Finish(context, StepToPvpAsync(runtime.Playback));
        var readThread = 0;
        storage.BeforeCatalogRead = () => readThread = Environment.CurrentManagedThreadId;

        Finish(context, runtime.Playback.StepNextAsync());

        Assert.NotEqual(hostThread, readThread);
        // The IL2CPP host's serializer has to stay on the host thread even though its read moved.
        Assert.Equal(decodeOffThread, runtime.Host.DecodeThread != hostThread);
        Assert.Equal(hostThread, runtime.Host.OpponentThread);
        Assert.Equal(hostThread, runtime.Host.InjectThread);
        Assert.Equal(hostThread, runtime.Host.CleanupThread);
        Assert.True(storage.LeaseIsFree());
    }

    [Fact]
    public void AFailedCombatReadReleasesTheLeaseAndLeavesNextUsable()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        using var context = new ReplayTestContext(alwaysQueue: true);
        Finish(context, runtime.Start());
        Finish(context, StepToPvpAsync(runtime.Playback));
        Finish(context, runtime.Playback.StepNextAsync());
        Assert.True(storage.LeaseIsFree());
        Assert.Equal(FullRunReplayPhase.Ready, runtime.Playback.Snapshot.Phase);
        Assert.Equal(FullRunReplayStatusCode.MissingBattle, runtime.Playback.Snapshot.Status?.Code);
        Finish(context, runtime.Playback.StepNextAsync());
        Assert.Equal(8, runtime.Playback.Snapshot.CurrentIndex);
    }

    [Theory]
    [InlineData("lobby")]
    [InlineData("saved replay")]
    [InlineData("exit")]
    public void AStartThatLosesTheLobbyWhileItsTimelineBuildsNeverEntersTheScene(string change)
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        using var context = new ReplayTestContext(alwaysQueue: true);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        runtime.Host.DecodeOffThread = true;
        runtime.Host.BeforeInspect = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        var start = runtime.Start();
        var exit = Task.CompletedTask;
        try
        {
            // The record read posts first. Its continuation starts the build.
            context.WaitForPost();
            context.Drain();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Assert.True(runtime.Active);
            runtime.Lobby = change != "lobby";
            runtime.SavedSession = change == "saved replay";
            if (change == "exit")
                exit = runtime.Exit();
        }
        finally
        {
            release.Set();
        }
        if (change == "exit")
            Assert.ThrowsAny<OperationCanceledException>(() => context.Finish(start));
        else
            Assert.False(context.Finish(start));
        Finish(context, exit);
        Assert.DoesNotContain("bootstrap", runtime.Events);
        Assert.False(runtime.Active);
        Assert.Equal(FullRunReplayPhase.Idle, runtime.Playback.Snapshot.Phase);
        Assert.Empty(storage.LogLines("combat_replay.full_run.faulted"));

        (runtime.Lobby, runtime.SavedSession, runtime.Host.BeforeInspect) = (true, false, null);
        Assert.True(context.Finish(runtime.Start()));
    }

    [Fact]
    public async Task BoardRestoreReportsItsPhasesAndTheMessagesItAppliedAgain()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        Assert.True(await runtime.Start());
        var timeline = FullRunReplayTimelineBuilder.Build(Run(), Inspect);
        await runtime.Host.ResetToStepAsync(timeline, 1, default);
        var line = Assert.Single(storage.LogLines("combat_replay.full_run.board_restored"));
        foreach (
            var field in new[]
            {
                "step=1",
                "messages=4",
                "reset_ms=",
                "decode_ms=",
                "apply_ms=",
                "flush_ms=",
            }
        )
            Assert.Contains(field, line);
    }

    private static void Finish(ReplayTestContext context, Task task) =>
        context.Finish(AsResult(task));

    private static async Task<bool> AsResult(Task task)
    {
        await task;
        return true;
    }

    [Fact]
    public async Task StashPreviewKeepsConsecutiveSellsVisibleAndRechecksManualClose()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        var run = Run() with
        {
            Events =
            [
                Msg(4),
                Cmd(5, "SendSellCard", """{"cardId":"dust"}"""),
                Msg(6),
                Cmd(7, "SendSellCard", """{"cardId":"tool"}"""),
                Msg(8),
                Cmd(9, "SendSellCard", """{"cardId":"board"}"""),
                Msg(10),
            ],
        };
        Assert.True(await runtime.Playback.StartAsync(run));
        Assert.True(runtime.Host.StorageOpen);
        runtime.Events.Clear();
        runtime.Host.StorageOpen = false;
        await runtime.Playback.StepNextAsync();
        Assert.Equal(["clear", "open stash", "live 6"], runtime.Events);
        Assert.True(runtime.Host.StorageOpen);
        await runtime.Playback.StepNextAsync();
        Assert.False(runtime.Host.StorageOpen);
        Assert.Equal(["open stash", "close stash"], runtime.Events.Where(e => e.EndsWith("stash")));
    }

    [Fact]
    public async Task OnlySingleMovesFromStashOpenItAndNavigationClosesIt()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        Assert.True(await runtime.Start());
        var session = runtime.Playback;
        await session.StepNextAsync();
        Assert.True(runtime.Host.StorageOpen);
        var move = session.Snapshot.UpcomingStep!;
        await runtime.Host.SyncStorageAsync(move with { ActionCount = 2 });
        Assert.False(runtime.Host.StorageOpen);
        await runtime.Host.SyncStorageAsync(
            move with
            {
                TargetInstanceId = "board",
                TargetSection = "Stash",
            }
        );
        Assert.False(runtime.Host.StorageOpen);
        await runtime.Host.SyncStorageAsync(move);
        runtime.Events.Clear();
        await session.JumpToStepAsync(session.Snapshot.CurrentIndex - 1);
        Assert.False(runtime.Host.StorageOpen);
        Assert.Equal(["clear", "close stash", "snapshot", "reset"], runtime.Events.Take(4));
        await session.StepNextAsync();
        runtime.Events.Clear();
        await session.JumpToDayAsync(2);
        Assert.Equal(["clear", "close stash", "snapshot"], runtime.Events.Take(3));
        Assert.False(runtime.Host.StorageOpen);
        runtime.Host.StorageOpen = true;
        runtime.Events.Clear();
        await runtime.Exit();
        Assert.Equal(["clear", "close stash", "release"], runtime.Events.Take(3));
    }

    [Fact]
    public async Task SkippingMonsterCombatWaitsForCleanupWithoutCreatingAPvpOpponent()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        var session = runtime.Playback;
        Assert.True(await session.StartAsync(MonsterRun()));
        await session.StepNextAsync();
        runtime.Host.StorageOpen = true;
        runtime.Events.Clear();
        var play = session.StepNextAsync();
        Assert.Equal(FullRunReplayPhase.PlayingPve, session.Snapshot.Phase);
        Assert.Equal("Skip ▶", FullRunReplayHudText.FormatNextButton(session.Snapshot, false));
        Assert.True(session.Snapshot.CanStepNext);
        Assert.Equal(["clear", "close stash", "monster", "inject"], runtime.Events);
        var skip = session.StepNextAsync();
        await runtime.Host.Leaving.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(skip.IsCompleted);
        Assert.False(storage.LeaseIsFree());
        runtime.Host.AllowLeave.SetResult();
        await Task.WhenAll(play, skip);
        Assert.True(storage.LeaseIsFree());
        Assert.Equal("Loot", session.Snapshot.CurrentStep!.StateName);
        Assert.Contains("cleanup run-pve01", runtime.Events);
        Assert.Contains("reset", runtime.Events);
        Assert.DoesNotContain("opponent", runtime.Events);
        Assert.Equal(["fold 16", "reconcile"], runtime.Events.TakeLast(2));
    }

    private sealed class Store(
        ManualResetEventSlim? read = null,
        ManualResetEventSlim? second = null
    ) : IFullRunReplayStore
    {
        public FullRunReplayRecord LoadFullRunReplay(string runId)
        {
            (runId == "second" ? second : read)?.Wait(TimeSpan.FromSeconds(5));
            return Run();
        }
    }

    private sealed class HighlightLog : IFullRunReplayHighlight
    {
        public List<string> Events { get; } = [];

        public bool IsVisible(FullRunReplayTargetHint hint) => false;

        public bool UpdateHint(FullRunReplayTargetHint? hint) => false;

        public void Clear() => Events.Add("clear");
    }

    private sealed class Runtime : FullRunReplayRuntimeController
    {
        public Runtime(SavedReplayPlaybackHarness storage, Store store)
            : base(store, new HighlightLog())
        {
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
        public FullRunReplayLifecycle Hooks => Lifecycle;
        protected override FullRunReplaySession Session { get; }
        protected override bool InLobby => Lobby;
        protected override bool GameSceneLoaded => GameLoaded;
        protected override bool SavedReplayAllowsStart => !SavedSession;

        public Task<bool> Start(string runId = "run") => StartReplayAsync(runId);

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

    private sealed class PauseControl : ICombatPauseControl
    {
        public bool IsAvailable => true;

        public bool TrySetPaused(bool paused, out bool isPaused)
        {
            isPaused = paused;
            return true;
        }
    }

    private sealed class RecordingHost(SavedReplayPlaybackHarness storage, Runtime owner)
        : FullRunReplayHostCoordinator<object, PvpReplayPayload>(
            storage.Catalog,
            storage.Gate,
            owner.Hooks
        )
    {
        public CombatStatusBarState Status { get; } = new(new PauseControl());
        protected override CombatStatusBarState CombatStatus => Status;
        public bool FinishNaturally;
        public bool PausedOnLeave;
        public TaskCompletionSource? Release;
        public readonly TaskCompletionSource Releasing = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        public bool PauseBootstrap;
        public bool Cold;
        public int Decodes;
        public bool FailRelease;
        public bool StorageOpen;
        private bool _finished;

        protected override Task FinishRunAsync()
        {
            _finished = true;
            return Log("finish");
        }

        protected override void RestoreOpponentUi()
        {
            if (_finished)
                owner.Events.Add("restore");
            _finished = false;
        }

        protected override bool IsInStash(string instanceId) => instanceId is "tool" or "dust";

        protected override Task SetStorageOpenAsync(bool open)
        {
            if (StorageOpen == open)
                return Task.CompletedTask;
            StorageOpen = open;
            return Log(open ? "open stash" : "close stash");
        }

        public TaskCompletionSource Leaving { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowLeave { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Injected { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool DecodeOffThread;
        public Action? BeforeInspect;
        public int DecodeThread;
        public int OpponentThread;
        public int InjectThread;
        public int CleanupThread;
        public override bool CanDecodeOffThread => DecodeOffThread;

        public override FullRunMessageMetadata InspectMessage(byte[] bytes)
        {
            BeforeInspect?.Invoke();
            return Inspect(bytes);
        }

        private Task Log(string entry)
        {
            owner.Events.Add(entry);
            return Task.CompletedTask;
        }

        protected override Task BootstrapAsync(FullRunReplayRecord run, CancellationToken ct)
        {
            owner.Lobby = false;
            Opening = Cold;
            return PauseBootstrap ? Task.Delay(Timeout.Infinite, ct) : Log("bootstrap");
        }

        protected override object SnapshotCards()
        {
            owner.Events.Add("snapshot");
            return new object();
        }

        protected override Task ApplyFrameAsync(
            byte[] bytes,
            bool setup,
            bool fastForward,
            FullRunReplayStep? liveStep
        ) =>
            Log(
                $"{(fastForward ? "fold" : setup ? "setup" : "live")} {TimedDecode(b => { Decodes++; return b[0]; }, bytes)}"
            );

        protected override Task ReconcileAsync(object previous, bool reset) =>
            Log(reset ? "refresh" : "reconcile");

        protected override Task ResetBoardAsync() => Log("reset");

        protected override PvpReplayPayload DecodeCombat(PvpReplayPayload payload)
        {
            DecodeThread = Environment.CurrentManagedThreadId;
            owner.Events.Add("decode");
            return payload;
        }

        protected override (PvpBattleManifest Manifest, PvpReplayPayload Sequence) DecodePveCombat(
            FullRunPveBattleRef battle
        )
        {
            owner.Events.Add("monster");
            return (
                new() { BattleId = battle.BattleId, CombatKind = "Combat" },
                new() { CombatMessageBytes = battle.CombatMessageBytes }
            );
        }

        protected override Task PrepareOpponentAsync(
            PvpBattleManifest manifest,
            PvpReplayPayload sequence,
            ReplayPlaybackLogOperation outcome
        )
        {
            OpponentThread = Environment.CurrentManagedThreadId;
            return Log("opponent");
        }

        protected override Task InjectAndWaitAsync(
            PvpBattleManifest manifest,
            PvpReplayPayload sequence,
            ReplayPlaybackLogOperation outcome,
            CancellationToken ct
        )
        {
            InjectThread = Environment.CurrentManagedThreadId;
            owner.Events.Add("inject");
            Injected.TrySetResult();
            Status.BeginCombatPlayback();
            for (var i = 0; i < 3; i++)
                Status.AdvanceCombatFrame();
            if (!FinishNaturally)
                return Task.Delay(Timeout.Infinite, ct);
            Status.EndCombatPlayback();
            return Task.CompletedTask;
        }

        protected override Task LeaveCombatAsync()
        {
            PausedOnLeave = Status.IsCombatPaused;
            owner.Events.Add("leave");
            Leaving.SetResult();
            return AllowLeave.Task;
        }

        protected override void CleanupCombat(string battleId)
        {
            CleanupThread = Environment.CurrentManagedThreadId;
            owner.Events.Add("cleanup " + battleId);
        }

        protected override Task ReleaseSceneAsync(CancellationToken ct)
        {
            owner.Events.Add("release");
            Releasing.TrySetResult();
            if (FailRelease)
                throw new InvalidOperationException();
            return Release?.Task ?? Task.CompletedTask;
        }

        protected override void ClearContext() => owner.Events.Add("forget");
    }
}
