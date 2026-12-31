using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using Xunit;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;
using static BazaarPlusPlus.Game.FullRunReplay.StudyCardOrigin;

public sealed class FullRunStudyDragTests
{
    private readonly FullRunReplayStudyDragTracker tracker = new();
    private int probes;

    private StudyPointerOutcome Frame(
        float y,
        StudyPointerTarget? press = null,
        bool release = false,
        float x = 317,
        StudyDragZoneProbe zone = default,
        bool zh = false,
        bool lost = false
    ) =>
        tracker.Update(
            press != null,
            !release && !lost,
            release,
            x,
            y,
            900,
            446,
            zh,
            () => press ?? throw new Exception("Target read after press"),
            () =>
            {
                probes++;
                return zone;
            }
        );

    private static StudyPointerTarget Item(StudyCardOrigin origin, string state = "Encounter") =>
        FullRunReplayStudyClassifier.ClassifyTarget(
            "id17",
            "Belt",
            state,
            false,
            false,
            origin != ShopOrLootItem,
            isInStash: origin == OwnedStashItem
        )!;

    [Theory]
    [InlineData(410, true)]
    [InlineData(520, false)]
    [InlineData(690, false)]
    public void ItemReleasedOnSecondFrameRequiresDeliberateDrop(float endY, bool commits)
    {
        Frame(697, Item(ShopOrLootItem));
        var outcome = Frame(endY, release: true);
        Assert.Equal(commits ? SelectItem : (FullRunReplayStepKind?)null, outcome.Guess?.Kind);
        Assert.Equal(commits, outcome.IsDragCommit);
    }

    [Theory]
    [InlineData(ShopOrLootItem)]
    [InlineData(OwnedHandItem)]
    [InlineData(OwnedStashItem)]
    public void ItemsNeverSubmitOnClick(StudyCardOrigin origin)
    {
        var target = Item(origin);
        Assert.Equal(origin, target.Origin);
        Assert.Equal(default, Frame(573, target));
        Assert.Equal(default, Frame(580, x: 328));
        Assert.Equal(default, Frame(579, release: true));
        Assert.Equal(default, Frame(573, target, release: true));
        Assert.Equal(0, probes);
    }

    [Theory]
    [InlineData("Encounter", false, "▼ Drag down to buy", "▼ Release to buy")]
    [InlineData("Encounter", true, "▼ 拖到下方购买", "▼ 松手购买")]
    [InlineData("Loot", false, "▼ Drag down to loot", "▼ Release to loot")]
    [InlineData("LevelUp", true, "▼ 拖到下方拾取", "▼ 松手拾取")]
    public void BuyOrLoot(string state, bool zh, string hint, string ready)
    {
        Frame(697, Item(ShopOrLootItem, state));
        Assert.Equal(
            new StudyDragVisual(331, 447, hint + " · Belt", false),
            Frame(447, x: 331, zh: zh).Drag
        );
        Assert.Equal(
            new StudyDragVisual(303, 446, ready + " · Belt", true),
            Frame(446, x: 303, zh: zh).Drag
        );
        Assert.Equal(
            new StudyPointerOutcome(new(SelectItem, "id17", "Belt"), true, null),
            Frame(423, release: true)
        );
        Assert.False(tracker.IsDragging);
        Assert.Equal(3, probes);
    }

    [Theory]
    [InlineData(ShopOrLootItem, "Loot", 642, 529, false, false, true, SelectItem)]
    [InlineData(ShopOrLootItem, "Encounter", 642, 447, false, false, false, null)]
    [InlineData(ShopOrLootItem, "Encounter", 481, 437, false, false, true, null)]
    [InlineData(OwnedHandItem, "Encounter", 279, 446, false, false, false, SellCard)]
    [InlineData(OwnedHandItem, "Encounter", 279, 324, false, true, false, SellCard)]
    [InlineData(OwnedHandItem, "Encounter", 279, 279, false, true, false, null)]
    [InlineData(OwnedHandItem, "Encounter", 279, 131, false, true, false, null)]
    [InlineData(OwnedHandItem, "Pedestal", 279, 740, true, true, false, CommitToPedestal)]
    [InlineData(OwnedHandItem, "Pedestal", 279, 410, true, false, false, CommitToPedestal)]
    [InlineData(OwnedHandItem, "Pedestal", 279, 575, false, true, false, SellCard)]
    [InlineData(OwnedHandItem, "Pedestal", 279, 701, false, false, false, CommitToPedestal)]
    [InlineData(OwnedHandItem, "Pedestal", 279, 702, false, false, false, SellCard)]
    [InlineData(OwnedStashItem, "Encounter", 571, 647, false, false, false, null)]
    [InlineData(OwnedStashItem, "Encounter", 571, 648, false, false, false, SellCard)]
    [InlineData(OwnedStashItem, "Encounter", 571, 628, false, true, false, SellCard)]
    [InlineData(OwnedStashItem, "Encounter", 571, 342, false, true, false, null)]
    [InlineData(OwnedStashItem, "Encounter", 693, 737, false, false, false, null)]
    [InlineData(OwnedStashItem, "Pedestal", 571, 736, false, false, false, CommitToPedestal)]
    [InlineData(OwnedStashItem, "Pedestal", 571, 736, false, true, false, SellCard)]
    [InlineData(OwnedStashItem, "Pedestal", 571, 628, true, false, false, CommitToPedestal)]
    public void ReleaseRechecksDestination(
        StudyCardOrigin origin,
        string state,
        float start,
        float end,
        bool pedestal,
        bool sell,
        bool storage,
        FullRunReplayStepKind? expected
    )
    {
        Frame(start, Item(origin, state));
        Assert.NotNull(Frame(start, x: 396).Drag);
        var result = Frame(end, release: true, x: 417, zone: new(pedestal, sell, storage));
        Assert.Equal(expected, result.Guess?.Kind);
        Assert.Equal(expected.HasValue, result.IsDragCommit);
        Assert.Null(result.Drag);
        Assert.False(tracker.IsDragging);
    }

    [Theory]
    [InlineData(
        false,
        "▲ Drag up to sell",
        "▲ Drag to pedestal or sell",
        "▲ Release to sell",
        "▲ Release to upgrade"
    )]
    [InlineData(true, "▲ 拖到上方出售", "▲ 拖到附魔台或上方出售", "▲ 松手出售", "▲ 松手强化")]
    public void OwnedHintsReflectDestination(
        bool zh,
        string sell,
        string pedestal,
        string ready,
        string upgrade
    )
    {
        foreach (var state in new[] { "Loot", "Pedestal" })
        {
            Frame(285, Item(OwnedHandItem, state) with { Guess = new(SellCard, "id17", " ") });
            Assert.Equal(state == "Loot" ? sell : pedestal, Frame(312, zh: zh).Drag?.Label);
            Assert.Equal(state == "Loot" ? ready : upgrade, Frame(548, zh: zh).Drag?.Label);
            Assert.Equal(ready, Frame(756, zh: zh).Drag?.Label);
        }
    }

    [Theory]
    [InlineData(SelectEncounter)]
    [InlineData(SelectSkill)]
    [InlineData(Reroll)]
    [InlineData(ExitState)]
    public void ClickRequiresStayingWithinDeadzone(FullRunReplayStepKind kind)
    {
        var target = new StudyPointerTarget(ClickTarget, new(kind, "id81"), "Encounter");
        Frame(614, target);
        Assert.Equal(
            new StudyPointerOutcome(target.Guess, false, null),
            Frame(614, release: true, x: 334)
        );
        Assert.Equal(target.Guess, Frame(614, target, release: true).Guess);
        Frame(614, target);
        Assert.Equal(default, Frame(614, x: 335));
        Assert.Equal(default, Frame(614, release: true));
        Frame(614, target);
        Assert.Equal(default, Frame(632, release: true));
        Assert.Equal(0, probes);
    }

    [Fact]
    public void ClassificationKeepsMonstersAndSkillOffersClickable()
    {
        Assert.Equal(
            ClickTarget,
            FullRunReplayStudyClassifier
                .ClassifyTarget("c", "Wolf", "Choice", false, false, false)
                ?.Origin
        );
        Assert.Equal(OwnedHandItem, Item(OwnedHandItem, "Choice").Origin);
        Assert.Equal(
            ClickTarget,
            FullRunReplayStudyClassifier
                .ClassifyTarget("s", "Rush", "LevelUp", false, true, false)
                ?.Origin
        );
        Assert.Null(
            FullRunReplayStudyClassifier.ClassifyTarget(
                "s",
                "Rush",
                "LevelUp",
                false,
                true,
                false,
                true
            )
        );
    }

    [Fact]
    public void CancelAndLostReleaseClearGesture()
    {
        Frame(634, Item(ShopOrLootItem));
        Frame(432);
        Assert.True(tracker.IsDragging);
        tracker.Cancel();
        Assert.False(tracker.IsDragging);
        Assert.Equal(default, Frame(421, release: true));
        Frame(263, Item(OwnedHandItem));
        Frame(451);
        Assert.Equal(SellCard, Frame(463, lost: true).Guess?.Kind);
        Assert.False(tracker.IsDragging);
        Assert.Equal(default, Frame(463, release: true));
    }

    [Fact]
    public void MissingBoardUsesMidpointAndShortScreensKeepMinimumTravel()
    {
        var target = Item(ShopOrLootItem);
        Assert.Null(
            FullRunReplayStudyDragTracker.EvaluateDrop(target, 288, 251, 500, null, default)
        );
        Assert.Null(
            FullRunReplayStudyDragTracker.EvaluateDrop(target, 285, 250, 500, null, default)
        );
        Assert.Equal(
            SelectItem,
            FullRunReplayStudyDragTracker.EvaluateDrop(target, 286, 250, 500, null, default)
        );
    }

    [Fact]
    public void TopDownReferenceUnitsConvertToBottomUpPixels()
    {
        var board = new TouchRect(197, 384, 782, 241);
        Assert.Equal(580f, board.ScreenTopY(900, 1080), 3);
        Assert.Equal(870f, board.ScreenTopY(1350, 1080), 3);
    }
}
