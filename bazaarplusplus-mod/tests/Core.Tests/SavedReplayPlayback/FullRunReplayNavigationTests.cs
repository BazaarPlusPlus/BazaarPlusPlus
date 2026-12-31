using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Tests.SavedReplays;
using Xunit;

public sealed partial class FullRunReplayTests
{
    [Fact]
    public async Task OldReadCannotEnterOrClearTheNewReservation()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var first = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        using var runtime = new Runtime(storage, new Store(first, second));
        var stale = runtime.Start();
        try
        {
            await runtime.Exit();
            var current = runtime.Start("second");
            first.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stale);
            Assert.True(runtime.Active);
            Assert.Empty(runtime.Events);
            Assert.False(await runtime.Start());
            second.Set();
            Assert.True(await current);
            Assert.Single(runtime.Events, e => e == "bootstrap");
        }
        finally
        {
            first.Set();
            second.Set();
        }
    }

    [Fact]
    public async Task ExitCancelsColdStartAndAwaitsReleaseWithoutTicking()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        runtime.Host.PauseBootstrap = true;
        runtime.Host.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var launch = runtime.Playback.StartAsync(Run());
        Assert.False(runtime.Lobby);
        var exit = runtime.Exit();
        try
        {
            await runtime.Host.Releasing.Task.WaitAsync(TimeSpan.FromSeconds(3));
            runtime.Tick();
            Assert.DoesNotContain("tick", runtime.Events);
            Assert.True(runtime.Active);
            Assert.False(exit.IsCompleted);
        }
        finally
        {
            runtime.Host.Release.SetResult();
        }
        Assert.False(await launch);
        await exit;
        Assert.Single(runtime.Events, e => e == "release");
        Assert.False(runtime.Active);
    }

    [Fact]
    public async Task GameSimOpeningFlushesAndRewindsReuseDecodedFramesUntilExit()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        var session = runtime.Playback;
        runtime.Host.Cold = true;
        var run = MonsterRun();
        await session.StartAsync(run);
        Assert.Single(runtime.Events, e => e == "reconcile");
        await session.JumpToStepAsync(2);
        await session.JumpToStepAsync(1);
        await session.JumpToStepAsync(0);
        Assert.Equal(3, runtime.Host.Decodes);
        await session.ExitAsync();
        await session.StartAsync(run);
        Assert.Equal(4, runtime.Host.Decodes);
    }

    [Theory]
    [InlineData("previous", 6)]
    [InlineData("day", 0)]
    [InlineData("seek", 3)]
    [InlineData("combat", 5)]
    public async Task InterruptRestoresOnlyTheChosenDestination(string command, int expected)
    {
        using var storage = new SavedReplayPlaybackHarness();
        storage.Save("battle");
        using var runtime = new Runtime(storage, new Store());
        var session = runtime.Playback;
        await runtime.Start();
        Assert.Equal([5, 7], session.Snapshot.CombatStepIndices);
        Assert.False(session.Snapshot.CanJumpToPreviousCombat);
        Assert.True(session.Snapshot.CanJumpToNextCombat);
        await session.StepToNextCombatAsync();
        Assert.Equal(5, session.Snapshot.CurrentIndex);
        await session.StepToNextCombatAsync();
        Assert.Equal(7, session.Snapshot.CurrentIndex);
        Assert.False(session.Snapshot.CanJumpToNextCombat);
        Assert.True(session.Snapshot.CanJumpToPreviousCombat);
        runtime.Events.Clear();
        var play = session.StepNextAsync();
        await runtime.Host.Injected.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var jump = command switch
        {
            "previous" => session.StepPreviousAsync(),
            "day" => session.JumpToDayAsync(1),
            "combat" => session.StepToPreviousCombatAsync(),
            _ => session.JumpToStepAsync(3),
        };
        runtime.Host.AllowLeave.TrySetResult();
        await Task.WhenAll(play, jump).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(expected, session.Snapshot.CurrentIndex);
        Assert.Single(runtime.Events, e => e == "reset");
        Assert.Single(runtime.Events, e => e == "reconcile");
        Assert.Null(session.Snapshot.Status);
        Assert.DoesNotContain("fold 18", runtime.Events);
    }

    [Fact]
    public async Task NextCombatInterruptsMonsterWithoutVisitingTheClosingStep()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        var session = runtime.Playback;
        await session.StartAsync(
            MonsterRun() with
            {
                Events =
                [
                    Msg(4),
                    Msg(14),
                    Msg(15),
                    Msg(16),
                    Cmd(17, "SendSelectEncounter"),
                    Msg(18),
                ],
            }
        );
        await session.StepToNextCombatAsync();
        var play = session.StepNextAsync();
        Assert.Equal(FullRunReplayPhase.PlayingPve, session.Snapshot.Phase);
        Assert.Equal(3, session.Snapshot.NextCombatStepIndex);
        runtime.Events.Clear();
        var jump = session.StepToNextCombatAsync();
        runtime.Host.AllowLeave.TrySetResult();
        await Task.WhenAll(play, jump).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(3, session.Snapshot.CurrentIndex);
        Assert.Single(runtime.Events, e => e == "reset");
        Assert.Equal(["fold 18", "reconcile"], runtime.Events.TakeLast(2));
    }

    [Fact]
    public async Task TerminalCombatCanSkipAndCannotReplayUntilRewind()
    {
        var host = new Host
        {
            CombatCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run() with { Events = [Msg(4), Msg(18)] });
            await session.JumpToStepAsync(1);
            var play = session.StepNextAsync();
            Assert.Null(session.Snapshot.UpcomingStep);
            Assert.True(session.Snapshot.CanStepNext);
            var skip = session.StepNextAsync();
            host.CombatCleanup.SetResult();
            await Task.WhenAll(play, skip);
            Assert.False(session.Snapshot.CanPlayPvp);
            Assert.False(session.Snapshot.CanStepNext);
            Assert.True(session.Snapshot.HasCompletedCurrentCombat);
            await session.StepPreviousAsync();
            await session.StepToNextCombatAsync();
            Assert.True(session.Snapshot.CanPlayPvp);
        }
        finally
        {
            host.CombatCleanup.TrySetResult();
            await session.ExitAsync();
        }
    }

    [Theory]
    [InlineData("Loot", "拾取", "LOOT", FullRunReplayActionTag.Loot)]
    [InlineData("LevelUp", "拾取", "LOOT", FullRunReplayActionTag.Loot)]
    [InlineData("Encounter", "买", "BUY", FullRunReplayActionTag.Buy)]
    public void ItemUsesStateBeforeReplyTransition(
        string state,
        string zh,
        string en,
        FullRunReplayActionTag tag
    )
    {
        var run = Run() with
        {
            Events = [Msg(4), Cmd(5, "SendSelectItem", """{"id":"opal"}"""), Msg(6)],
        };
        var step = FullRunReplayTimelineBuilder
            .Build(
                run,
                b => new(FullRunMessageKind.GameSim, StateName: b[0] == 4 ? state : "Choice")
            )
            .Steps[1];
        Assert.Equal(
            new FullRunReplayActionBadge(tag, zh),
            FullRunReplayTargetHint.From(step, true)?.Badge
        );
        Assert.Equal(en, FullRunReplayTargetHint.From(step, false)?.Label);
    }

    [Fact]
    public async Task FailedCombatDoesNotLeakNativeDetailsIntoChinesePreview()
    {
        var session = new FullRunReplaySession(
            new Host { PvpError = new InvalidOperationException("native failure") }
        );
        try
        {
            await session.StartAsync(Run());
            await session.JumpToStepAsync(7);
            await session.StepNextAsync();
            Assert.Equal(FullRunReplayStatusCode.PvpFailed, session.Snapshot.Status?.Code);
            Assert.Equal(
                "玩家战斗回放失败",
                FullRunReplayHudText.FormatPreview(session.Snapshot, true)
            );
            Assert.Equal(
                "PvP playback failed. native failure",
                FullRunReplayHudText.FormatPreview(session.Snapshot, false)
            );
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Fact]
    public void DelayedCallbackCannotCrossReplayGenerations()
    {
        long old;
        using (FullRunReplayGuard.Begin("same"))
            old = FullRunReplayGuard.SessionGeneration;
        Assert.False(FullRunReplayGuard.IsCurrent(old));
        using var next = FullRunReplayGuard.Begin("same");
        Assert.False(FullRunReplayGuard.IsCurrent(old));
        Assert.True(FullRunReplayGuard.IsCurrent(FullRunReplayGuard.SessionGeneration));
    }
}
