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
        public StudyFeedback? Feedback =>
            Study.Feedback(false, false, id => id == "id1" ? "Hook" : "Lens");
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
        Assert.True(q.Study.CanReveal);
        q.Study.SubmitGuess(new(SelectItem, "id1"));
        Assert.Equal(Match, q.Study.Verdict);
        Assert.Equal("id1", q.Hint);
        Assert.Equal("Buy Hook", q.Feedback!.Details);
        Assert.False(q.Study.Tick(.75f));
        Assert.True(q.Study.Tick(.05f));
        Assert.False(q.Study.Tick(3));
        q.Go(1);
        q.Study.SubmitGuess(new(SelectItem, "id2", "Anchor"));
        Assert.Equal(Mismatch, q.Study.Verdict);
        Assert.Equal("id2", q.Hint);
        Assert.Equal("You: Buy Anchor\nActual: Sell Lens", q.Feedback!.Details);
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

    [Theory]
    [InlineData(false, false, "Your move", "Drag items · Click Reroll/Leave")]
    [InlineData(false, true, "Your move", "Drag items · Tap Reroll/Leave")]
    [InlineData(true, false, "轮到你决策", "拖牌买卖 · 点技能/刷新/离开")]
    [InlineData(true, true, "轮到你决策", "拖牌买卖 · 点技能/刷新/离开")]
    public void ShopQuizGuidesBoardInput(bool zh, bool touch, string headline, string details)
    {
        var q = new Quiz(SelectItem);
        var feedback = q.Study.Feedback(zh, touch, _ => throw new Exception())!;
        Assert.DoesNotContain(feedback.Headline + feedback.Details, c => "✓✗≈⏸●▸◂▾▴".Contains(c));
        Assert.Equal(new StudyFeedback(headline, "0/0", details), feedback);
    }

    [Theory]
    [InlineData("Loot", false, false, "Drag items · Click pick or Leave")]
    [InlineData("LevelUp", false, true, "Drag items · Tap pick or Leave")]
    [InlineData("Loot", true, true, "拖物品 · 点选项或离开")]
    [InlineData("Pedestal", false, true, "Drag item up · or Leave")]
    [InlineData("Pedestal", true, false, "拖牌强化/出售 · 或点离开")]
    public void QuizGuidesAvailableActions(string state, bool zh, bool touch, string details)
    {
        var q = new Quiz(SelectItem);
        q.Steps[0] = q.Steps[0] with { StateName = state };
        q.Go(0);
        Assert.Equal(
            new StudyFeedback(zh ? "轮到你决策" : "Your move", "0/0", details),
            q.Study.Feedback(zh, touch, _ => null)
        );
    }

    [Theory]
    [InlineData(Reroll, "Pick: Reroll", "选：刷新")]
    [InlineData(ExitState, "Pick: Leave", "选：离开")]
    public void StudyTouchConfirmsBoardButtonWithoutCardId(
        FullRunReplayStepKind kind,
        string en,
        string zh
    )
    {
        var q = new Quiz(kind);
        q.Steps[1] = q.Steps[1] with { TargetInstanceId = null };
        q.Go(0);
        q.Study.Tap(new(kind, null), 1, _ => throw new Exception());
        Assert.True(q.Study.AwaitingGuess);
        Assert.Equal(en, q.Study.Feedback(false, true, _ => throw new Exception())!.Confirm);
        Assert.Equal(zh, q.Study.Feedback(true, true, _ => throw new Exception())!.Confirm);
        q.Study.Confirm(_ => throw new Exception());
        Assert.Equal(Match, q.Study.Verdict);
        Assert.Null(q.Study.PendingCandidate);
    }

    [Theory]
    [InlineData(false, "LEAVE")]
    [InlineData(true, "离开")]
    public void ReplayAndRevealedQuizShareLeaveBadge(bool zh, string label)
    {
        var q = new Quiz(ExitState);
        q.Steps[1] = q.Steps[1] with { TargetInstanceId = null };
        q.Go(0);
        var hint = FullRunReplayTargetHint.From(q.Steps[1], zh);
        Assert.NotNull(hint);
        Assert.Equal(ExitState, hint.Value.Kind);
        Assert.Null(hint.Value.InstanceId);
        Assert.Equal(
            new FullRunReplayActionBadge(FullRunReplayActionTag.Leave, label),
            hint.Value.Badge
        );
        Assert.Equal(hint, q.Snapshot.TargetHint(zh));
        q.Study.RevealAnswer();
        Assert.Equal(hint, q.Study.TargetHint(zh, _ => true));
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
            var feedback = q.Study.Feedback(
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
            Assert.NotNull(feedback);
            Assert.False(q.Study.CanReveal);
            var text = feedback.Headline + "\n" + feedback.Details;
            foreach (var open in new[] { true, false })
            {
                var controls =
                    FullRunReplayHudText.FormatDayToggle(q.Steps[0], true, open)
                    + FullRunReplayHudText.Replay(zh)
                    + FullRunReplayHudText.Quiz(zh)
                    + FullRunReplayHudText.Reveal(zh)
                    + FullRunReplayHudText.Auto(open, zh)
                    + FullRunReplayHudText.Collapse
                    + FullRunReplayHudText.Tab(7)
                    + FullRunReplayHudText.FormatNextButton(q.Snapshot, zh);
                Assert.DoesNotContain(controls, c => "✓✗≈⏸●▸◂▾▴".Contains(c));
            }
            Assert.DoesNotContain(text, c => "✓✗≈⏸●▸◂▾▴".Contains(c));
            return text;
        }

        q.Study.SubmitGuess(new(SelectEncounter, "other", "Ande"));
        Assert.Equal(
            zh ? "不同\n你选：Ande\n原局：Curio" : "Miss\nYou: Ande\nActual: Curio",
            Preview()
        );
        q.Go(1);
        q.Study.SubmitGuess(new(SellCard, "id3"));
        Assert.Equal(
            zh
                ? "顺序差异\n你选：卖 Saw\n原局：买 Hook"
                : "Order diff\nYou: Sell Saw\nActual: Buy Hook",
            Preview()
        );
        q.Go(2);
        q.Study.SubmitGuess(new(SellCard, "id3"));
        Assert.Equal(zh ? "一致\n卖 Saw" : "Match\nSell Saw", Preview());
        q.Go(3);
        q.Study.RevealAnswer();
        Assert.Equal(zh ? "答案\n技能 Lens" : "Answer\nSkill Lens", Preview());
        q.Go(4);
        q.Study.SubmitGuess(new(Reroll, null));
        Assert.Equal(
            zh ? "不同\n你选：刷新\n原局：离开" : "Miss\nYou: Reroll\nActual: Leave",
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
        Assert.Equal("Skill Hook", q.Feedback!.Details);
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
        Assert.Contains("Actual: Buy Lens", q.Feedback!.Details);
        Assert.Contains(kind == SellCard ? "You: Sell Saw" : "You: Buy Saw", q.Feedback!.Details);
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
        Assert.True(q.Study.CanReveal);
        Assert.Equal(
            new StudyFeedback("Confirm pick", "0/0", Confirm: "Pick: Lens"),
            q.Study.Feedback(false, true, _ => "Lens")
        );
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
        Assert.Equal("5/7 · 71%", q.Feedback!.Score);
        Assert.Equal(
            "Encounters 1/1 · Items 1/2 · Skills 1/1 · Sell/Upgrade 0/1 · Reroll/Leave 2/2",
            q.Feedback!.Details
        );
        Assert.Equal(
            "遭遇 1/1 · 买拿 1/2 · 技能 1/1 · 卖/强化 0/1 · 刷新/离开 2/2",
            q.Study.Feedback(true, true, _ => null)!.Details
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
        Assert.True(q.Study.CanReveal);
        foreach (var zh in new[] { true, false })
        {
            var feedback = q.Study.Feedback(zh, false, _ => null)!;
            Assert.Equal(zh ? "点击卡牌选择" : "Click a card", feedback.Headline);
            Assert.Equal("0/0", feedback.Score);
            Assert.Null(feedback.Confirm);
            Assert.Contains(zh ? "揭晓" : "Reveal", feedback.Details);
            Assert.DoesNotContain(feedback.Details, c => "✓✗≈⏸●▸◂▾▴".Contains(c));
        }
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
            t.SetMode(FullRunReplayMode.Replay);
            Assert.True(t.Auto.Playing);
            t.SetMode(FullRunReplayMode.Quiz);
            Assert.Equal(FullRunReplayMode.Quiz, t.Mode);
            Assert.False(t.Auto.Playing);
            t.Study.Tap(new(SelectEncounter, "forge"), 1, _ => null);
            t.SetMode(FullRunReplayMode.Quiz);
            Assert.NotNull(t.Study.PendingCandidate);
            t.Auto.Toggle();
            Assert.False(t.Auto.Playing);
            Assert.Null(t.Study.TargetHint(false, _ => true));
            t.SetMode(FullRunReplayMode.Replay);
            Assert.Equal(FullRunReplayMode.Replay, t.Mode);
            t.Auto.Toggle();
            Assert.True(t.Auto.Playing);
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
            t.SetMode(FullRunReplayMode.Replay);
            t.SetMode(FullRunReplayMode.Quiz);
            Assert.Equal(1, t.Study.Answered);
            t.Reset();
            Assert.Equal(FullRunReplayMode.Replay, t.Mode);
            Assert.False(t.Study.Enabled);
            Assert.Equal(0, t.Study.Answered);
        }
        finally
        {
            await session.ExitAsync();
        }
    }
}
