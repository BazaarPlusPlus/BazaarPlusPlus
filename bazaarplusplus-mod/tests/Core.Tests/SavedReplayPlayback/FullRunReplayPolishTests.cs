using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Tests.SavedReplays;
using Xunit;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

public sealed partial class FullRunReplayTests
{
    [Theory]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    [InlineData(1440, 900)]
    [InlineData(1200, 900)]
    [InlineData(3440, 1440)]
    public void ReplayKeepsTheOriginalClockAndUsesOnlyTheSpaceToItsRight(float width, float height)
    {
        var scale = Math.Min(width / 1920, height / 1080);
        var center = width / 2;
        var half = 115 * scale;
        CombatStatusBarBounds Measure()
        {
            Assert.True(
                CombatStatusBarLayout.TryPlace(
                    center - half,
                    center + half,
                    12 + 63 * scale,
                    0,
                    width,
                    12,
                    height,
                    scale,
                    out var bar
                )
            );
            return bar;
        }

        Assert.False(FullRunReplayGuard.IsActive);
        var original = Measure();
        using var guard = FullRunReplayGuard.Begin("right-dock");
        var clock = Measure();
        var dock = FullRunDock.Place(clock, width, scale);
        Assert.Equal(original.CenterX, clock.CenterX);
        Assert.Equal(original, clock);
        Assert.Equal(center, clock.CenterX);
        Assert.True(dock.Left > clock.Right);
        Assert.True(dock.Left + dock.Width < width);
        Assert.Equal(FullRunDock.Gap * scale, dock.Left - clock.Right, .001f);
        Assert.Equal(FullRunDock.ReplayWidth * scale, dock.Width, .001f);
        Assert.Equal(clock.Height, dock.Height);
        Assert.Equal(clock.Bottom, dock.Bottom);
        CheckUpperRows(dock);
    }

    [Theory]
    [InlineData(580, 1)]
    [InlineData(261, .5f)]
    public void RightInsetShrinksTrackBeforeControls(float available, float expectedScale)
    {
        var clock = new CombatStatusBarBounds(761, 31, 218, 46);
        var right = clock.Right + 2 * FullRunDock.Gap + available;
        var dock = FullRunDock.Place(clock, right, 1);
        Assert.Equal(available, dock.Width);
        Assert.Equal(expectedScale, dock.Scale);
        Assert.True(dock.Left > clock.Right && dock.Left + dock.Width < right);
        Assert.Equal(clock.Bottom, dock.Bottom);
        CheckUpperRows(dock);
        Assert.Equal(clock.Height, dock.Height);
    }

    private static void CheckUpperRows(FullRunDock dock)
    {
        var action = dock.Upper(false);
        var drawer = dock.Upper(true);
        foreach (var upper in new[] { action, drawer })
        {
            Assert.Equal(dock.Left, upper.Left);
            Assert.Equal(dock.Left + dock.Width, upper.Left + upper.Width);
            Assert.Equal(dock.Scale, upper.Scale);
            Assert.Equal(dock.Bottom + dock.Height + 6 * dock.Scale, upper.Bottom, .001f);
        }
        Assert.Equal(30 * dock.Scale, action.Height);
        Assert.Equal(40 * dock.Scale, drawer.Height);
    }

    [Theory]
    [InlineData(12, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(int.MinValue, 444, 0)]
    [InlineData(-1, 444, 0)]
    [InlineData(0, 444, 1)]
    [InlineData(35, 444, 36)]
    [InlineData(443, 444, 444)]
    [InlineData(int.MaxValue, 444, 444)]
    [InlineData(0, 1, 1)]
    public void ProgressUsesTheDisplayedStepAndStaysInsideTheTrack(int index, int total, int step)
    {
        var hud = new FullRunReplayHudSnapshot(
            FullRunReplayPhase.Ready,
            index,
            total,
            null,
            null,
            null
        );
        Assert.Equal(step, hud.StepNumber);
        Assert.InRange(hud.StepProgress, 0f, 1f);
        Assert.Equal(total <= 0 ? 0f : (float)step / total, hud.StepProgress);
    }

    [Theory]
    [InlineData("Dooley (Bronze)", "Dooley", "Dooley (Bronze)")]
    [InlineData("DOOLEY", "Dooley", "DOOLEY")]
    [InlineData("Alice (Bronze)", "Dooley", "Alice (Bronze) (Dooley)")]
    [InlineData("Alice (Dooley)", "Dooley", "Alice (Dooley)")]
    [InlineData("Maker", "Mak", "Maker (Mak)")]
    [InlineData("Alice", null, "Alice")]
    public void PvpKeepsRankAndOnlyAddsMissingHeroNames(string name, string? hero, string expected)
    {
        var step = FullRunReplayTimelineBuilder.Build(Run(), Inspect).Steps[7] with
        {
            PvpBattle = new("battle", 1, 6, name, hero, null, true),
        };
        Assert.Equal($"PvP: vs {expected}", step.FormatUpcomingAction(false));
        Assert.Equal($"PvP：vs {expected}", step.FormatUpcomingAction(true));
    }

    [Fact]
    public void TheUpperRowSwitchesInPlaceAndRestoresTheActionOnCollapse()
    {
        var drawer = new FullRunReplayDrawerState();
        Assert.True(drawer.ShowAction);
        Assert.True(drawer.Toggle(12));
        Assert.False(drawer.ShowAction);
        Assert.False(drawer.Toggle(12));
        Assert.True(drawer.ShowAction);
        drawer.Toggle(12);
        drawer.OnDaySelected();
        Assert.True(drawer.ShowAction);
        drawer.Toggle(12);
        drawer.OnPhaseChanged(FullRunReplayPhase.PlayingPve);
        Assert.True(drawer.ShowAction);
    }

    [Theory]
    [InlineData(0, 160, 30, 180)]
    [InlineData(10, 145, 36, 220)]
    [InlineData(45, 155, 36, 220)]
    public void OpponentFrameClearsHealthFillAndStaysOnScreen(
        float bottom,
        float top,
        float bar,
        float ceiling
    )
    {
        var pivot = (top + bottom) / 2;
        var (scale, lift) = ReplayPortraitFit.AboveBar(pivot, bottom, top, bar, ceiling);
        Assert.InRange(scale, .01f, 1);
        Assert.True(pivot + lift + (bottom - pivot) * scale >= bar - .01f);
        Assert.True(pivot + lift + (top - pivot) * scale <= ceiling + .01f);
        if (bottom >= bar)
            Assert.Equal((1f, 0f), (scale, lift));
    }

    [Fact]
    public void PedestalKeepsTheUpgradedItemUntilTheNextChoiceIsVisible()
    {
        var step = FullRunReplayTimelineBuilder.Build(Run(), Inspect).Steps[1];
        var upgrade = step with { Kind = CommitToPedestal, TargetInstanceId = "card#00003" };
        var pick = step with { Kind = SelectEncounter, TargetInstanceId = "card#00135" };
        var snapshot = new FullRunReplayHudSnapshot(
            FullRunReplayPhase.Ready,
            93,
            444,
            upgrade,
            pick,
            null
        );
        Assert.Equal(
            new FullRunReplayTargetHint(CommitToPedestal, "card#00003", "UPGRADE"),
            snapshot.TargetHint(false, _ => false)
        );
        Assert.Equal(
            new FullRunReplayTargetHint(SelectEncounter, "card#00135", "PICK"),
            snapshot.TargetHint(false, _ => true)
        );
        var moving = snapshot with { Phase = FullRunReplayPhase.Stepping, UpcomingStep = upgrade };
        Assert.Null(moving.TargetHint(true));
        try
        {
            FullRunReplayGuard.LiveStep = upgrade;
            Assert.Equal("强化", moving.TargetHint(true)?.Label);
        }
        finally
        {
            FullRunReplayGuard.LiveStep = null;
        }
    }

    [Fact]
    public async Task EndRunHidesOpponentOnlyAfterRebuildAndRestoresBeforeRewind()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        Assert.True(await runtime.Start());
        var timeline = FullRunReplayTimelineBuilder.Build(Run(), Inspect);
        var end = timeline.Steps[1] with { Kind = EndRun };
        foreach (var fast in new[] { false, true })
        {
            runtime.Events.Clear();
            await runtime.Host.ApplyStepAsync(end, fast, default);
            Assert.Equal("finish", runtime.Events.Last());
            if (fast)
                Assert.Equal("refresh", runtime.Events[^2]);
            runtime.Events.Clear();
            await runtime.Host.ResetToStepAsync(timeline, 0, default);
            Assert.Equal(
                ["restore", "reset"],
                runtime.Events.Where(e => e is "restore" or "reset")
            );
        }
        await runtime.Host.ApplyStepAsync(end, false, default);
        runtime.Events.Clear();
        await runtime.Exit();
        Assert.Equal(
            ["restore", "release"],
            runtime.Events.Where(e => e is "restore" or "release")
        );
    }

    [Fact]
    public async Task StorageWaitsForRemovalAndClearsOnlyAnOrphanedPortrait()
    {
        var portrait = true;
        var removing = true;
        Assert.False(FullRunReplayBoard.IsStorageReady(false, false, 0, transitioning: true));
        Assert.True(
            await FullRunReplayBoard.WaitForStorageAsync(
                () => FullRunReplayBoard.IsStorageReady(false, false, 0, removing: removing),
                (ready, timeout) =>
                {
                    Assert.False(ready());
                    Assert.Equal(TimeSpan.FromSeconds(5), timeout);
                    removing = false;
                    Assert.True(ready());
                    return Task.CompletedTask;
                }
            )
        );
        Assert.True(
            FullRunReplayBoard.PrepareStoragePortrait(true, () => portrait, () => portrait = false)
        );
        Assert.False(
            FullRunReplayBoard.PrepareStoragePortrait(false, () => portrait, () => portrait = false)
        );
        Assert.False(portrait);
        Assert.True(FullRunReplayBoard.PortraitRemovedDuringToggle(true, false, true));
        Assert.False(FullRunReplayBoard.PortraitRemovedDuringToggle(true, true, true));
        Assert.False(FullRunReplayBoard.PortraitRemovedDuringToggle(true, false, false));
        Assert.False(
            await FullRunReplayBoard.WaitForStorageAsync(
                () => false,
                (_, _) => throw new TimeoutException()
            )
        );
    }

    [Fact]
    public async Task InitialCarpetRevealPrecedesInstantSocketReconciliation()
    {
        var ready = new TaskCompletionSource<bool>();
        var opening = FullRunReplayBoard.WaitForOpeningAsync(
            () => ready.Task.IsCompleted,
            (_, _) => ready.Task
        );
        Assert.False(opening.IsCompleted);
        ready.SetResult(true);
        Assert.True(await opening);
        Assert.True(
            await FullRunReplayBoard.WaitForOpeningAsync(
                () => true,
                (_, _) => throw new InvalidOperationException()
            )
        );
        Assert.False(
            await FullRunReplayBoard.WaitForOpeningAsync(
                () => false,
                (_, timeout) =>
                {
                    Assert.Equal(TimeSpan.FromSeconds(5), timeout);
                    return Task.FromException(new TimeoutException());
                }
            )
        );
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            FullRunReplayBoard.WaitForOpeningAsync(
                () => false,
                (_, _) => throw new OperationCanceledException()
            )
        );
    }

    [Theory]
    [InlineData(SelectItem, "买", "BUY")]
    [InlineData(SelectSkill, "选", "PICK")]
    [InlineData(SelectEncounter, "选", "PICK")]
    [InlineData(SellCard, "卖", "SELL")]
    [InlineData(MoveItem, "移", "MOVE")]
    [InlineData(CommitToPedestal, "强化", "UPGRADE")]
    [InlineData(Reroll, "刷新", "REROLL")]
    public void TargetHintPreservesActionWithOrWithoutACard(
        FullRunReplayStepKind kind,
        string zh,
        string en
    )
    {
        var step = FullRunReplayTimelineBuilder.Build(Run(), Inspect).Steps[1] with { Kind = kind };
        var snapshot = new FullRunReplayHudSnapshot(
            FullRunReplayPhase.Ready,
            0,
            2,
            null,
            step,
            null
        );
        var hint = snapshot.TargetHint(true)!.Value;
        Assert.Equal(kind, hint.Kind);
        Assert.Equal(kind == Reroll ? null : "forge", hint.InstanceId);
        Assert.Equal(zh, hint.Label);
        Assert.Equal(en, snapshot.TargetHint(false)!.Value.Label);
        Assert.Null((snapshot with { Phase = FullRunReplayPhase.Stepping }).TargetHint(true));
    }

    [Fact]
    public void RerollFocusTracksTheNativeButtonAndReleasesIt()
    {
        var adapter = new FakeHighlightAdapter { FocusIndicatorAvailable = true };
        var button = adapter.Cards["reroll"] = new FakeCard();
        var highlight = new FullRunReplayHighlightCoordinator<
            FakeCard,
            FakeEncounterVfx,
            FakeCardVfx
        >(adapter);
        Assert.True(highlight.UpdateHint(new(Reroll, null, "REROLL")));
        Assert.Same(button, adapter.FocusTarget);
        highlight.Clear();
        Assert.Null(adapter.FocusTarget);
    }

    [Fact]
    public void MovementReturnsToSocketAndSaleShrinksAway()
    {
        Assert.Equal((0f, 1f), FullRunReplayBoard.Motion(0, false));
        Assert.True(FullRunReplayBoard.Motion(.5f, false).Lift > 0);
        Assert.Equal((0f, 1f), FullRunReplayBoard.Motion(1, false));
        Assert.True(FullRunReplayBoard.Motion(1, true).Scale < .5f);
    }

    [Fact]
    public async Task UpgradeAndFusionTargetsInStashOpenStorage()
    {
        using var storage = new SavedReplayPlaybackHarness();
        using var runtime = new Runtime(storage, new Store());
        Assert.True(await runtime.Start());
        await runtime.Playback.StepNextAsync();
        var step = runtime.Playback.Snapshot.UpcomingStep!;
        await runtime.Host.SyncStorageAsync(step with { Kind = CommitToPedestal });
        Assert.True(runtime.Host.StorageOpen);
        await runtime.Host.SyncStorageAsync(null);
        Assert.False(runtime.Host.StorageOpen);
        var frame = step.Messages.First();
        await runtime.Host.SyncStorageAsync(
            step with
            {
                Kind = SelectItem,
                TargetInstanceId = "shop",
                Messages =
                [
                    frame with
                    {
                        Metadata = frame.Metadata with { UpgradeTargetId = "tool" },
                    },
                ],
            }
        );
        Assert.True(runtime.Host.StorageOpen);
    }

    [Fact]
    public void RunMusicResumesOnceAfterSkipAndHonoursNativeFinish()
    {
        var player = new Music();
        var music = new ReplayMusicSession(player);
        music.StartRun();
        music.BeginCombat(false);
        music.BeginCombat(false);
        music.EndCombat(true);
        music.BeginCombat(true);
        player.Playing = ReplayMusicTrack.Soundtrack;
        music.EndCombat(true);
        music.Exit();
        music.Exit();
        Assert.Equal(
            ["start", "pause", "pve", "stop", "resume", "pause", "pvp", "stop"],
            player.Events
        );
        Assert.Equal(ReplayMusicTrack.Silent, player.Playing);
    }

    [Fact]
    public void CombatBanksStayWarmUntilTheRunExitsAndReleaseOnlyOnce()
    {
        var player = new Music { Playing = ReplayMusicTrack.Soundtrack };
        var music = new ReplayMusicSession(player);
        music.StartRun();
        music.ReleaseOnExit(() => player.Events.Add("unload"));
        music.BeginCombat(true);
        music.EndCombat(true);
        Assert.DoesNotContain("unload", player.Events);
        music.Exit();
        music.Exit();
        Assert.Equal(["pause", "pvp", "stop", "resume", "stop", "unload"], player.Events);
    }

    [Fact]
    public void ExitDuringCombatAndMissingAudioDoNotRestartThePlaylist()
    {
        var player = new Music();
        var music = new ReplayMusicSession(player);
        music.StartRun();
        music.BeginCombat(true);
        music.EndCombat(false);
        music.Exit();
        Assert.Equal(["start", "pause", "pvp", "stop"], player.Events);
        player.Unavailable = true;
        music.BeginCombat(false);
        music.Exit();
        Assert.False(music.InCombat);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedReplayRestartsOnlyTheWarmedTrackAndStopsTheFinishPlaylist(bool pvp)
    {
        var player = new Music();
        var music = new ReplayMusicSession(player);
        music.OnReplayCombatStart();
        Assert.Empty(player.Events);
        music.BeginCombat(pvp);
        music.OnReplayCombatStart();
        player.Playing = ReplayMusicTrack.Soundtrack;
        music.EndCombat(false);
        Assert.Equal(ReplayMusicTrack.Silent, player.Playing);
        music.OnReplayCombatStart();
        music.EndCombat(true);
        music.Exit();
        music.OnReplayCombatStart();
        var track = pvp ? "pvp" : "pve";
        Assert.Equal([track, "stop", track, "stop"], player.Events);
    }

    [Fact]
    public void ExitingRunStopsAnAlreadyResumedPlaylistAndCannotRestartPreviousCombat()
    {
        var player = new Music();
        var music = new ReplayMusicSession(player);
        music.StartRun();
        music.BeginCombat(true);
        player.Playing = ReplayMusicTrack.Soundtrack;
        music.EndCombat(false);
        music.OnReplayCombatStart();
        Assert.Equal(["start", "pause", "pvp", "stop"], player.Events);
    }

    private sealed class Music : IReplayMusicPlayer
    {
        public List<string> Events { get; } = [];
        public ReplayMusicTrack Playing { get; set; }
        public bool Unavailable { get; set; }

        public void StartSoundtrack() => Play("start", ReplayMusicTrack.Soundtrack);

        public void PauseSoundtrack() => Play("pause", ReplayMusicTrack.Silent);

        public void ResumeSoundtrack() => Play("resume", ReplayMusicTrack.Soundtrack);

        public void StartCombat(bool pvp) => Play(pvp ? "pvp" : "pve", ReplayMusicTrack.Combat);

        public void Stop() => Play("stop", ReplayMusicTrack.Silent);

        private void Play(string name, ReplayMusicTrack track)
        {
            if (Unavailable)
                throw new InvalidOperationException();
            Playing = track;
            Events.Add(name);
        }
    }
}
