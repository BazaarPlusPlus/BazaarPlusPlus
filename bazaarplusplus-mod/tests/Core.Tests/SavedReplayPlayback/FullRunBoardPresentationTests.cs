using BazaarPlusPlus.Game.FullRunReplay;
using Xunit;

public sealed class FullRunBoardPresentationTests
{
    [Theory]
    [InlineData(false, true, false, false, true)]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, false, true, false, true)]
    [InlineData(false, false, false, false, true)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, true, false)]
    public void SceneRollbackRespectsLobbyAndShutdown(
        bool inLobby,
        bool gameSceneLoaded,
        bool loadingSceneLoaded,
        bool shuttingDown,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            FullRunBoardPresentation.ShouldRollbackScene(
                inLobby,
                gameSceneLoaded,
                loadingSceneLoaded,
                shuttingDown
            )
        );

    private sealed class Board : IFullRunBoardPresentation<string>
    {
        public List<string> Calls { get; } = [];
        public readonly TaskCompletionSource Reveal = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        private Task Log(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }

        public bool OpeningReady => Reveal.Task.IsCompleted;
        public string CurrentState => "Loot";

        public Task ResetVisualsAsync() => Log("reset");

        public Task EnterCurrentStateAsync() => Log("loot");

        public Task WaitAsync(Func<bool> condition, TimeSpan timeout)
        {
            Calls.Add("wait");
            return Reveal.Task;
        }

        public Task RefreshHeroAsync() => Log("hero");

        public Task SyncItemsAsync(string previous) => Log("sync " + previous);

        public Task RefreshPresentationAsync() => Log("refresh");

        public Task RebuildSkillsAsync() => Log("skills");

        public void EnableInspection() => Calls.Add("inspect");
    }

    [Fact]
    public async Task RevealMustFinishBeforeRebuildAndListening()
    {
        var board = new Board();
        var task = FullRunBoardPresentation.ReconcileAsync(board, "old", true, true);
        Assert.Equal(["reset", "loot", "wait"], board.Calls);
        board.Reveal.SetResult();
        await task;
        Assert.Equal(
            ["reset", "loot", "wait", "hero", "sync old", "refresh", "skills", "inspect"],
            board.Calls
        );
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public async Task DelayedFinishChecksSessionAndPendingBeforeCallingNative(
        bool reopen,
        bool completed,
        int expected
    )
    {
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var lease = FullRunReplayGuard.Begin("same");
        try
        {
            var pending = FullRunBoardPresentation.FinishAsync(
                () => delay.Task,
                () => !completed,
                () =>
                {
                    calls++;
                    throw new InvalidOperationException();
                }
            );
            if (reopen)
            {
                lease.Dispose();
                lease = FullRunReplayGuard.Begin("same");
            }
            delay.SetResult();
            await pending;
            Assert.Equal(expected, calls);
        }
        finally
        {
            lease.Dispose();
        }
    }

    [Theory]
    [InlineData(1, "show")]
    [InlineData(2, "show,drop")]
    [InlineData(3, "show,drop,consume,wait")]
    public async Task PedestalStopsWhenItemDisappearsBetweenFrames(int destroyed, string expected)
    {
        var frame = 0;
        var calls = new List<string>();
        await FullRunReplayActionCoordinator.DropAsync(
            () => frame < destroyed,
            () => calls.Add("show"),
            () => calls.Add("drop"),
            () =>
            {
                frame++;
                return Task.CompletedTask;
            },
            () =>
            {
                calls.Add("consume");
                return true;
            },
            () =>
            {
                calls.Add("wait");
                throw new TimeoutException();
            }
        );
        Assert.Equal(expected, string.Join(",", calls));
    }

    [Fact]
    public async Task InlineBuildYieldsAndHonorsCancellationBeforeNextDecode()
    {
        using var source = new CancellationTokenSource();
        var decodes = 0;
        var yields = 0;
        var run = new BazaarPlusPlus.Game.HistoryPanel.Data.FullRunReplayRecord(
            "id",
            "Dooley",
            "Normal",
            1,
            2,
            3,
            "completed",
            [
                new(1, 17, "stream_message", MessageBytes: [17]),
                new(2, 23, "stream_message", MessageBytes: [23]),
            ],
            []
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FullRunReplayTimelineBuilder.BuildAsync(
                run,
                _ =>
                {
                    decodes++;
                    Thread.Sleep(15);
                    return new(FullRunMessageKind.GameSim);
                },
                ct =>
                {
                    yields++;
                    source.Cancel();
                    return Task.CompletedTask;
                },
                source.Token
            )
        );
        Assert.Equal(1, yields);
        Assert.Equal(1, decodes);
    }
}
