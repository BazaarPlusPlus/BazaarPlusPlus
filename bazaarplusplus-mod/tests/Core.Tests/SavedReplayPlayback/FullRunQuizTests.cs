using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Tests.SavedReplays;
using Xunit;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStudyVerdict;

public sealed partial class FullRunReplayTests
{
    [Theory]
    [InlineData(PveCombat, "SendSelectEncounter", "wolf", true)]
    [InlineData(PveCombat, "SendSelectEncounter", " ", false)]
    [InlineData(PveCombat, "SendSelectEncounter", null, false)]
    [InlineData(PveCombat, "SendExitCurrentState", "wolf", false)]
    [InlineData(PvpCombat, "SendSelectEncounter", "wolf", false)]
    public void OnlyTargetedMonsterPicksAreCombatDecisions(
        FullRunReplayStepKind kind,
        string command,
        string? id,
        bool expected
    )
    {
        var step = Shop with { Kind = kind, Command = command, TargetInstanceId = id };
        Assert.Equal(expected, FullRunReplayStudyController.IsDecisionStep(step));
    }

    [Theory]
    [InlineData(Match, "id1", "Pick Hook", "选 Hook")]
    [InlineData(Match, "copy", "Pick Hook", "选 Hook")]
    [InlineData(Mismatch, "id2", "You: Lens\nActual: Hook", "你选：Lens\n原局：Hook")]
    [InlineData(Reveal, null, "Pick Hook", "选 Hook")]
    public void MonsterQuizShowsOnlyThePick(
        FullRunReplayStudyVerdict verdict,
        string? id,
        string en,
        string zh
    )
    {
        var q = new Quiz(PveCombat, EndRun);
        q.Steps[1] = q.Steps[1] with
        {
            Command = "SendSelectEncounter",
            StateBefore = "Choice",
            PveSummary = new(2, 5, "opponent", 74),
        };
        q.Go(0);
        Assert.True(q.Study.AwaitingGuess);
        Assert.Null(q.Hint);
        var badge = FullRunReplayHudText.StripBadge(q.Snapshot, null);
        Assert.Equal("PvE", badge?.Label);
        Assert.Equal(badge, FullRunReplayHudText.CardBadge(badge, null, null));
        Assert.Null(FullRunReplayHudText.CardBadge(badge, q.Feedback, null));
        if (id == null)
            q.Study.RevealAnswer();
        else
            q.Study.SubmitGuess(
                new(SelectEncounter, id),
                key =>
                    key switch
                    {
                        "copy" => " hook ",
                        "id1" => "Hook",
                        _ => "Lens",
                    }
            );
        Assert.Equal(verdict, q.Study.Verdict);
        Assert.Equal("id1", q.Hint);
        Assert.Equal("选", q.Study.TargetHint(true, _ => false)?.Label);
        Assert.Equal("PICK", q.Study.TargetHint(false, _ => false)?.Label);
        Assert.Equal(en, q.Feedback?.Details);
        Assert.Equal(
            zh,
            q.Study.Feedback(true, true, key => key == "id1" ? "Hook" : "Lens")?.Details
        );
        Assert.Null(FullRunReplayHudText.CardBadge(badge, q.Feedback, null));
        q.Go(2);
        var count = verdict == Match ? "1/1" : "0/1";
        Assert.Equal(verdict == Reveal ? "" : "Encounters " + count, q.Feedback?.Details);
        Assert.Equal(
            verdict == Reveal ? "" : "遭遇 " + count,
            q.Study.Feedback(true, false, _ => null)?.Details
        );
    }

    [Fact]
    public async Task MonsterMatchAdvancesToPlayWithoutStartingCombat()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        var transport = new FullRunReplayTransport(session, () => session.ExitAsync());
        var run = MonsterRun();
        try
        {
            Assert.True(
                await session.StartAsync(
                    run with
                    {
                        Events = run
                            .Events.Select(e =>
                                e.Seq == 13
                                    ? Cmd(13, "SendSelectEncounter", """{"id":"wolf"}""")
                                    : e
                            )
                            .ToArray(),
                    }
                )
            );
            transport.SetMode(FullRunReplayMode.Quiz);
            transport.Study.SubmitGuess(
                FullRunReplayStudyClassifier.Classify("wolf", "Wolf", "Choice", true, false, false)!
            );
            transport.Tick(.75f);
            Assert.Equal(0, session.Snapshot.CurrentIndex);
            transport.Tick(.05f);
            Assert.True(session.Snapshot.IsCurrentStepPlayableCombat);
            Assert.Equal(StudyStepState.Inactive, transport.Study.State);
            Assert.Equal("Play ▶", FullRunReplayHudText.FormatNextButton(session.Snapshot, false));
            transport.Tick(5);
            Assert.Null(host.Played);
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Theory]
    [InlineData("SendSellCard", Match)]
    [InlineData("SendSellCard", Mismatch)]
    [InlineData("SendSellCard", OrderDifference)]
    [InlineData("SendCommitToPedestal", Reveal)]
    public async Task QuizStorageFollowsAnswersAndMode(
        string command,
        FullRunReplayStudyVerdict verdict
    )
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        var transport = new FullRunReplayTransport(session, () => session.ExitAsync());
        var run = Run() with
        {
            Events =
            [
                Msg(4),
                Cmd(5, command, """{"cardId":"dust"}"""),
                Msg(6),
                Cmd(7, "SendSellCard", """{"cardId":"tool"}"""),
                Msg(8),
            ],
        };
        try
        {
            transport.SetMode(FullRunReplayMode.Quiz);
            Assert.True(await session.StartAsync(run));
            var first = session.Snapshot.UpcomingStep!;
            Assert.Equal("dust", first.TargetInstanceId);
            Assert.Null(Assert.Single(host.StorageSteps));
            transport.SetMode(FullRunReplayMode.Replay);
            Assert.Same(first, host.StorageSteps.Last());
            transport.SetMode(FullRunReplayMode.Quiz);
            Assert.Null(host.StorageSteps.Last());
            if (verdict == Reveal)
                transport.Study.RevealAnswer();
            else
                transport.Study.SubmitGuess(
                    new(
                        SellCard,
                        verdict switch
                        {
                            Match => "dust",
                            OrderDifference => "tool",
                            _ => "board",
                        }
                    )
                );
            Assert.Equal(verdict, transport.Study.Verdict);
            Assert.Same(first, host.StorageSteps.Last());
            await session.StepNextAsync();
            Assert.Null(host.StorageSteps.Last());
            await session.JumpToStepAsync(session.Snapshot.CurrentIndex - 1);
            Assert.Same(first, host.StorageSteps.Last());
            transport.Reset();
            await session.StepNextAsync();
            Assert.Equal("tool", host.StorageSteps.Last()?.TargetInstanceId);
            transport.Study.SetEnabled(true);
            Assert.Null(host.StorageSteps.Last());
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Fact]
    public async Task QuizRevealOpensStashForUpgradeAndClosesManualPreviewForBoardSale()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        var session = runtime.Playback;
        var transport = new FullRunReplayTransport(session, runtime.Exit);
        var run = Run() with
        {
            Events =
            [
                Msg(4),
                Cmd(5, "SendCommitToPedestal", """{"instanceId":"tool"}"""),
                Msg(6),
                Cmd(7, "SendSellCard", """{"cardId":"board"}"""),
                Msg(8),
            ],
        };
        transport.SetMode(FullRunReplayMode.Quiz);
        Assert.True(await session.StartAsync(run));
        Assert.False(runtime.Host.StorageOpen);
        transport.Study.RevealAnswer();
        Assert.True(runtime.Host.StorageOpen);
        await session.StepNextAsync();
        runtime.Host.StorageOpen = true;
        transport.Study.SubmitGuess(new(SellCard, "dust"));
        Assert.Equal(Mismatch, transport.Study.Verdict);
        Assert.False(runtime.Host.StorageOpen);
    }

    [Fact]
    public void BoardButtonAnchorsPreferSmallIconsAndMirrorWideStalls()
    {
        var stall = new FullRunBoardButtonAnchor.Bounds(13, 113, 7, 23, 73);
        Assert.Equal((102f, 7f, 48f), FullRunBoardButtonAnchor.Position(Reroll, stall));
        Assert.Equal((24f, 7f, 39f), FullRunBoardButtonAnchor.Position(ExitState, stall));
        Assert.Equal(
            (36f, 12f, 52f),
            FullRunBoardButtonAnchor.Position(Reroll, stall, new(29, 43, 12, 31, 52))
        );
        Assert.Equal(
            (24f, 7f, 39f),
            FullRunBoardButtonAnchor.Position(ExitState, stall, new(17, 72, 9, 26, 56))
        );
        Assert.Equal(
            (102f, 7f, 48f),
            FullRunBoardButtonAnchor.Position(Reroll, stall, new(18, 99, 8, 25, 50))
        );
        Assert.Equal(
            (40f, 7f, 63f),
            FullRunBoardButtonAnchor.Position(ExitState, new(13, 67, 7, 23, 63))
        );
        Assert.Equal(
            (31f, 7f, 73f),
            FullRunBoardButtonAnchor.Position(Reroll, stall with { MaxX = 49 })
        );
    }
}
