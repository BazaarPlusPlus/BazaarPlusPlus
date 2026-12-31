using BazaarPlusPlus.Game.FullRunReplay;
using Xunit;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStudyVerdict;

public sealed partial class FullRunReplayTests
{
    [Theory]
    [InlineData(true, false, null, false, true)]
    [InlineData(false, false, null, false, false)]
    [InlineData(true, true, null, false, false)]
    [InlineData(true, false, "settings", false, false)]
    [InlineData(true, false, null, true, false)]
    public void StudyTouchRequiresAnUnobstructedPendingGuess(
        bool awaitingGuess,
        bool drawerExpanded,
        string? openPanelId,
        bool hasPopup,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            FullRunReplayStudyController.CanReadTouchInput(
                awaitingGuess,
                drawerExpanded,
                openPanelId,
                hasPopup
            )
        );

    private sealed class Quiz
    {
        public readonly FullRunReplayStep[] Steps;
        public readonly FullRunReplayStudyController Study;
        public FullRunReplayHudSnapshot Snapshot = null!;

        public Quiz(params FullRunReplayStepKind[] kinds)
        {
            Steps = kinds
                .Prepend(Setup)
                .Select(
                    (kind, i) =>
                        new FullRunReplayStep(
                            i,
                            3,
                            5,
                            "Encounter",
                            kind,
                            null,
                            null,
                            $"id{i}",
                            null,
                            [],
                            false
                        )
                )
                .ToArray();
            Study = new(() => Snapshot, i => Steps[i], new());
            Go(0);
            Study.Toggle();
        }

        public void Go(int i) =>
            Snapshot = new(
                FullRunReplayPhase.Ready,
                i,
                Steps.Length,
                Steps[i],
                Steps.ElementAtOrDefault(i + 1),
                null
            );

        public string? Hint => Study.TargetHint(false, _ => true)?.InstanceId;
        public string? Text => Study.Preview(false, false, id => id == "id1" ? "Hook" : "Lens");
    }

    [Fact]
    public void StudyOnlyAsksForDecisionsAndSkipsConsecutiveMoves()
    {
        var q = new Quiz(
            SelectEncounter,
            SelectItem,
            SelectSkill,
            SellCard,
            CommitToPedestal,
            Reroll,
            ExitState,
            MoveItem,
            MoveItem,
            PvpCombat,
            PveCombat,
            EndRun,
            AbandonRun,
            ServerUpdate
        );
        Assert.False(FullRunReplayStudyController.IsDecisionStep(null));
        Assert.Equal(
            new[] { 1, 2, 3, 4, 5, 6, 7 },
            q.Steps.Where(FullRunReplayStudyController.IsDecisionStep).Select(s => s.Index)
        );
        q.Go(7);
        Assert.True(q.Study.Tick(0));
        q.Go(8);
        Assert.True(q.Study.Tick(0));
        q.Go(9);
        Assert.False(q.Study.Tick(30));
        q.Go(7);
        q.Snapshot = q.Snapshot with { Phase = FullRunReplayPhase.Stepping };
        Assert.False(q.Study.Tick(20));
        q.Snapshot = q.Snapshot with
        {
            Phase = FullRunReplayPhase.Ready,
            CurrentStep = q.Steps[10] with
            {
                PvpBattle = new("battle", 3, 5, "Kai", "Mak", "win", true),
            },
        };
        Assert.False(q.Study.Tick(20));
        q.Study.Toggle();
        q.Go(7);
        Assert.False(q.Study.Tick(20));
    }

    [Fact]
    public void StudySuppressesBothHintsAndPromptsUntilFirstAnswerThenAdvancesOnce()
    {
        var q = new Quiz(SelectItem, SellCard);
        Assert.Equal("0/0", q.Study.Score);
        Assert.Null(q.Hint);
        Assert.Equal("Your turn: click a card, Reroll, or Leave", q.Text);
        Assert.Equal(
            "轮到你决策：点卡牌预览后选择 / 刷新 / 离开",
            q.Study.Preview(true, true, _ => throw new Exception())
        );
        q.Study.SubmitGuess(new(SelectItem, "id1"));
        Assert.Equal(Match, q.Study.Verdict);
        Assert.Equal("id1", q.Hint);
        Assert.Equal("Match! Buy Hook", q.Text);
        Assert.False(q.Study.Tick(.75f));
        Assert.True(q.Study.Tick(.05f));
        Assert.False(q.Study.Tick(3));
        q.Go(1);
        q.Study.SubmitGuess(new(SelectItem, "id2", "Anchor"));
        Assert.Equal(Mismatch, q.Study.Verdict);
        Assert.Equal("id2", q.Hint);
        Assert.Equal("Miss · You: Buy Anchor | Actual: Sell Lens", q.Text);
        Assert.Equal(0, q.Study.Streak);
        Assert.False(q.Study.Tick(30));
        q.Go(0);
        q.Study.SubmitGuess(new(Reroll, null));
        q.Study.RevealAnswer();
        Assert.Equal(Match, q.Study.Verdict);
        Assert.Equal("1/2 · 50%", q.Study.Score);
        Assert.Equal(1, q.Study.Wrong);
        Assert.Equal(0, q.Study.Revealed);
    }

    [Fact]
    public void StudyRevealedLeaveFocusClearsOnTheNextQuestion()
    {
        var q = new Quiz(ExitState, SelectEncounter);
        var adapter = new FakeHighlightAdapter { FocusIndicatorAvailable = true };
        var exit = adapter.Cards["exit"] = new FakeCard();
        var highlight = new FullRunReplayHighlightCoordinator<
            FakeCard,
            FakeEncounterVfx,
            FakeCardVfx
        >(adapter);
        Assert.False(highlight.UpdateHint(q.Study.TargetHint(false, _ => true)));
        q.Study.RevealAnswer();
        Assert.True(highlight.UpdateHint(q.Study.TargetHint(false, _ => true)));
        Assert.Same(exit, adapter.FocusTarget);
        q.Go(1);
        Assert.False(highlight.UpdateHint(q.Study.TargetHint(false, _ => true)));
        Assert.Null(adapter.FocusTarget);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuizPreviewsKeepBothChoicesAndAvoidMissingGlyphs(bool zh)
    {
        var q = new Quiz(SelectEncounter, SelectItem, SellCard, SelectSkill, ExitState, EndRun);
        string Preview()
        {
            var text = q.Study.Preview(
                zh,
                false,
                id =>
                    id switch
                    {
                        "id1" => "Curio",
                        "id2" => "Hook",
                        "id3" => "Saw",
                        "id4" => "Lens",
                        _ => null,
                    }
            );
            Assert.NotNull(text);
            Assert.DoesNotContain(text, c => "✓✗≈⏸●".Contains(c));
            return text;
        }

        q.Study.SubmitGuess(new(SelectEncounter, "other", "Ande"));
        Assert.Equal(
            zh ? "不同 · 你选：Ande ｜ 原局：Curio" : "Miss · You: Ande | Actual: Curio",
            Preview()
        );
        q.Go(1);
        q.Study.SubmitGuess(new(SellCard, "id3"));
        Assert.Equal(
            zh
                ? "顺序差异 · 原局先买 Hook，稍后也选了卖 Saw"
                : "Order diff · Actual Buy Hook first, Sell Saw later",
            Preview()
        );
        q.Go(2);
        q.Study.SubmitGuess(new(SellCard, "id3"));
        Assert.Equal(zh ? "一致！原局也选了 卖 Saw" : "Match! Sell Saw", Preview());
        q.Go(3);
        q.Study.RevealAnswer();
        Assert.Equal(zh ? "答案：技能 Lens" : "Answer: Skill Lens", Preview());
        q.Go(4);
        q.Study.SubmitGuess(new(Reroll, null));
        Assert.Equal(
            zh ? "不同 · 你选：刷新 ｜ 原局：离开" : "Miss · You: Reroll | Actual: Leave",
            Preview()
        );
        q.Go(6);
        Assert.StartsWith(zh ? "跟打完成" : "Quiz complete", Preview());
    }

    [Fact]
    public void StudyRevealDoesNotPenalizeOrAdvance()
    {
        var q = new Quiz(SelectSkill);
        q.Study.RevealAnswer();
        Assert.Equal(Reveal, q.Study.Verdict);
        Assert.Equal("id1", q.Hint);
        Assert.Equal("Answer: Skill Hook", q.Text);
        Assert.Equal(1, q.Study.Revealed);
        Assert.Equal(0, q.Study.Wrong);
        Assert.Equal(0, q.Study.Answered);
        Assert.False(q.Study.Tick(12));
    }

    [Theory]
    [InlineData(SelectItem)]
    [InlineData(SellCard)]
    public void StudyLaterInVisitPreservesStreakAndHolds(FullRunReplayStepKind kind)
    {
        var q = new Quiz(SelectEncounter, SelectItem, MoveItem, kind);
        q.Study.SubmitGuess(new(SelectEncounter, "id1"));
        q.Go(1);
        q.Study.SubmitGuess(new(kind, "id4", "Saw"));
        Assert.Equal(OrderDifference, q.Study.Verdict);
        Assert.Equal(1, q.Study.OrderDifferences);
        Assert.Equal(0, q.Study.Wrong);
        Assert.Equal(1, q.Study.Streak);
        Assert.Equal("id2", q.Hint);
        Assert.Contains("Buy Lens first", q.Text);
        Assert.Contains("Saw later", q.Text);
        Assert.False(q.Study.Tick(12));
    }

    [Theory]
    [InlineData(Reroll, 3, 5)]
    [InlineData(ExitState, 3, 5)]
    [InlineData(SelectEncounter, 3, 5)]
    [InlineData(PvpCombat, 3, 5)]
    [InlineData(PveCombat, 3, 5)]
    [InlineData(EndRun, 3, 5)]
    [InlineData(MoveItem, 4, 5)]
    [InlineData(MoveItem, 3, 6)]
    public void StudyVisitStopsAtFirstBoundary(FullRunReplayStepKind barrier, int day, int hour)
    {
        var q = new Quiz(SellCard, barrier, SelectItem);
        q.Steps[2] = q.Steps[2] with { Day = day, Hour = hour };
        q.Study.SubmitGuess(new(SelectItem, "id3"));
        Assert.Equal(Mismatch, q.Study.Verdict);
    }

    [Fact]
    public void StudyTouchStagesReplacesConfirmsAndDoubleTapsOnlyWithinWindow()
    {
        var q = new Quiz(SelectSkill, SelectItem);
        var first = new FullRunReplayStudyGuess(SelectSkill, "id1");
        q.Study.Tap(first, 1, _ => null);
        q.Study.Tap(first, 1.46f, _ => null);
        Assert.Equal(first, q.Study.PendingCandidate);
        q.Study.Tap(first, 1.9f, _ => null);
        Assert.Equal(Match, q.Study.Verdict);
        Assert.Null(q.Study.PendingCandidate);
        q.Go(1);
        q.Study.Tap(first, 2, _ => null);
        q.Study.Tap(new(SelectItem, "other"), 2.1f, _ => null);
        Assert.True(q.Study.AwaitingGuess);
        q.Study.Confirm(id => id == "id2" ? " Lens " : "lens");
        Assert.Equal(Match, q.Study.Verdict);
        Assert.Equal(2, q.Study.Matched);
    }

    [Fact]
    public void StudyEmptyNamesAndSameNamedOwnedItemsDontMatch()
    {
        var q = new Quiz(SelectItem, SellCard, CommitToPedestal);
        q.Study.SubmitGuess(new(SelectItem, "other"), _ => " ");
        q.Go(1);
        q.Study.SubmitGuess(new(SellCard, "other"), _ => "Boot");
        q.Go(2);
        q.Study.SubmitGuess(new(CommitToPedestal, null));
        Assert.Equal(3, q.Study.Wrong);
    }

    [Fact]
    public void StudySummaryGroupsByRecordedDecisionAndExcludesReveals()
    {
        var q = new Quiz(
            SelectEncounter,
            SelectItem,
            SelectItem,
            SelectSkill,
            SellCard,
            CommitToPedestal,
            Reroll,
            ExitState,
            EndRun
        );
        q.Study.SubmitGuess(new(SelectEncounter, "id1"));
        q.Go(1);
        q.Study.SubmitGuess(new(SelectItem, "id2"));
        q.Go(2);
        q.Study.SubmitGuess(new(ExitState, null));
        q.Go(3);
        q.Study.SubmitGuess(new(SelectSkill, "id4"));
        q.Go(4);
        q.Study.RevealAnswer();
        q.Go(5);
        q.Study.SubmitGuess(new(SellCard, "id6"));
        q.Go(6);
        q.Study.SubmitGuess(new(Reroll, null));
        q.Go(7);
        q.Study.SubmitGuess(new(ExitState, null));
        q.Go(9);
        Assert.Equal(
            "Quiz complete · 5/7 · 71% · Encounters 1/1 · Items 1/2 · Skills 1/1 · Sell/Upgrade 0/1 · Reroll/Leave 2/2",
            q.Text
        );
        Assert.Equal(
            "跟打完成 · 命中 5/7 · 71% · 遭遇 1/1 · 买拿 1/2 · 技能 1/1 · 卖/强化 0/1 · 刷新/离开 2/2",
            q.Study.Preview(true, true, _ => null)
        );
    }

    [Theory]
    [InlineData("Choice", false, false, false, SelectEncounter)]
    [InlineData("Encounter", true, false, false, SelectEncounter)]
    [InlineData("Encounter", false, false, true, SellCard)]
    [InlineData("Loot", false, false, true, SellCard)]
    [InlineData("Encounter", false, false, false, SelectItem)]
    [InlineData("Loot", false, false, false, SelectItem)]
    [InlineData("LevelUp", false, true, false, SelectSkill)]
    [InlineData("Pedestal", false, false, true, CommitToPedestal)]
    public void StudyClassifiesCard(
        string state,
        bool encounter,
        bool skill,
        bool owned,
        FullRunReplayStepKind kind
    )
    {
        Assert.Equal(
            new FullRunReplayStudyGuess(kind, "c72", "Belt"),
            FullRunReplayStudyClassifier.Classify("c72", "Belt", state, encounter, skill, owned)
        );
    }

    [Fact]
    public void StudyIgnoresOwnedSkillsAndOffersOnlyBoardActions()
    {
        Assert.Null(
            FullRunReplayStudyClassifier.Classify(
                "mine",
                "Rush",
                "LevelUp",
                false,
                true,
                false,
                true
            )
        );
        var q = new Quiz(SelectItem);
        Assert.True(q.Study.CanLeave);
        Assert.True(q.Study.CanReroll);
        q.Steps[0] = q.Steps[0] with { StateName = "Loot" };
        q.Go(0);
        Assert.True(q.Study.CanLeave);
        Assert.False(q.Study.CanReroll);
        q.Steps[0] = q.Steps[0] with { StateName = "Choice" };
        q.Go(0);
        Assert.False(q.Study.CanLeave);
        Assert.False(q.Study.CanReroll);
    }

    [Fact]
    public async Task StudyTransportDisablesAutoRestoresPreviewAndCancelsOnManualNavigation()
    {
        var session = new FullRunReplaySession(new Host());
        try
        {
            await session.StartAsync(Run());
            var t = new FullRunReplayTransport(session, () => Task.CompletedTask);
            t.Auto.Toggle();
            t.Study.Toggle();
            Assert.False(t.Auto.Playing);
            t.Auto.Toggle();
            Assert.False(t.Auto.Playing);
            Assert.Null(t.Study.TargetHint(false, _ => true));
            t.Study.Toggle();
            Assert.Equal("forge", t.Study.TargetHint(false, _ => true)?.InstanceId);
            t.Study.Toggle();
            t.Study.SubmitGuess(new(SelectEncounter, "forge"));
            t.Scrub(0, false);
            t.Scrub(0, true);
            t.Tick(10);
            Assert.Equal(0, session.Snapshot.CurrentIndex);
            t.Next();
            t.Tick(0);
            Assert.Equal(2, session.Snapshot.CurrentIndex);
            t.Previous();
            Assert.Equal(0, session.Snapshot.CurrentIndex);
            t.Reset();
            Assert.False(t.Study.Enabled);
            Assert.Equal(0, t.Study.Answered);
        }
        finally
        {
            await session.ExitAsync();
        }
    }
}
