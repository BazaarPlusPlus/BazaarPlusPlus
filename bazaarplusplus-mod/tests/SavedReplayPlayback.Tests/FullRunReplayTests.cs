using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using Xunit;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

public sealed class FullRunReplayTests
{
    private static FullRunStreamEventRecord Cmd(int seq, string command, string? args = null) =>
        new(seq, seq, "stream_command", command, seq, args);

    private static FullRunStreamEventRecord Msg(byte seq, int? reply = null) =>
        new(seq, seq, "stream_message", MessageBytes: [seq], RespondsToCommand: reply);

    private static FullRunReplayRecord Run() =>
        new(
            "run",
            "Vanessa",
            "Ranked",
            2,
            1,
            0,
            "completed",
            [
                Cmd(1, "SendInitializeRun"),
                Msg(2, 1),
                Msg(3),
                Msg(4),
                Cmd(5, "SendSelectEncounter", """{"id":"forge"}"""),
                Msg(6, 5),
                Cmd(
                    7,
                    "SendMoveItem",
                    """{"instanceId":"tool","targetSection":"Hand","desiredSockets":["Socket_3"]}"""
                ),
                Msg(8),
                Cmd(9, "SendSellCard", """{"cardId":"dust"}"""),
                Msg(10, 9),
                Cmd(11, "SendSelectItem", """{"instanceId":"dagger"}"""),
                Msg(12),
                Cmd(13, "SendExitCurrentState"),
                Msg(14),
                new(
                    15,
                    15,
                    "pve_combat_recorded",
                    PayloadJson: """{"day":1,"hour":2,"encounter_id":"wolf","winner":"Player","loser":"Opponent","frame_count":284,"gold_thresholds_hit":2,"xp_thresholds_hit":1}"""
                ),
                Msg(16, 13),
                Cmd(17, "SendExitCurrentState"),
                Msg(18),
                new(19, 19, "pvp_combat_recorded"),
                Msg(20, 17),
                Msg(21),
            ],
            [
                new("wrong", 1, 3, "Other", null, "loss", "missing"),
                new("battle", 1, 6, "yeshello", "Jules", "win", "ready"),
            ]
        );

    private static FullRunMessageMetadata Inspect(byte[] bytes) =>
        bytes[0] switch
        {
            2 => new(FullRunMessageKind.RunInitialized),
            3 => new(FullRunMessageKind.GameStateSync, 1, 1),
            4 => new(FullRunMessageKind.GameSim, StateName: "Choice"),
            6 => new(FullRunMessageKind.GameSim, StateName: "Encounter"),
            14 => new(FullRunMessageKind.GameSim, 1, 2, "Combat", "wolf"),
            16 => new(FullRunMessageKind.GameSim, StateName: "Loot"),
            18 => new(FullRunMessageKind.GameSim, 1, 6, "PVPCombat"),
            20 => new(FullRunMessageKind.GameSim, 2, 1, "Choice"),
            21 => new(FullRunMessageKind.GameSim, StateName: "EndRunVictory"),
            _ => default,
        };

    [Fact]
    public void GroupsOpeningAndCommandsAndFormatsTargets()
    {
        var hint = new FullRunReviewHint(1, 1, "top", "shop", "Forge", 0.05);
        var steps = FullRunReplayTimelineBuilder.Build(Run(), Inspect, [hint]).Steps;
        Assert.Equal(
            new[]
            {
                Setup,
                SelectEncounter,
                MoveItem,
                SellCard,
                SelectItem,
                PveCombat,
                ServerUpdate,
                PvpCombat,
                ServerUpdate,
                EndRun,
            },
            steps.Select(s => s.Kind)
        );
        Assert.Equal(new long[] { 2, 3, 4 }, steps[0].Messages.Select(m => m.Seq));
        Assert.Equal("遭遇选择", steps[0].FormatStateLabel(true));
        Assert.Equal("Choose encounter", steps[0].FormatStateLabel(false));
        Assert.Equal("forge", steps[1].TargetInstanceId);
        Assert.Equal(hint, steps[1].ReviewHint);
        Assert.Equal("选择遭遇：炽热锻炉", steps[1].FormatUpcomingAction(true, _ => "炽热锻炉"));
        Assert.Equal("tool", steps[2].TargetInstanceId);
        Assert.Equal("Socket_3", Assert.Single(steps[2].DesiredSockets));
        Assert.Equal("移至棋盘", steps[2].FormatUpcomingAction(true));
        Assert.Equal("dust", steps[3].TargetInstanceId);
        Assert.Equal("Sell: Dust", steps[3].FormatUpcomingAction(false, _ => "Dust"));
        Assert.Equal("Buy: Dagger", steps[4].FormatUpcomingAction(false, _ => "Dagger"));
        Assert.Equal("Encounter", steps[3].StateName);
        Assert.Equal(1, steps[3].Day);
        Assert.Equal(1, steps[3].Hour);
        Assert.False(steps[2].IsDecisionStep);
        Assert.False(steps[3].IsDecisionStep);
        Assert.All(steps.Where(s => s.Index is not (2 or 3)), s => Assert.True(s.IsDecisionStep));
        Assert.Equal(
            new FullRunPveSummary("wolf", 1, 2, "Player", "Opponent", 284, 2, 1),
            steps[5].PveSummary
        );
        Assert.Equal("野怪战斗：胜 · 14.2s", steps[5].FormatUpcomingAction(true));
        Assert.Equal("battle", steps[7].PvpBattle!.BattleId);
        Assert.Equal("PvP: vs yeshello (Jules) · Win", steps[7].FormatUpcomingAction(false));
        Assert.Equal("胜利完结", steps[9].FormatStateLabel(true));
    }

    [Fact]
    public void ExplicitRepliesOverrideAdjacencyAndMissingMetadataIsAllowed()
    {
        var run = Run() with
        {
            Events =
            [
                Cmd(1, "SendInitializeRun"),
                Msg(2),
                Cmd(3, "SendReRollSelection"),
                Cmd(4, "SendSelectSkill"),
                Msg(5, 3),
                Msg(6),
                Msg(7, 999),
            ],
        };
        var steps = FullRunReplayTimelineBuilder.Build(run).Steps;
        Assert.Equal(5, Assert.Single(steps[1].Messages).Seq);
        Assert.Equal("刷新商店", steps[1].FormatUpcomingAction(true));
        Assert.Equal(6, Assert.Single(steps[2].Messages).Seq);
        Assert.Equal(ServerUpdate, steps[3].Kind);
        Assert.False(steps[3].IsDecisionStep);
    }

    [Fact]
    public void TransitionMakesMoveADecisionAndDriftedHourStillFindsBattle()
    {
        var run = Run() with { Battles = [Run().Battles[0]] };
        var steps = FullRunReplayTimelineBuilder
            .Build(run, b => b[0] == 8 ? new(HasStateTransition: true) : Inspect(b))
            .Steps;
        Assert.True(steps[2].IsDecisionStep);
        Assert.Equal("wrong", steps[7].PvpBattle!.BattleId);
        Assert.False(steps[7].PvpBattle!.HasLocalPayload);
    }

    [Fact]
    public async Task NavigationAppliesInterveningFramesAndResetsBackward()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        var phases = new List<FullRunReplayPhase>();
        session.SnapshotChanged += s => phases.Add(s.Phase);
        try
        {
            Assert.True(await session.StartAsync(Run()));
            Assert.Equal("run", FullRunReplayGuard.ActiveRunId);
            Assert.Equal(0, session.Snapshot.CurrentIndex);
            Assert.False(session.Snapshot.CanStepPrev);
            Assert.True(session.Snapshot.CanStepNextDay);
            Assert.Equal("forge", session.Snapshot.HighlightInstanceId);
            await session.StepNextAsync();
            Assert.Equal(MoveItem, session.Snapshot.UpcomingStep!.Kind);
            Assert.Equal("tool", session.Snapshot.HighlightInstanceId);
            await session.StepNextDecisionAsync();
            Assert.Equal(new[] { (1, false), (2, true), (3, true), (4, false) }, host.Applied);
            await session.StepNextDayAsync();
            Assert.Equal(8, session.Snapshot.CurrentIndex);
            Assert.False(session.Snapshot.CanStepNextDay);
            await session.StepPreviousAsync();
            Assert.True(session.Snapshot.CanPlayPvp);
            await session.PlayCurrentPvpAsync();
            Assert.Equal("battle", host.Played);
            await session.RestartAsync();
            Assert.Equal(new[] { 7, 0 }, host.Resets);
            Assert.Equal(0, session.Snapshot.CurrentIndex);
        }
        finally
        {
            await session.ExitAsync();
        }
        Assert.Contains(FullRunReplayPhase.PlayingPvp, phases);
        Assert.Contains(FullRunReplayPhase.Exiting, phases);
        Assert.Equal(FullRunReplayPhase.Idle, session.Snapshot.Phase);
        Assert.False(FullRunReplayGuard.IsActive);
    }

    [Fact]
    public async Task DuplicateClicksAreDroppedButExitWaitsForStep()
    {
        var host = new Host { Pause = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var session = new FullRunReplaySession(host);
        await session.StartAsync(Run());
        var step = session.StepNextAsync();
        await session.StepNextAsync();
        await session.RestartAsync();
        var exit = session.ExitAsync();
        Assert.False(exit.IsCompleted);
        Assert.Equal(FullRunReplayPhase.Stepping, session.Snapshot.Phase);
        host.Pause.SetResult();
        await Task.WhenAll(step, exit);
        Assert.Single(host.Applied);
        Assert.Empty(host.Resets);
        Assert.False(FullRunReplayGuard.IsActive);
    }

    [Fact]
    public async Task FailedStartAndThrowingExitBothReleaseGuard()
    {
        var host = new Host { StartSuccess = false };
        var session = new FullRunReplaySession(host);
        Assert.False(await session.StartAsync(Run()));
        Assert.Equal(FullRunReplayPhase.Faulted, session.Snapshot.Phase);
        Assert.False(FullRunReplayGuard.IsActive);
        Assert.Equal(1, host.Exits);
        host.StartSuccess = true;
        Assert.True(await session.StartAsync(Run()));
        host.FailExit = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExitAsync());
        Assert.False(FullRunReplayGuard.IsActive);
    }

    [Theory]
    [InlineData("ReestablishSession")]
    [InlineData("SendSelectEncounter")]
    [InlineData(null)]
    public void SetupStartsAtFirstRecordedFrames(string? command)
    {
        var events = new List<FullRunStreamEventRecord>
        {
            Msg(3),
            Msg(4),
            Cmd(5, "ReestablishSession"),
            Msg(6),
        };
        if (command != null)
            events.Insert(0, Cmd(1, command));
        var steps = FullRunReplayTimelineBuilder
            .Build(Run() with { Events = events }, Inspect)
            .Steps;
        Assert.Equal(2, steps.Count);
        Assert.Equal(Setup, steps[0].Kind);
        Assert.Equal(command, steps[0].Command);
        Assert.Equal(new long[] { 3, 4 }, steps[0].Messages.Select(m => m.Seq));
        Assert.Equal("ReestablishSession", steps[1].Command);
    }

    [Fact]
    public void DelayedBattleRecordDoesNotSplitAnUnlinkedCommand()
    {
        var run = Run() with
        {
            Events =
            [
                Msg(3),
                Msg(4),
                Cmd(5, "SendSelectEncounter"),
                new(6, 6, "pvp_combat_recorded"),
                Msg(8),
            ],
        };
        var steps = FullRunReplayTimelineBuilder.Build(run, Inspect).Steps;
        Assert.Equal(2, steps.Count);
        Assert.Equal(8, Assert.Single(steps[1].Messages).Seq);
    }

    [Fact]
    public void MissingHoursPreserveSuccessivePveFights()
    {
        var run = Run() with
        {
            Events =
            [
                Msg(3),
                Msg(4),
                Msg(14),
                new(15, 15, "pve_combat_recorded", PayloadJson: """{"day":1,"frame_count":40}"""),
                Msg(16),
                Msg(17),
                new(18, 18, "pve_combat_recorded", PayloadJson: """{"day":1,"frame_count":60}"""),
            ],
        };
        var steps = FullRunReplayTimelineBuilder
            .Build(run, b => b[0] == 17 ? Inspect([14]) : Inspect(b))
            .Steps;
        Assert.Equal(
            new int?[] { 40, 60 },
            steps.Where(s => s.Kind == PveCombat).Select(s => s.PveSummary?.FrameCount)
        );
    }

    [Fact]
    public void DriftedHourPrefersSameDayAndNeverTakesAnotherKnownDay()
    {
        var other = Run().Battles[1] with { Day = 2 };
        var run = Run() with { Battles = [other, Run().Battles[0]] };
        Assert.Equal(
            "wrong",
            FullRunReplayTimelineBuilder.Build(run, Inspect).Steps[7].PvpBattle?.BattleId
        );
        Assert.Null(
            FullRunReplayTimelineBuilder
                .Build(run with { Battles = [other] }, Inspect)
                .Steps[7]
                .PvpBattle
        );
    }

    [Fact]
    public async Task UnknownDayAdvancesToFirstKnownDay()
    {
        var session = new FullRunReplaySession(new Host());
        try
        {
            await session.StartAsync(Run() with { Events = [Msg(4), Msg(20)] });
            Assert.Null(session.Snapshot.CurrentStep!.Day);
            Assert.True(session.Snapshot.CanStepNextDay);
            await session.StepNextDayAsync();
            Assert.Equal(2, session.Snapshot.CurrentStep!.Day);
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationPreservesPositionAndResetRepairsHostFailure(bool previous)
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            await session.StepNextAsync(new CancellationToken(true));
            Assert.Equal(FullRunReplayPhase.Ready, session.Snapshot.Phase);
            Assert.NotNull(session.Snapshot.StatusMessage);
            Assert.Empty(host.Applied);
            await session.StepNextAsync();
            host.Pause = new();
            host.Pause.SetException(new InvalidOperationException("apply failed"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.StepNextAsync());
            Assert.Equal(FullRunReplayPhase.Faulted, session.Snapshot.Phase);
            Assert.Equal(1, session.Snapshot.CurrentIndex);
            Assert.True(session.Snapshot.CanStepPrev);
            if (previous)
                await session.StepPreviousAsync();
            else
                await session.RestartAsync();
            Assert.Equal(0, Assert.Single(host.Resets));
            Assert.Equal(FullRunReplayPhase.Ready, session.Snapshot.Phase);
            Assert.Equal(0, session.Snapshot.CurrentIndex);
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PvpHandoffFailureLeavesNavigationAvailable(bool cancel)
    {
        var host = new Host
        {
            PvpError = cancel
                ? new OperationCanceledException()
                : new InvalidOperationException("no payload"),
        };
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            await session.StepNextDayAsync();
            await session.StepPreviousAsync();
            await session.PlayCurrentPvpAsync();
            Assert.Equal(FullRunReplayPhase.Ready, session.Snapshot.Phase);
            Assert.NotNull(session.Snapshot.StatusMessage);
            Assert.Equal(7, session.Snapshot.CurrentIndex);
            await session.StepNextAsync();
            Assert.Equal(8, session.Snapshot.CurrentIndex);
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Fact]
    public void ConsecutiveMovesKeepFirstTargetAndAllFrames()
    {
        var run = Run() with
        {
            Events =
            [
                Msg(3),
                Msg(4),
                Cmd(5, "SendMoveItem", """{"instanceId":"first","targetSection":"Hand"}"""),
                Msg(7, 5),
                Cmd(8, "SendMoveItem", """{"instanceId":"second"}"""),
                Msg(9),
                Msg(10),
                Cmd(11, "SendMoveItem"),
                Msg(12),
                Cmd(13, "SendSellCard"),
            ],
        };
        var steps = FullRunReplayTimelineBuilder.Build(run, Inspect).Steps;
        Assert.Equal(3, steps.Count);
        var moves = steps[1];
        Assert.Equal(3, moves.ActionCount);
        Assert.Equal("first", moves.TargetInstanceId);
        Assert.Equal("Hand", moves.TargetSection);
        Assert.Equal(new long[] { 7, 9, 10, 12 }, moves.Messages.Select(m => m.Seq));
        Assert.Equal("调整摆盘 (3次)", moves.FormatUpcomingAction(true));
        Assert.Equal("Rearrange board", moves.FormatUpcomingAction(false));
        Assert.Equal(2, steps[2].Index);
    }

    [Theory]
    [InlineData("SendSelectItem")]
    [InlineData("SendSellCard")]
    [InlineData("SendReRollSelection")]
    public void OtherCommandsSeparateMoveGroups(string command)
    {
        var run = Run() with
        {
            Events =
            [
                Msg(3),
                Msg(4),
                Cmd(5, "SendMoveItem"),
                Msg(7),
                Cmd(8, command),
                Msg(9),
                Cmd(10, "SendMoveItem"),
                Msg(11),
            ],
        };
        Assert.Equal(4, FullRunReplayTimelineBuilder.Build(run, Inspect).Steps.Count);
    }

    [Theory]
    [InlineData(2, 1, false)]
    [InlineData(1, 2, false)]
    [InlineData(1, 1, true)]
    public void MoveGroupsRespectDayHourAndTransition(int day, int hour, bool transition)
    {
        var run = Run() with
        {
            Events =
            [
                Msg(3),
                Msg(4),
                Cmd(5, "SendMoveItem"),
                Msg(7),
                Cmd(8, "SendMoveItem"),
                Msg(9),
            ],
        };
        var steps = FullRunReplayTimelineBuilder
            .Build(
                run,
                b =>
                    b[0] == 9
                        ? new FullRunMessageMetadata(
                            Day: day,
                            Hour: hour,
                            HasStateTransition: transition
                        )
                        : Inspect(b)
            )
            .Steps;
        Assert.Equal(3, steps.Count);
    }

    [Fact]
    public async Task DayStripJumpsToOpeningAndRecoversFromFaults()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            Assert.Equal(
                new[]
                {
                    new FullRunDaySegment(1, 0, 7, "win"),
                    new FullRunDaySegment(2, 8, 9, null),
                },
                session.Snapshot.DaySegments
            );
            await session.JumpToDayAsync(2);
            Assert.Equal(8, session.Snapshot.CurrentIndex);
            Assert.Equal(8, host.Applied.Count);
            Assert.All(host.Applied.Take(7), a => Assert.True(a.Item2));
            Assert.Equal((8, false), host.Applied.Last());
            await session.JumpToDayAsync(2);
            await session.JumpToDayAsync(99);
            Assert.Empty(host.Resets);
            Assert.Equal(8, host.Applied.Count);
            await session.JumpToStepAsync(9);
            await session.JumpToDayAsync(2);
            await session.JumpToDayAsync(1);
            Assert.Equal(new[] { 8, 0 }, host.Resets);
            host.Pause = new();
            host.Pause.SetException(new InvalidOperationException("failed"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.StepNextAsync());
            await session.JumpToDayAsync(99);
            Assert.Equal(FullRunReplayPhase.Faulted, session.Snapshot.Phase);
            await session.JumpToDayAsync(2);
            Assert.Equal(FullRunReplayPhase.Ready, session.Snapshot.Phase);
            Assert.Equal(8, host.Resets.Last());
        }
        finally
        {
            await session.ExitAsync();
        }
        Assert.Empty(session.Snapshot.DaySegments);
    }

    [Fact]
    public async Task NextPlaysBattleOnlyOncePerVisit()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            await session.JumpToStepAsync(7);
            Assert.True(session.IsCurrentStepPlayablePvp);
            await session.StepNextAsync();
            Assert.Equal("battle", host.Played);
            Assert.False(session.IsCurrentStepPlayablePvp);
            Assert.Equal(7, session.Snapshot.CurrentIndex);
            await session.StepNextAsync();
            Assert.Equal(2, session.Snapshot.CurrentStep!.Day);
            await session.StepPreviousAsync();
            Assert.True(session.IsCurrentStepPlayablePvp);
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Fact]
    public async Task NextDuringBattleWaitsForCleanupAndAdvancesOnce()
    {
        var host = new Host
        {
            CombatCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            await session.JumpToStepAsync(7);
            var play = session.StepNextAsync();
            Assert.True(session.Snapshot.CanStepNext);
            Assert.Equal(FullRunReplayPhase.PlayingPvp, session.Snapshot.Phase);
            var skip = session.StepNextAsync();
            Assert.True(host.CombatToken.IsCancellationRequested);
            await session.StepNextAsync();
            Assert.False(skip.IsCompleted);
            Assert.Equal(7, host.Applied.Count);
            host.CombatCleanup.SetResult();
            await Task.WhenAll(play, skip);
            Assert.Equal(8, session.Snapshot.CurrentIndex);
            Assert.Equal(FullRunReplayPhase.Ready, session.Snapshot.Phase);
        }
        finally
        {
            host.CombatCleanup.TrySetResult();
            await session.ExitAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExitCancelsCombatAndWaitsForCleanup(bool throwingCallback)
    {
        var host = new Host
        {
            CombatCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var session = new FullRunReplaySession(host);
        using var fallback = new CancellationTokenSource();
        await session.StartAsync(Run());
        await session.JumpToStepAsync(7);
        var play = session.StepNextAsync(fallback.Token);
        using var registration = host.CombatToken.Register(() =>
        {
            if (throwingCallback)
                throw new InvalidOperationException("callback failed");
        });
        var exit = session.ExitAsync();
        try
        {
            Assert.True(host.CombatToken.IsCancellationRequested);
            Assert.False(exit.IsCompleted);
            Assert.Equal(0, host.Exits);
            Assert.True(FullRunReplayGuard.IsActive);
        }
        finally
        {
            host.CombatCleanup.SetResult();
            if (!host.CombatToken.IsCancellationRequested)
            {
                registration.Dispose();
                fallback.Cancel();
            }
            await Task.WhenAll(play, exit).WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(1, host.Exits);
        Assert.Equal(FullRunReplayPhase.Idle, session.Snapshot.Phase);
        Assert.False(FullRunReplayGuard.IsActive);
    }

    [Fact]
    public async Task DelayedSkipAfterNaturalCompletionDoesNotAdvanceTwice()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            await session.JumpToStepAsync(7);
            var pvpIndex = session.Snapshot.CurrentIndex;
            await session.StepNextAsync();
            await session.StepNextAsync();
            // Simulate a skip that acquired the source but queued behind another Next.
            await session.SkipPvpAsync(
                new CancellationTokenSource(),
                pvpIndex,
                CancellationToken.None
            );
            Assert.Equal(8, session.Snapshot.CurrentIndex);
            Assert.Equal(8, host.Applied.Count);
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Fact]
    public async Task ThrowingSkipCallbackStillWaitsForAdvance()
    {
        var host = new Host
        {
            CombatCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            await session.JumpToStepAsync(7);
            var play = session.StepNextAsync();
            using var registration = host.CombatToken.Register(() =>
                throw new InvalidOperationException("callback failed")
            );
            var skip = session.StepNextAsync();
            Assert.False(skip.IsCompleted);
            host.CombatCleanup.SetResult();
            await Assert.ThrowsAsync<AggregateException>(() => skip);
            await play;
            Assert.Equal(8, session.Snapshot.CurrentIndex);
        }
        finally
        {
            host.CombatCleanup.TrySetResult();
            await session.ExitAsync();
        }
    }

    [Fact]
    public async Task DayRewindRestoresTheUpcomingTargetAndExitClearsHudState()
    {
        var session = new FullRunReplaySession(new Host());
        try
        {
            Assert.True(await session.StartAsync(Run()));
            await session.JumpToDayAsync(2);
            Assert.Null(session.Snapshot.HighlightInstanceId);
            await session.JumpToDayAsync(1);
            Assert.Equal("forge", session.Snapshot.HighlightInstanceId);
            Assert.False(session.Snapshot.CanStepPrev);
            Assert.True(session.Snapshot.CanStepNext);
        }
        finally
        {
            await session.ExitAsync();
        }
        Assert.Null(session.Snapshot.HighlightInstanceId);
        Assert.Empty(session.Snapshot.DaySegments);
        Assert.False(session.Snapshot.CanStepNext);
    }

    private sealed class Host : IFullRunReplayHost
    {
        public bool StartSuccess = true;
        public bool FailExit;
        public Exception? PvpError;
        public TaskCompletionSource? CombatCleanup;
        public CancellationToken CombatToken;
        public int Exits;
        public TaskCompletionSource? Pause;
        public List<(int, bool)> Applied { get; } = new();
        public List<int> Resets { get; } = new();
        public string? Played;

        public FullRunMessageMetadata InspectMessage(byte[] bytes) => Inspect(bytes);

        public Task<bool> StartRunSceneAsync(FullRunReplayTimeline timeline, CancellationToken ct)
        {
            Assert.True(FullRunReplayGuard.IsActive);
            Assert.Equal(Setup, timeline.Steps[0].Kind);
            return Task.FromResult(StartSuccess);
        }

        public Task ApplyStepAsync(FullRunReplayStep step, bool fastForward, CancellationToken ct)
        {
            Applied.Add((step.Index, fastForward));
            return Pause?.Task ?? Task.CompletedTask;
        }

        public Task ResetToStepAsync(
            FullRunReplayTimeline timeline,
            int targetIndex,
            CancellationToken ct
        )
        {
            Resets.Add(targetIndex);
            return Task.CompletedTask;
        }

        public async Task PlayPvpCombatAsync(
            FullRunReplayStep step,
            FullRunPvpBattleRef battle,
            CancellationToken ct
        )
        {
            if (PvpError != null)
                throw PvpError;
            Played = battle.BattleId;
            CombatToken = ct;
            if (CombatCleanup != null)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                finally
                {
                    await CombatCleanup.Task;
                }
            }
        }

        public Task ExitRunSceneAsync(CancellationToken ct)
        {
            Assert.True(FullRunReplayGuard.IsActive);
            Exits++;
            if (FailExit)
                throw new InvalidOperationException();
            return Task.CompletedTask;
        }
    }
}
