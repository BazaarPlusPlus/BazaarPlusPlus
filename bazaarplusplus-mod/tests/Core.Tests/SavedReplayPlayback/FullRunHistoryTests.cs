using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.HistoryPanel.AccountLink;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Tests.SavedReplays;
using Xunit;

public sealed class FullRunHistoryTests
{
    [Theory]
    [InlineData(false, true, "")]
    [InlineData(true, false, "")]
    [InlineData(true, true, "reject")]
    [InlineData(true, true, "throw")]
    [InlineData(true, true, "cancel")]
    [InlineData(true, true, "outside")]
    [InlineData(true, true, "exit")]
    public async Task Launch_requires_a_record_and_host_and_preserves_return(
        bool recorded,
        bool available,
        string outcome
    )
    {
        using var harness = new SavedReplayPlaybackHarness();
        var run = new HistoryRunRecord(
            "selected",
            "Vanessa",
            "Ranked",
            default,
            null,
            default,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            "completed"
        )
        {
            HasFullRunReplay = recorded,
        };
        Assert.Equal(
            recorded,
            HistoryPanelRows.Run(run, _ => "Vanessa", DateTimeOffset.UnixEpoch).HasFullRunReplay
        );
        var state = new HistoryPanelState { RunPage = new([run], default, default, 1, 1) };
        var calls = new List<string>();
        var launch = new TaskCompletionSource<bool>();
        var deps = new HistoryPanelDependencies(
            harness.Services.RunContext,
            null!,
            null!,
            null,
            null,
            null,
            new BazaarDbAccountLinkStore(_ => false, _ => { }),
            () => 0,
            () => null
        )
        {
            LaunchFullRunReplay = available
                ? id =>
                {
                    calls.Add(id);
                    return launch.Task;
                }
                : null,
        };
        var lobby = true;
        var refreshes = 0;
        using var coordinator = new HistoryPanelCoordinator(
            state,
            deps,
            () => refreshes++,
            () => { },
            new(
                () => calls.Add("hide"),
                () => calls.Add("show"),
                () => harness.Playback,
                () => lobby
            )
        );
        lobby = false;
        Assert.False(await coordinator.TryReplaySelectedRunAsync());
        lobby = true;
        state.DeletingRunId = run.RunId;
        Assert.False(await coordinator.TryReplaySelectedRunAsync());
        state.DeletingRunId = null;
        var start = coordinator.TryReplaySelectedRunAsync();
        coordinator.TickHidden();
        if (!recorded || !available)
        {
            Assert.False(await start);
            Assert.Empty(calls);
            return;
        }
        Assert.Equal(["hide", "selected"], calls);
        Assert.False(await coordinator.TryReplaySelectedRunAsync());
        if (outcome == "exit")
        {
            using (FullRunReplayGuard.Begin(run.RunId))
            {
                launch.SetResult(true);
                Assert.True(await start);
                coordinator.TickHidden();
                Assert.Equal(["hide", "selected"], calls);
            }
            coordinator.TickHidden();
        }
        else if (outcome is "cancel" or "outside")
        {
            lobby = false;
            if (outcome == "cancel")
                launch.SetCanceled();
            else
                launch.SetResult(false);
            Assert.False(await start);
            coordinator.TickHidden();
            Assert.True(coordinator.ReplayReturnPending);
            Assert.Equal(["hide", "selected"], calls);
            Assert.Equal(outcome == "cancel", string.IsNullOrWhiteSpace(state.StatusMessage));
            lobby = true;
            coordinator.TickHidden();
        }
        else
        {
            if (outcome == "throw")
                launch.SetException(new InvalidOperationException("failed"));
            else
                launch.SetResult(false);
            Assert.False(await start);
            Assert.False(coordinator.ReplayReturnPending);
            Assert.False(string.IsNullOrWhiteSpace(state.StatusMessage));
            Assert.Equal(1, refreshes);
            coordinator.TickHidden();
        }
        Assert.Equal(["hide", "selected", "show"], calls);
    }
}
