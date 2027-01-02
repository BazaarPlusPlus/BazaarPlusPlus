using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using Newtonsoft.Json;
using Xunit;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

public sealed partial class FullRunReplayTests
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
            14 => new(FullRunMessageKind.GameSim, 1, 2, "Combat"),
            15 => new(FullRunMessageKind.CombatSim),
            16 => new(FullRunMessageKind.GameSim, StateName: "Loot"),
            18 => new(FullRunMessageKind.GameSim, 1, 6, "PVPCombat"),
            20 => new(FullRunMessageKind.GameSim, 2, 1, "Choice"),
            21 => new(FullRunMessageKind.GameSim, StateName: "EndRunVictory"),
            _ => default,
        };

    private static FullRunReplayRecord MonsterRun() =>
        Run() with
        {
            Events =
            [
                Msg(4),
                Cmd(13, "SendSelectEncounter"),
                Msg(14, 13),
                Msg(15, 13),
                Msg(16, 13),
                new(
                    17,
                    17,
                    "pve_combat_recorded",
                    PayloadJson: """{"day":1,"hour":2,"encounter_id":"wolf","winner":"Player","frame_count":284}"""
                ),
            ],
            Battles = [],
        };

    [Fact]
    public void MonsterFramesBelongToTheOpeningWithoutAnExtraServerUpdate()
    {
        var steps = FullRunReplayTimelineBuilder.Build(MonsterRun(), Inspect).Steps;
        Assert.Equal([Setup, PveCombat, ServerUpdate], steps.Select(s => s.Kind));
        var battle = Assert.IsType<FullRunPveBattleRef>(steps[1].PveBattle);
        Assert.Equal("run-pve01", battle.BattleId);
        Assert.Equal("wolf", battle.EncounterId);
        Assert.Equal("Player", battle.Winner);
        Assert.Equal(284, battle.FrameCount);
        Assert.Same(Assert.Single(steps[1].Messages).Bytes, battle.SpawnMessageBytes);
        Assert.Equal((byte)15, Assert.Single(battle.CombatMessageBytes));
        Assert.Same(Assert.Single(steps[2].Messages).Bytes, battle.DespawnMessageBytes);
        Assert.Null(steps[1].PvpBattle);
    }

    [Fact]
    public void AmbushOpeningIdentifiesTheMonsterEvenIfTheSummaryNamesItsParent()
    {
        var monster = Guid.NewGuid();
        var run = MonsterRun();
        var steps = FullRunReplayTimelineBuilder
            .Build(
                run,
                bytes =>
                    bytes[0] == 14
                        ? Inspect(bytes) with
                        {
                            EncounterId = monster.ToString(),
                        }
                        : Inspect(bytes)
            )
            .Steps;
        Assert.Equal(monster.ToString(), steps[1].PveBattle!.EncounterId);
        Assert.Equal("Player", steps[1].PveSummary!.Winner);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(16)]
    [InlineData(17)]
    public void MonsterFramesMustBeStrictlyBetweenAdjacentGameSims(int seq)
    {
        var run = MonsterRun() with
        {
            Events = [Msg(4), Msg(14), Msg(15) with { Seq = seq }, Msg(16)],
        };
        Assert.Null(FullRunReplayTimelineBuilder.Build(run, Inspect).Steps[1].PveBattle);
    }

    [Fact]
    public void EmptyCommandsBetweenOpeningAndCloseDoNotBreakPairing()
    {
        var run = MonsterRun() with
        {
            Events =
            [
                Msg(4),
                Msg(14),
                Msg(15),
                Cmd(16, "SendReRollSelection"),
                Cmd(17, "SendExitCurrentState"),
                Msg(16) with
                {
                    Seq = 18,
                },
                Cmd(19, "SendSelectEncounter"),
                Msg(14) with
                {
                    Seq = 20,
                },
                Msg(15) with
                {
                    Seq = 21,
                },
                Msg(16) with
                {
                    Seq = 22,
                },
            ],
        };
        var steps = FullRunReplayTimelineBuilder.Build(run, Inspect).Steps;
        Assert.Equal(new byte[] { 16 }, steps[1].PveBattle?.DespawnMessageBytes);
        Assert.Equal("run-pve02", steps.Last(s => s.Kind == PveCombat).PveBattle?.BattleId);
    }

    [Fact]
    public async Task MonsterPlaybackWithoutSummaryPlaysOnceAndRearmsOnRewind()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        try
        {
            var run = MonsterRun();
            Assert.True(
                await session.StartAsync(run with { Events = run.Events.Take(5).ToArray() })
            );
            await session.StepNextAsync();
            Assert.True(session.Snapshot.CanPlayPve);
            Assert.False(session.Snapshot.CanPlayPvp);
            Assert.True(session.Snapshot.IsCurrentStepPlayableCombat);
            Assert.Equal("Play ▶", FullRunReplayHudText.FormatNextButton(session.Snapshot, false));
            await session.StepNextAsync();
            Assert.Equal("run-pve01", host.Played);
            Assert.False(session.Snapshot.IsCurrentStepPlayableCombat);
            Assert.False(session.Snapshot.CanPlayPve);
            Assert.Equal("状态更新", FullRunReplayHudText.FormatPreview(session.Snapshot, true));
            await session.StepNextAsync();
            Assert.Equal("Loot", session.Snapshot.CurrentStep!.StateName);
            await session.JumpToStepAsync(session.Snapshot.CurrentIndex - 1);
            Assert.True(session.Snapshot.IsCurrentStepPlayablePve);
            host.Played = null;
            await session.StepNextAsync();
            Assert.Equal("run-pve01", host.Played);
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Fact]
    public void GroupsOpeningAndCommandsAndFormatsTargets()
    {
        var steps = FullRunReplayTimelineBuilder.Build(Run(), Inspect).Steps;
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
        Assert.Equal("选择遭遇：炽热锻炉", steps[1].FormatUpcomingAction(true, _ => "炽热锻炉"));
        Assert.Equal("tool", steps[2].TargetInstanceId);
        Assert.Equal("Hand", steps[2].TargetSection);
        Assert.Equal(
            """{"instanceId":"tool","targetSection":"Hand","desiredSockets":["Socket_3"]}""",
            steps[2].CommandArgsJson
        );
        Assert.Equal("移至棋盘", steps[2].FormatUpcomingAction(true));
        Assert.Equal("dust", steps[3].TargetInstanceId);
        Assert.Equal("Sell: Dust", steps[3].FormatUpcomingAction(false, _ => "Dust"));
        Assert.Equal("Buy: Dagger", steps[4].FormatUpcomingAction(false, _ => "Dagger"));
        Assert.Equal("Encounter", steps[3].StateName);
        Assert.Equal(1, steps[3].Day);
        Assert.Equal(1, steps[3].Hour);
        Assert.False(steps[2].HasStateTransition);
        Assert.False(steps[3].HasStateTransition);
        Assert.Null(steps[5].PveBattle);
        Assert.Equal(new FullRunPveSummary(1, 2, "Player", 284), steps[5].PveSummary);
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
        Assert.False(steps[3].HasStateTransition);
    }

    [Fact]
    public void MovePreservesTransitionAndDriftedHourStillFindsBattle()
    {
        var run = Run() with { Battles = [Run().Battles[0]] };
        var steps = FullRunReplayTimelineBuilder
            .Build(run, b => b[0] == 8 ? new(HasStateTransition: true) : Inspect(b))
            .Steps;
        Assert.True(steps[2].HasStateTransition);
        Assert.Equal("wrong", steps[7].PvpBattle!.BattleId);
        Assert.False(steps[7].PvpBattle!.HasLocalPayload);
    }

    [Fact]
    public async Task NavigationAppliesInterveningFramesAndResetsBackward()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        var phases = new List<FullRunReplayPhase>();
        host.OnPlay = host.OnExit = () => phases.Add(session.Snapshot.Phase);
        try
        {
            Assert.True(await session.StartAsync(Run()));
            Assert.Equal("run", FullRunReplayGuard.ActiveRunId);
            Assert.Equal(0, session.Snapshot.CurrentIndex);
            Assert.False(session.Snapshot.CanStepPrev);
            Assert.Contains(session.Snapshot.DaySegments, segment => segment.Day == 2);
            Assert.Equal("forge", session.Snapshot.UpcomingStep?.TargetInstanceId);
            await session.StepNextAsync();
            Assert.Equal(MoveItem, session.Snapshot.UpcomingStep!.Kind);
            Assert.Equal("tool", session.Snapshot.UpcomingStep?.TargetInstanceId);
            await session.JumpToDayAsync(2);
            Assert.Equal(
                new[]
                {
                    (1, false),
                    (2, true),
                    (3, true),
                    (4, true),
                    (5, true),
                    (6, true),
                    (7, true),
                    (8, true),
                },
                host.Applied
            );
            Assert.Equal(8, session.Snapshot.CurrentIndex);
            Assert.Equal(2, session.Snapshot.CurrentStep!.Day);
            await session.JumpToStepAsync(session.Snapshot.CurrentIndex - 1);
            Assert.True(session.Snapshot.CanPlayPvp);
            await session.StepNextAsync();
            Assert.Equal("battle", host.Played);
            await session.JumpToDayAsync(1);
            Assert.Equal(new[] { 7, 0 }, host.Resets);
            Assert.Equal(0, session.Snapshot.CurrentIndex);
        }
        finally
        {
            await session.ExitAsync();
        }
        Assert.Equal([FullRunReplayPhase.PlayingPvp, FullRunReplayPhase.Exiting], phases);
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
        await session.JumpToDayAsync(2);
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
    public async Task UnknownDayCanJumpToFirstKnownDay()
    {
        var session = new FullRunReplaySession(new Host());
        try
        {
            await session.StartAsync(Run() with { Events = [Msg(4), Msg(20)] });
            Assert.Null(session.Snapshot.CurrentStep!.Day);
            Assert.Contains(session.Snapshot.DaySegments, segment => segment.Day == 2);
            await session.JumpToDayAsync(2);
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
            Assert.NotNull(session.Snapshot.Status);
            Assert.Empty(host.Applied);
            await session.StepNextAsync();
            host.Pause = new();
            host.Pause.SetException(new InvalidOperationException("apply failed"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.StepNextAsync());
            Assert.Equal(FullRunReplayPhase.Faulted, session.Snapshot.Phase);
            Assert.Equal(1, session.Snapshot.CurrentIndex);
            Assert.True(session.Snapshot.CanStepPrev);
            if (previous)
                await session.JumpToStepAsync(session.Snapshot.CurrentIndex - 1);
            else
                await session.JumpToDayAsync(1);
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
            await session.JumpToDayAsync(2);
            await session.JumpToStepAsync(session.Snapshot.CurrentIndex - 1);
            await session.StepNextAsync();
            Assert.Equal(FullRunReplayPhase.Ready, session.Snapshot.Phase);
            Assert.NotNull(session.Snapshot.Status);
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
                new[] { new FullRunDaySegment(1, 0, "win"), new FullRunDaySegment(2, 8, null) },
                session.Snapshot.DaySegments
            );
            await session.JumpToDayAsync(2);
            Assert.Equal(8, session.Snapshot.CurrentIndex);
            Assert.Equal(8, host.Applied.Count);
            Assert.All(host.Applied.Take(7), a => Assert.True(a.Item2));
            Assert.Equal((8, true), host.Applied.Last());
            await session.JumpToDayAsync(2);
            await session.JumpToDayAsync(99);
            Assert.Empty(host.Resets);
            Assert.Equal(8, host.Applied.Count);
            await session.StepNextAsync();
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

    private static async Task StepToPvpAsync(FullRunReplaySession session)
    {
        for (var i = 0; i < 7; i++)
            await session.StepNextAsync();
        Assert.Equal(PvpCombat, session.Snapshot.CurrentStep!.Kind);
    }

    [Fact]
    public async Task NextPlaysBattleOnlyOncePerVisit()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            await StepToPvpAsync(session);
            Assert.True(session.Snapshot.IsCurrentStepPlayablePvp);
            await session.StepNextAsync();
            Assert.Equal("battle", host.Played);
            Assert.False(session.Snapshot.IsCurrentStepPlayablePvp);
            Assert.Equal(7, session.Snapshot.CurrentIndex);
            await session.StepNextAsync();
            Assert.Equal(2, session.Snapshot.CurrentStep!.Day);
            await session.JumpToStepAsync(session.Snapshot.CurrentIndex - 1);
            Assert.True(session.Snapshot.IsCurrentStepPlayablePvp);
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
            await StepToPvpAsync(session);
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
        await StepToPvpAsync(session);
        var play = session.StepNextAsync(fallback.Token);
        using var registration = host.CombatToken.Register(() =>
        {
            if (throwingCallback)
                throw new InvalidOperationException("callback failed");
        });
        var syncs = host.Syncs;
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
        Assert.Equal(syncs, host.Syncs);
        Assert.Equal(1, host.Exits);
        Assert.Equal(FullRunReplayPhase.Idle, session.Snapshot.Phase);
        Assert.False(FullRunReplayGuard.IsActive);
    }

    [Fact]
    public async Task NaturalCompletionAdvancesOnlyOnNext()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        try
        {
            await session.StartAsync(Run());
            await StepToPvpAsync(session);

            await session.StepNextAsync();
            await session.StepNextAsync();
            Assert.False(session.Snapshot.Phase.IsPlayingCombat());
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
            await StepToPvpAsync(session);
            var play = session.StepNextAsync();
            using var registration = host.CombatToken.Register(() =>
                throw new InvalidOperationException("callback failed")
            );
            var skip = session.StepNextAsync();
            Assert.False(skip.IsCompleted);
            host.CombatCleanup.SetResult();
            await skip;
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
            Assert.Null(session.Snapshot.UpcomingStep?.TargetInstanceId);
            await session.JumpToDayAsync(1);
            Assert.Equal("forge", session.Snapshot.UpcomingStep?.TargetInstanceId);
            Assert.False(session.Snapshot.CanStepPrev);
            Assert.True(session.Snapshot.CanStepNext);
        }
        finally
        {
            await session.ExitAsync();
        }
        Assert.Null(session.Snapshot.UpcomingStep?.TargetInstanceId);
        Assert.Empty(session.Snapshot.DaySegments);
        Assert.False(session.Snapshot.CanStepNext);
    }

    [Fact]
    public void DayDrawerStartsCollapsedTogglesAndAutoCollapsesOnDaySelectOrPvp()
    {
        var drawer = new FullRunReplayDrawerState();
        Assert.False(drawer.IsExpanded);

        Assert.False(drawer.Toggle(0));
        Assert.False(drawer.IsExpanded);

        Assert.True(drawer.Toggle(4));
        Assert.True(drawer.IsExpanded);

        drawer.OnPhaseChanged(FullRunReplayPhase.Ready);
        Assert.True(drawer.IsExpanded);

        drawer.OnDaySelected();
        Assert.False(drawer.IsExpanded);

        Assert.True(drawer.Toggle(4));
        drawer.OnPhaseChanged(FullRunReplayPhase.PlayingPvp);
        Assert.False(drawer.IsExpanded);

        Assert.True(drawer.Toggle(4));
        drawer.OnPhaseChanged(FullRunReplayPhase.Exiting);
        Assert.False(drawer.IsExpanded);

        var step = FullRunReplayTimelineBuilder.Build(Run(), Inspect).Steps[0];
        Assert.Equal("D1 · 1h ▼", FullRunReplayHudText.FormatDayToggle(step, true, false));
        Assert.Equal("D1 · 1h ▲", FullRunReplayHudText.FormatDayToggle(step, true, true));
        Assert.Equal("D1 · 1h", FullRunReplayHudText.FormatDayToggle(step, false, false));
    }

    [Fact]
    public void NextButtonLabelReflectsPlayAndSkipForPvp()
    {
        var step = FullRunReplayTimelineBuilder.Build(Run(), Inspect).Steps[7];
        var playable = new FullRunReplayHudSnapshot(
            FullRunReplayPhase.Ready,
            7,
            10,
            step,
            null,
            null
        );
        var ready = playable with { HasCompletedCurrentCombat = true };
        Assert.False(
            (playable with { CurrentStep = step with { Kind = SelectEncounter } }).CanPlayPvp
        );
        Assert.Equal("下一步 ▶", FullRunReplayHudText.FormatNextButton(ready, true));
        Assert.Equal("Next ▶", FullRunReplayHudText.FormatNextButton(ready, false));

        Assert.Equal("播放 ▶", FullRunReplayHudText.FormatNextButton(playable, true));
        Assert.Equal("Play ▶", FullRunReplayHudText.FormatNextButton(playable, false));

        var playing = ready with { Phase = FullRunReplayPhase.PlayingPvp };
        Assert.Equal("跳过 ▶", FullRunReplayHudText.FormatNextButton(playing, true));
        Assert.Equal("Skip ▶", FullRunReplayHudText.FormatNextButton(playing, false));
    }

    [Fact]
    public void NativeHighlightTracksOwnershipLateSpawnAndFallbackGating()
    {
        var adapter = new FakeHighlightAdapter();
        var coordinator = new FullRunReplayHighlightCoordinator<
            FakeCard,
            FakeEncounterVfx,
            FakeCardVfx
        >(adapter);

        // Card not spawned yet: no native highlight, never hides FocusIndicator we don't own.
        Assert.False(coordinator.Update("enc-1"));
        Assert.Null(adapter.FocusTarget);
        Assert.Equal(0, adapter.FocusHideCalls);

        // Card spawns with encounter VFX + FocusIndicator: both activate once and stay idempotent.
        var encVfx = new FakeEncounterVfx();
        var encCard = new FakeCard { EncounterVfx = encVfx };
        adapter.Cards["enc-1"] = encCard;
        adapter.FocusIndicatorAvailable = true;

        Assert.True(coordinator.Update("enc-1"));
        Assert.True(coordinator.Update("enc-1"));
        Assert.True(adapter.IsFocusIndicatorShowing(encCard));
        Assert.True(coordinator.NativeHighlightActive);
        Assert.Equal(1, encVfx.EnterCalls);
        Assert.Equal(0, encVfx.ExitCalls);
        Assert.Equal(1, adapter.FocusShowCalls);

        // Step change to a normal item card with hint VFX:
        // old encounter VFX + owned FocusIndicator clean up cleanly; then test with no FocusIndicator.
        var hintVfx = new FakeCardVfx();
        var itemCard = new FakeCard { HintVfx = hintVfx };
        adapter.Cards["item-1"] = itemCard;

        Assert.True(coordinator.Update("item-1"));
        Assert.Equal(1, encVfx.ExitCalls);
        Assert.Equal(1, adapter.FocusHideCalls);
        Assert.True(adapter.IsFocusIndicatorShowing(itemCard));
        Assert.Equal(1, hintVfx.PlayCalls);
        Assert.Equal(0, hintVfx.StopCalls);

        // Explicitly clear while FocusIndicator is alive, then disable FocusIndicator for the bare card.
        coordinator.Clear();
        Assert.Equal(1, hintVfx.StopCalls);
        Assert.Equal(2, adapter.FocusHideCalls);
        adapter.FocusIndicatorAvailable = false;

        // Card without any VFX or FocusIndicator: returns false so 2D fallback badge can show,
        // and clearing does NOT call FocusIndicator.Hide() because we don't own it.
        var bareCard = new FakeCard();
        adapter.Cards["bare-1"] = bareCard;
        Assert.False(coordinator.Update("bare-1"));
        Assert.False(coordinator.NativeHighlightActive);
        Assert.Null(adapter.FocusTarget);
        Assert.Equal(2, adapter.FocusHideCalls);

        // If FocusIndicator later becomes available while still on the bare card, it attaches.
        adapter.FocusIndicatorAvailable = true;
        Assert.True(coordinator.Update("bare-1"));
        Assert.True(adapter.IsFocusIndicatorShowing(bareCard));
        Assert.True(coordinator.NativeHighlightActive);

        // Explicit clear (e.g. PvP start, scene change, exit) hides owned FocusIndicator once.
        coordinator.Clear();
        Assert.Null(adapter.FocusTarget);
        Assert.False(coordinator.NativeHighlightActive);
        Assert.Equal(3, adapter.FocusHideCalls);
        coordinator.Clear();
        Assert.Equal(3, adapter.FocusHideCalls);
    }

    [Fact]
    public void NativeHighlightReattachesWhenSameInstanceIdRespawns()
    {
        var adapter = new FakeHighlightAdapter { FocusIndicatorAvailable = false };
        var coordinator = new FullRunReplayHighlightCoordinator<
            FakeCard,
            FakeEncounterVfx,
            FakeCardVfx
        >(adapter);

        var firstVfx = new FakeEncounterVfx();
        var firstCard = new FakeCard { EncounterVfx = firstVfx };
        adapter.Cards["enc-1"] = firstCard;
        Assert.True(coordinator.Update("enc-1"));
        Assert.Equal(1, firstVfx.EnterCalls);

        var secondVfx = new FakeEncounterVfx();
        var secondCard = new FakeCard { EncounterVfx = secondVfx };
        adapter.Cards["enc-1"] = secondCard;
        Assert.True(coordinator.Update("enc-1"));
        Assert.Equal(1, firstVfx.ExitCalls);
        Assert.Equal(1, secondVfx.EnterCalls);
    }

    [Fact]
    public void FailedOrNoOpNativeEffectsKeepFallbackBadgeVisible()
    {
        var adapter = new FakeHighlightAdapter
        {
            FocusIndicatorAvailable = true,
            FocusIndicatorHasIcon = false,
        };
        var coordinator = new FullRunReplayHighlightCoordinator<
            FakeCard,
            FakeEncounterVfx,
            FakeCardVfx
        >(adapter);

        // Encounter VFX with missing highlightEffect + FocusIndicator with null icon:
        // neither activates visibly, so fallback badge must remain visible.
        var brokenEnc = new FakeEncounterVfx { HasHighlightEffect = false };
        adapter.Cards["enc-no-effect"] = new FakeCard { EncounterVfx = brokenEnc };
        Assert.False(coordinator.Update("enc-no-effect"));
        Assert.Equal(0, brokenEnc.EnterCalls);
        Assert.Null(adapter.FocusTarget);
        Assert.False(coordinator.NativeHighlightActive);

        // Card hint VFX that fails to play + FocusIndicator with null icon: stays false.
        var brokenHint = new FakeCardVfx { CanPlay = false };
        adapter.Cards["item-broken-hint"] = new FakeCard { HintVfx = brokenHint };
        Assert.False(coordinator.Update("item-broken-hint"));
        Assert.Null(adapter.FocusTarget);
        Assert.False(coordinator.NativeHighlightActive);

        coordinator.Clear();
        Assert.Equal(0, adapter.FocusHideCalls);
        Assert.Equal(0, brokenEnc.ExitCalls);
    }

    [Fact]
    public void DisplacedFocusAndStoppedEncounterVfxRelinquishOwnershipWithoutClearingUnrelatedFocus()
    {
        var adapter = new FakeHighlightAdapter { FocusIndicatorAvailable = true };
        var coordinator = new FullRunReplayHighlightCoordinator<
            FakeCard,
            FakeEncounterVfx,
            FakeCardVfx
        >(adapter);

        var encVfx = new FakeEncounterVfx();
        var targetCard = new FakeCard { EncounterVfx = encVfx };
        var unrelatedCard = new FakeCard();
        adapter.Cards["enc-1"] = targetCard;

        Assert.True(coordinator.Update("enc-1"));
        Assert.True(adapter.IsFocusIndicatorShowing(targetCard));
        Assert.Equal(1, adapter.FocusShowCalls);

        // Native navigation retargets FocusIndicator to an unrelated card while encounter VFX is still playing.
        adapter.FocusTarget = unrelatedCard;
        Assert.True(coordinator.Update("enc-1"));
        Assert.False(adapter.IsFocusIndicatorShowing(targetCard));
        Assert.Equal(0, adapter.FocusHideCalls);
        // Must not steal FocusIndicator back on subsequent ticks.
        Assert.Equal(1, adapter.FocusShowCalls);
        Assert.Same(unrelatedCard, adapter.FocusTarget);

        // Native encounter inspection now stops encounter hover VFX too -> fallback badge must activate!
        encVfx.Playing = false;
        Assert.False(coordinator.Update("enc-1"));
        Assert.False(coordinator.NativeHighlightActive);
        Assert.Same(unrelatedCard, adapter.FocusTarget);

        // Clearing must NOT hide unrelated native focus or call OnHoverExit on already-stopped VFX.
        coordinator.Clear();
        Assert.Equal(0, adapter.FocusHideCalls);
        Assert.Equal(0, encVfx.ExitCalls);
        Assert.Same(unrelatedCard, adapter.FocusTarget);

        // Also verify Clear() directly protects unrelated focus even before an intervening Update() tick.
        var card2 = new FakeCard();
        adapter.Cards["bare-2"] = card2;
        Assert.True(coordinator.Update("bare-2"));
        Assert.True(adapter.IsFocusIndicatorShowing(card2));
        adapter.FocusTarget = unrelatedCard;
        coordinator.Clear();
        Assert.Equal(0, adapter.FocusHideCalls);
        Assert.Same(unrelatedCard, adapter.FocusTarget);
    }

    private sealed class FakeEncounterVfx
    {
        public bool Alive { get; set; } = true;
        public bool HasHighlightEffect { get; set; } = true;
        public bool Playing { get; set; }
        public int EnterCalls { get; set; }
        public int ExitCalls { get; set; }
    }

    private sealed class FakeCardVfx
    {
        public bool Alive { get; set; } = true;
        public bool CanPlay { get; set; } = true;
        public bool Playing { get; set; }
        public int PlayCalls { get; set; }
        public int StopCalls { get; set; }
    }

    private sealed class FakeCard
    {
        public bool Alive { get; set; } = true;
        public FakeEncounterVfx? EncounterVfx { get; init; }
        public FakeCardVfx? HintVfx { get; init; }
    }

    [Fact]
    public void Visibility_resolves_live_cards_and_buttons_without_starting_effects()
    {
        var adapter = new FakeHighlightAdapter { FocusIndicatorAvailable = true };
        adapter.Cards["card-7"] = new();
        adapter.Cards["reroll"] = new();
        IFullRunReplayHighlight highlight = FullRunReplayHighlightCoordinator.Create(adapter);
        Assert.True(highlight.IsVisible(new(SelectEncounter, "card-7", "PICK")));
        Assert.True(highlight.IsVisible(new(Reroll, null, "ROLL")));
        Assert.False(highlight.IsVisible(new(ExitState, "card-7", "EXIT")));
        adapter.Cards["exit"] = new();
        Assert.True(highlight.IsVisible(new(ExitState, null, "EXIT")));
        adapter.Cards["card-7"].Alive = false;
        Assert.False(highlight.IsVisible(new(SelectEncounter, "card-7", "PICK")));
        Assert.Equal(0, adapter.FocusShowCalls);
        adapter.SceneUnloaded = true;
        Assert.False(highlight.IsVisible(new(Reroll, null, "ROLL")));
    }

    private sealed class FakeHighlightAdapter
        : IFullRunHighlightAdapter<FakeCard, FakeEncounterVfx, FakeCardVfx>
    {
        public Dictionary<string, FakeCard> Cards { get; } = new(StringComparer.Ordinal);
        public bool FocusIndicatorAvailable { get; set; }
        public bool FocusIndicatorHasIcon { get; set; } = true;
        public FakeCard? FocusTarget { get; set; }
        public int FocusShowCalls { get; private set; }
        public int FocusHideCalls { get; private set; }

        public FakeCard? ResolveExit() => ResolveLiveCard("exit");

        public bool SceneUnloaded { get; set; }

        public FakeCard? ResolveReroll() =>
            SceneUnloaded ? throw new InvalidOperationException() : ResolveLiveCard("reroll");

        public FakeCard? ResolveLiveCard(string instanceId) =>
            Cards.TryGetValue(instanceId, out var card) && card.Alive ? card : null;

        public bool IsCardAlive(FakeCard? card) => card is { Alive: true };

        public bool IsSameCard(FakeCard? first, FakeCard? second) => ReferenceEquals(first, second);

        public FakeEncounterVfx? FindEncounterVfx(FakeCard card) =>
            card.EncounterVfx is { Alive: true } vfx ? vfx : null;

        public bool IsEncounterVfxAlive(FakeEncounterVfx? vfx) => vfx is { Alive: true };

        public bool TryStartEncounterHighlight(FakeEncounterVfx vfx)
        {
            if (!vfx.HasHighlightEffect)
                return false;
            vfx.EnterCalls++;
            vfx.Playing = true;
            return true;
        }

        public bool IsEncounterHighlightActive(FakeEncounterVfx vfx) =>
            vfx.HasHighlightEffect && vfx.Playing;

        public void StopEncounterHighlight(FakeEncounterVfx vfx)
        {
            vfx.ExitCalls++;
            vfx.Playing = false;
        }

        public FakeCardVfx? FindHintVfx(FakeCard card) =>
            card.HintVfx is { Alive: true } vfx ? vfx : null;

        public bool IsCardVfxAlive(FakeCardVfx? vfx) => vfx is { Alive: true };

        public bool TryStartHintHighlight(FakeCardVfx vfx)
        {
            vfx.PlayCalls++;
            if (!vfx.CanPlay)
                return false;
            vfx.Playing = true;
            return true;
        }

        public bool IsHintHighlightActive(FakeCardVfx vfx) => vfx.Playing;

        public void StopHintHighlight(FakeCardVfx vfx)
        {
            vfx.StopCalls++;
            vfx.Playing = false;
        }

        public bool TryShowFocusIndicator(FakeCard card)
        {
            if (!FocusIndicatorAvailable || !FocusIndicatorHasIcon)
                return false;
            FocusShowCalls++;
            FocusTarget = card;
            return true;
        }

        public bool IsFocusIndicatorShowing(FakeCard card) =>
            FocusIndicatorAvailable && FocusIndicatorHasIcon && ReferenceEquals(FocusTarget, card);

        public void HideFocusIndicatorIfShowing(FakeCard card)
        {
            if (!IsFocusIndicatorShowing(card))
                return;
            FocusHideCalls++;
            FocusTarget = null;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PooledAndInlineTimelinesAreIdentical(bool offThread)
    {
        var caller = Environment.CurrentManagedThreadId;
        foreach (var run in new[] { Run(), MonsterRun() })
        {
            var threads = new List<int>();
            var host = new Host { CanDecodeOffThread = offThread };
            host.OnInspect = () => threads.Add(Environment.CurrentManagedThreadId);
            var session = new FullRunReplaySession(host);
            caller = Environment.CurrentManagedThreadId;
            Assert.True(await session.StartAsync(run));
            await session.ExitAsync();
            Assert.NotEmpty(threads);
            if (!offThread)
                Assert.All(threads, thread => Assert.Equal(caller, thread));
            Assert.Equal(
                JsonConvert.SerializeObject(FullRunReplayTimelineBuilder.Build(run, Inspect)),
                JsonConvert.SerializeObject(host.Started)
            );
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeavingWhileTheTimelineBuildsAbandonsTheStartWithoutTheScene(bool callerToken)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var host = new Host { CanDecodeOffThread = true };
        host.OnInspect = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        var session = new FullRunReplaySession(host);
        var start = session.StartAsync(Run(), cancel.Token);
        var exit = Task.CompletedTask;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(FullRunReplayPhase.Starting, session.Snapshot.Phase);
            Assert.False(start.IsCompleted);
            if (callerToken)
                cancel.Cancel();
            else
                exit = session.ExitAsync();
        }
        finally
        {
            release.Set();
        }
        if (callerToken)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        else
            Assert.False(await start);
        await exit;
        Assert.Null(host.Started);
        Assert.Equal(0, host.Exits);
        Assert.False(FullRunReplayGuard.IsActive);
        Assert.Equal(
            callerToken ? FullRunReplayPhase.Faulted : FullRunReplayPhase.Idle,
            session.Snapshot.Phase
        );
        host.OnInspect = null;
        Assert.True(await session.StartAsync(Run()));
        await session.ExitAsync();
    }

    private sealed class Host : IFullRunReplayHost
    {
        public bool CanDecodeOffThread { get; init; }
        public Action? OnInspect;
        public FullRunReplayTimeline? Started;
        public bool StartSuccess = true;
        public bool FailExit;
        public Exception? PvpError;
        public TaskCompletionSource? CombatCleanup;
        public CancellationToken CombatToken;
        public int Exits;
        public List<FullRunReplayStep?> StorageSteps { get; } = new();
        public int Syncs => StorageSteps.Count;

        public Task SyncStorageAsync(FullRunReplayStep? step, CancellationToken ct = default)
        {
            StorageSteps.Add(step);
            return Task.CompletedTask;
        }

        public TaskCompletionSource? Pause;
        public List<(int, bool)> Applied { get; } = new();
        public List<int> Resets { get; } = new();
        public string? Played;
        public Action? OnPlay;
        public Action? OnExit;

        public FullRunMessageMetadata InspectMessage(byte[] bytes)
        {
            OnInspect?.Invoke();
            return Inspect(bytes);
        }

        public Task<bool> StartRunSceneAsync(FullRunReplayTimeline timeline, CancellationToken ct)
        {
            Assert.True(FullRunReplayGuard.IsActive);
            Assert.Equal(Setup, timeline.Steps[0].Kind);
            Started = timeline;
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

        public Task PlayPveCombatAsync(
            FullRunReplayStep step,
            FullRunPveBattleRef battle,
            CancellationToken ct
        )
        {
            Played = battle.BattleId;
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
            OnPlay?.Invoke();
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
            OnExit?.Invoke();
            Exits++;
            if (FailExit)
                throw new InvalidOperationException();
            return Task.CompletedTask;
        }
    }
}
