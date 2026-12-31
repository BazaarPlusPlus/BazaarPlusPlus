using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel;
using Xunit;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

public sealed partial class FullRunReplayTests
{
    private static readonly FullRunReplayStep Shop = new(
        3,
        4,
        2,
        "Encounter",
        SellCard,
        null,
        null,
        "dust",
        null,
        [],
        false
    );
    private static readonly FullRunReplayHudSnapshot Navigation = new(
        Ready,
        2,
        9,
        Shop with
        {
            Index = 2,
            Kind = Setup,
        },
        Shop,
        null
    );

    [Theory]
    [InlineData(SelectItem, "Encounter", FullRunReplayActionTag.Buy, "买", "BUY")]
    [InlineData(SelectItem, "Loot", FullRunReplayActionTag.Loot, "拾取", "LOOT")]
    [InlineData(SellCard, "Encounter", FullRunReplayActionTag.Sell, "卖", "SELL")]
    [InlineData(MoveItem, "Encounter", FullRunReplayActionTag.Move, "移动", "MOVE")]
    [InlineData(CommitToPedestal, "Pedestal", FullRunReplayActionTag.Upgrade, "强化", "UPGRADE")]
    [InlineData(Reroll, "Encounter", FullRunReplayActionTag.Reroll, "刷新", "REROLL")]
    [InlineData(SelectSkill, "Choice", FullRunReplayActionTag.Skill, "技能", "SKILL")]
    public void StripUsesSemanticsWithoutWorldCoordinates(
        FullRunReplayStepKind kind,
        string state,
        FullRunReplayActionTag tag,
        string zh,
        string en
    )
    {
        var s = Navigation with { UpcomingStep = Shop with { Kind = kind, StateName = state } };
        Assert.Equal(
            new FullRunReplayActionBadge(tag, zh),
            FullRunReplayHudText.StripBadge(s, s.TargetHint(true, _ => false))
        );
        Assert.Equal(
            new FullRunReplayActionBadge(tag, en),
            FullRunReplayHudText.StripBadge(s, s.TargetHint(false, _ => false))
        );
        foreach (var phase in new[] { Starting, Stepping, Faulted, PlayingPve, PlayingPvp })
            Assert.Null(
                FullRunReplayHudText.StripBadge(s with { Phase = phase }, s.TargetHint(false))
            );
        Assert.Null(FullRunReplayHudText.StripBadge(s, null));
    }

    [Fact]
    public void PreviewTracksPhaseAndFinishedCombat()
    {
        var combat = Shop with
        {
            Kind = PvpCombat,
            PvpBattle = new("x", 4, 3, "Ava", "Jules", "win", true),
        };
        var s = Navigation with { CurrentStep = combat };
        var badge = FullRunReplayHudText.StripBadge(s, s.TargetHint(false));
        Assert.Equal("PvP", badge?.Label);
        Assert.Equal(
            "vs Ava (Jules) · Win",
            FullRunReplayHudText.WithoutBadge(FullRunReplayHudText.FormatPreview(s, false), badge)
        );
        Assert.Equal(
            "对战 Ava (Jules) · 胜",
            FullRunReplayHudText.WithoutBadge(FullRunReplayHudText.FormatPreview(s, true), badge)
        );
        var pve = Navigation with
        {
            UpcomingStep = Shop with { Kind = PveCombat, PveSummary = new(2, 5, "opponent", 74) },
        };
        var monster = FullRunReplayHudText.StripBadge(pve, null);
        Assert.Equal("PvE", monster?.Label);
        Assert.Equal(
            "Loss · 3.7s",
            FullRunReplayHudText.WithoutBadge(
                FullRunReplayHudText.FormatPreview(pve, false),
                monster
            )
        );
        Assert.Equal(
            "Sell: Dust",
            FullRunReplayHudText.FormatPreview(
                s with
                {
                    HasCompletedCurrentCombat = true,
                },
                false,
                _ => "Dust"
            )
        );
        Assert.Equal(
            "Loading full-run replay...",
            FullRunReplayHudText.FormatPreview(
                s with
                {
                    Phase = Starting,
                    CurrentStep = null,
                },
                false
            )
        );
        Assert.Equal(
            "跳转中...",
            FullRunReplayHudText.FormatPreview(s with { Phase = Stepping }, true)
        );
        Assert.Equal(
            "Missing battle. Step back or pick a day to recover",
            FullRunReplayHudText.FormatPreview(
                s with
                {
                    Phase = Faulted,
                    Status = new(FullRunReplayStatusCode.MissingBattle),
                },
                false
            )
        );
        Assert.Equal(
            "D4 · 4/9  Sell: Dust",
            FullRunReplayHudText.FormatScrub(Shop, 9, false, _ => "Dust")
        );
    }

    [Fact]
    public void PointerAndMilestonesUseSameEndpoints()
    {
        Assert.Equal(-1, ReplayTrack.Index(.72f, 0));
        Assert.Equal(0, ReplayTrack.Index(.99f, 1));
        Assert.Equal(0, ReplayTrack.Index(-.14f, 9));
        Assert.Equal(3, ReplayTrack.Index(.36f, 9));
        Assert.Equal(5, ReplayTrack.Index(.5625f, 9));
        Assert.Equal(8, ReplayTrack.Index(1.12f, 9));
        Assert.Equal(0, ReplayTrack.Position(0, 9));
        Assert.Equal(.375f, ReplayTrack.Position(3, 9));
        Assert.Equal(.875f, ReplayTrack.Position(7, 9));
        Assert.Equal(1, ReplayTrack.Position(8, 9));
    }

    [Fact]
    public async Task ScrubbingPreviewsWithoutApplyingAndCommitsOnce()
    {
        var host = new Host();
        var session = new FullRunReplaySession(host);
        var transport = new FullRunReplayTransport(session, () => session.ExitAsync());
        try
        {
            await session.StartAsync(Run());
            transport.Auto.Toggle();
            transport.Drawer.Toggle(2);
            transport.Scrub(.8f, false);
            transport.Scrub(.34f, false);
            Assert.False(transport.Auto.Playing);
            Assert.False(transport.Drawer.IsExpanded);
            Assert.Equal(SellCard, transport.Preview!.Kind);
            Assert.Empty(host.Applied);
            Assert.Equal(0, session.Snapshot.CurrentIndex);
            transport.Scrub(.44f, true);
            transport.Scrub(.9f, true);
            Assert.Null(transport.Preview);
            Assert.Equal(4, session.Snapshot.CurrentIndex);
            Assert.Equal(4, host.Applied.Count);
            foreach (
                var manual in new Action[]
                {
                    transport.Previous,
                    transport.Next,
                    transport.NextCombat,
                    transport.PreviousCombat,
                    () => transport.Day(1),
                    transport.Exit,
                }
            )
            {
                transport.Auto.Toggle();
                manual();
                Assert.False(transport.Auto.Playing);
            }
        }
        finally
        {
            await session.ExitAsync();
        }
    }

    [Fact]
    public void AutoWaitsForReadyAndNeverSkips()
    {
        const float before = 1.09f;
        var auto = new FullRunReplayAutoPlayController();
        auto.Toggle();
        Assert.True(auto.Playing);
        auto.Toggle();
        Assert.False(auto.Tick(Navigation, 5));
        auto.Toggle();
        Assert.False(auto.Tick(Navigation, before));
        Assert.True(auto.Tick(Navigation, .011f));
        foreach (var phase in new[] { PlayingPve, PlayingPvp, Stepping })
        {
            Assert.False(auto.Tick(Navigation with { Phase = phase, UpcomingStep = null }, 25));
            Assert.True(auto.Playing);
            Assert.False(auto.Tick(Navigation, before));
        }
        Assert.True(auto.Tick(Navigation, .011f));
        Assert.False(auto.Tick(Navigation with { UpcomingStep = null }, 4));
        Assert.False(auto.Playing);
        foreach (var phase in new[] { Idle, Exiting, Faulted })
        {
            auto.Toggle();
            Assert.False(auto.Tick(Navigation with { Phase = phase }, 3));
            Assert.False(auto.Playing);
        }
    }

    [Fact]
    public void BackRespectsBothHigherLayersAndDrawer()
    {
        Assert.Equal(ReplayBackAction.Pass, FullRunReplayTransport.Back(true, false, true));
        Assert.Equal(ReplayBackAction.Pass, FullRunReplayTransport.Back(false, true, false));
        Assert.Equal(ReplayBackAction.Collapse, FullRunReplayTransport.Back(false, false, true));
        Assert.Equal(ReplayBackAction.Exit, FullRunReplayTransport.Back(false, false, false));
    }

    [Theory]
    [InlineData(true, false, false, false, true, ReplayBackAction.Pass)]
    [InlineData(false, true, false, true, true, ReplayBackAction.Pass)]
    [InlineData(false, false, true, false, true, ReplayBackAction.Pass)]
    [InlineData(false, false, false, false, false, ReplayBackAction.Exit)]
    [InlineData(false, false, false, true, false, ReplayBackAction.Collapse)]
    public void DesktopEscapeReservesBothDrawerAndBoardForHud(
        bool popup,
        bool settings,
        bool overlay,
        bool expanded,
        bool passNative,
        ReplayBackAction action
    )
    {
        Assert.Equal(passNative, FullRunReplayTransport.PassNativeEscape(popup, settings, overlay));
        Assert.Equal(action, FullRunReplayTransport.Back(overlay, popup || settings, expanded));
    }

    [Theory]
    [InlineData(PlayingPvp)]
    [InlineData(PlayingPve)]
    public void DrawerCollapsesOnCombatEntryButStaysOpenAfterManualReopen(FullRunReplayPhase phase)
    {
        var transport = new FullRunReplayTransport(
            new FullRunReplaySession(new Host()),
            () => Task.CompletedTask
        );
        var combat = Navigation with { Phase = phase };
        transport.UpdateDrawer(Navigation);
        Assert.True(transport.Drawer.Toggle(6));
        transport.UpdateDrawer(combat);
        Assert.False(transport.Drawer.IsExpanded);
        Assert.True(combat.CanNavigate);
        Assert.True(transport.Drawer.Toggle(6));
        transport.UpdateDrawer(combat with { CurrentIndex = 3 });
        Assert.True(transport.Drawer.IsExpanded);
        transport.UpdateDrawer(Navigation);
        transport.UpdateDrawer(combat);
        Assert.False(transport.Drawer.IsExpanded);
    }

    [Fact]
    public void DayDrawerCanReopenForFaultRecovery()
    {
        var transport = new FullRunReplayTransport(
            new FullRunReplaySession(new Host()),
            () => Task.CompletedTask
        );
        transport.Drawer.Toggle(6);
        transport.UpdateDrawer(Navigation with { Phase = Stepping });
        Assert.True(transport.Drawer.IsExpanded);
        transport.UpdateDrawer(Navigation with { Phase = Faulted });
        Assert.False(transport.Drawer.IsExpanded);
        Assert.True(transport.Drawer.Toggle(6));
        Assert.True(transport.Drawer.TryCollapse());
        Assert.False(transport.Drawer.TryCollapse());
    }

    [Fact]
    public void KeyRepeatDelaysAndSkipsBusyFrames()
    {
        var repeat = new ReplayKeyRepeat();
        Assert.True(repeat.Press(true, true, 1, true));
        Assert.False(repeat.Press(false, true, 1.34f, true));
        Assert.True(repeat.Press(false, true, 1.36f, true));
        Assert.False(repeat.Press(false, true, 1.49f, true));
        Assert.False(repeat.Press(false, true, 1.51f, false));
        Assert.True(repeat.Press(false, true, 1.67f, true));
    }

    [Fact]
    public void GridShowsTwelveWholeDaysAndScrollsOnlyAfterSixteen()
    {
        Assert.Equal(4, ReplayDayGrid.Columns);
        Assert.Equal(3, new ReplayDayGrid(12).VisibleRows);
        Assert.Equal(0, new ReplayDayGrid(16).FirstRow(15));
        var grid = new ReplayDayGrid(21);
        Assert.Equal(6, grid.Rows);
        Assert.Equal(4, grid.VisibleRows);
        Assert.Equal(2, grid.FirstRow(20));
    }

    [Fact]
    public void CollapsingDismissesGridAndResetRestoresCard()
    {
        var transport = new FullRunReplayTransport(
            new FullRunReplaySession(new Host()),
            () => Task.CompletedTask
        );
        transport.Drawer.Toggle(12);
        transport.ToggleCard();
        Assert.True(transport.Collapsed);
        Assert.False(transport.Drawer.IsExpanded);
        transport.Reset();
        Assert.False(transport.Collapsed);
    }

    [Fact]
    public void ReplayOwnsDockAndBusyHistoryRejectsAnotherLaunch()
    {
        Assert.False(HudVisibility.DesktopDockButton(false, false, true, true, true));
        Assert.True(HudVisibility.DesktopDockButton(false, false, true, true, false));
        var view = new HistoryPanelViewModel { FullReplayEnabled = true };
        Assert.True(view.CanStartFullReplay);
        view.ReplayButtonBusy = true;
        Assert.False(view.CanStartFullReplay);
        view.ReplayButtonBusy = false;
        view.PageLoading = true;
        Assert.False(view.CanStartFullReplay);
    }
}
