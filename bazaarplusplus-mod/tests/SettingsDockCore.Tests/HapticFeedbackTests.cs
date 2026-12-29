#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Haptics;
using BazaarPlusPlus.Localization;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class HapticFeedbackTests
{
    [Fact]
    public void Setting_is_mobile_only_and_defaults_on()
    {
        var desktop = new BppSettings(new MemoryStore(), SettingsPlatform.Desktop);
        Assert.Null(desktop.EnableHapticFeedbackConfig);

        var mobile = new BppSettings(new MemoryStore(), SettingsPlatform.Mobile);
        Assert.NotNull(mobile.EnableHapticFeedbackConfig);
        Assert.True(mobile.EnableHapticFeedbackConfig!.Value);

        var changes = new List<bool>();
        var row = HapticFeedbackSettingsDockEntry.Create(changes.Add).Build(mobile);
        Assert.Equal("HapticFeedback", row.Key);
        Assert.Equal("Haptic Feedback", row.ResolveLabel("en"));
        Assert.Equal(
            "触觉震动",
            HapticFeedbackSettingsDockEntry.Labels.Resolve("zh-Hans", BppChineseLocaleMode.Mainland)
        );
        Assert.Equal(
            "觸覺震動",
            HapticFeedbackSettingsDockEntry.Labels.Resolve("zh-Hant", BppChineseLocaleMode.Taiwan)
        );
        Assert.True(row.ReadToggle!());

        row.WriteToggle!(false);
        Assert.False(mobile.EnableHapticFeedbackConfig.Value);
        Assert.Equal(new[] { false }, changes);

        var hidden = HapticFeedbackSettingsDockEntry.Create(isAvailable: () => false).Build(mobile);
        Assert.False(hidden.IsVisible("en"));
    }

    [Fact]
    public void Drag_pickup_drop_and_settle_emit_immediately_with_distinct_material_cues()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        var origin = new HapticCardSlot("card-1", IsPlayerOwned: true, Section: 0, LeftSocketId: 1);
        controller.OnCardDragStarted(origin, liveInteractive: true);
        Assert.Equal(new[] { HapticCue.CardDrop }, sink.Prepared);
        Assert.Equal(new[] { HapticCue.SoftTick }, sink.Triggered);

        // Quick move to a different slot cuts through SoftTick cooldown with warm CardDrop.
        clock.Advance(10);
        controller.OnItemDropped(origin with { LeftSocketId = 4 }, liveInteractive: true);
        Assert.Equal(new[] { HapticCue.SoftTick, HapticCue.CardDrop }, sink.Triggered);

        // Dropping back onto the exact same slot after cooldown emits gentle SoftTick settle.
        clock.Advance(100);
        controller.OnCardDragStarted(origin, liveInteractive: true);
        clock.Advance(60);
        controller.OnItemDropped(origin, liveInteractive: true);
        Assert.Equal(
            new[]
            {
                HapticCue.SoftTick,
                HapticCue.CardDrop,
                HapticCue.SoftTick,
                HapticCue.SoftTick,
            },
            sink.Triggered
        );

        // Dropping after context interruption stays silent.
        clock.Advance(100);
        controller.OnCardDragStarted(origin, liveInteractive: true);
        controller.OnContextInterrupted();
        clock.Advance(60);
        controller.OnItemDropped(origin with { Section = 1 }, liveInteractive: true);
        Assert.Equal(5, sink.Triggered.Count);
    }

    [Fact]
    public void Buy_sell_and_pedestal_do_not_double_buzz_with_item_dropped()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        var playerCard = new HapticCardSlot(
            "card-1",
            IsPlayerOwned: true,
            Section: 0,
            LeftSocketId: 1
        );

        // Dragging to sell fires SoftTick on pickup, then CoinClink cuts through immediately; ItemDropped is cleared.
        controller.OnCardDragStarted(playerCard, liveInteractive: true);
        controller.OnCardSold(liveInteractive: true);
        controller.OnItemDropped(playerCard with { LeftSocketId = 2 }, liveInteractive: true);
        Assert.Equal(new[] { HapticCue.SoftTick, HapticCue.CoinClink }, sink.Triggered);

        // Dragging onto a pedestal fires SoftTick on pickup, then CardDrop; ItemDropped is cleared.
        clock.Advance(100);
        controller.OnCardDragStarted(playerCard, liveInteractive: true);
        controller.OnItemDroppedOnPedestal("card-1", liveInteractive: true);
        controller.OnItemDropped(playerCard with { Section = 1 }, liveInteractive: true);
        Assert.Equal(
            new[]
            {
                HapticCue.SoftTick,
                HapticCue.CoinClink,
                HapticCue.SoftTick,
                HapticCue.CardDrop,
            },
            sink.Triggered
        );

        // Pedestal drop without matching drag stays silent.
        clock.Advance(100);
        controller.OnItemDroppedOnPedestal("card-1", liveInteractive: true);
        Assert.Equal(4, sink.Triggered.Count);

        // Purchase clears drag and emits CoinClink once.
        clock.Advance(100);
        controller.OnItemPurchased(liveInteractive: true);
        controller.OnItemDropped(playerCard with { LeftSocketId = 3 }, liveInteractive: true);
        Assert.Equal(HapticCue.CoinClink, sink.Triggered[^1]);
        Assert.Equal(5, sink.Triggered.Count);
    }

    [Fact]
    public void Buttons_events_progression_and_domain_sequence_dedupe_behave_cleanly()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        // Ordinary UI button emits ButtonTap when domain sequence does not advance.
        var seq = controller.DomainEventSequence;
        if (controller.DomainEventSequence == seq)
            controller.OnUiButtonClicked(uiTapAllowed: true);
        Assert.Equal(new[] { HapticCue.ButtonTap }, sink.Triggered);

        // Button that triggers Reroll advances DomainEventSequence so Postfix does not double-fire ButtonTap.
        clock.Advance(100);
        seq = controller.DomainEventSequence;
        controller.OnRerollPressed(liveInteractive: true);
        if (controller.DomainEventSequence == seq)
            controller.OnUiButtonClicked(uiTapAllowed: true);
        Assert.Equal(new[] { HapticCue.ButtonTap, HapticCue.Reroll }, sink.Triggered);

        // Duplicate synchronous encounter callbacks collapse into one EventSelect.
        clock.Advance(100);
        controller.OnEncounterSelected(liveInteractive: true);
        controller.OnEncounterSelected(liveInteractive: true);
        controller.OnSkillSelected(liveInteractive: true);
        Assert.Equal(
            new[] { HapticCue.ButtonTap, HapticCue.Reroll, HapticCue.EventSelect },
            sink.Triggered
        );

        // Card focus, quick-confirm armed, stash flip, upgrade, level-up, reject, and exit all fire distinct cues.
        clock.Advance(100);
        controller.OnCardFocused(liveInteractive: true);
        clock.Advance(50);
        controller.OnQuickConfirmArmed(liveInteractive: true);
        clock.Advance(50);
        controller.OnStorageToggled(liveInteractive: true);
        clock.Advance(50);
        controller.OnCardUpgraded(liveInteractive: true);
        clock.Advance(50);
        controller.OnActionRejected(liveInteractive: true);
        clock.Advance(50);
        controller.OnStateExited(liveInteractive: true);
        // Quick-confirm release suppresses the internal CardController.Select SoftTick while letting EventSelect fire.
        clock.Advance(100);
        controller.OnQuickConfirmArmed(liveInteractive: true);
        clock.Advance(120);
        controller.OnQuickConfirmEnded();
        controller.OnCardFocused(liveInteractive: true);
        controller.OnEncounterSelected(liveInteractive: true);
        Assert.Equal(
            new[]
            {
                HapticCue.ButtonTap,
                HapticCue.Reroll,
                HapticCue.EventSelect,
                HapticCue.SoftTick,
                HapticCue.SoftTick,
                HapticCue.CardDrop,
                HapticCue.UpgradeSpark,
                HapticCue.SoftReject,
                HapticCue.ButtonTap,
                HapticCue.SoftTick,
                HapticCue.EventSelect,
            },
            sink.Triggered
        );
    }

    [Fact]
    public void Priority_override_and_cooldown_prevent_muddy_double_buzzing()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        // ButtonTap followed immediately by higher-priority CoinClink both emit cleanly.
        controller.OnUiButtonClicked(uiTapAllowed: true);
        controller.OnItemPurchased(liveInteractive: true);
        Assert.Equal(new[] { HapticCue.ButtonTap, HapticCue.CoinClink }, sink.Triggered);

        // Lower-priority cue inside 35ms cooldown after CoinClink is suppressed.
        clock.Advance(20);
        controller.OnSkillSelected(liveInteractive: true);
        Assert.Equal(2, sink.Triggered.Count);

        // Past cooldown: emits.
        clock.Advance(20);
        controller.OnSkillSelected(liveInteractive: true);
        Assert.Equal(
            new[] { HapticCue.ButtonTap, HapticCue.CoinClink, HapticCue.EventSelect },
            sink.Triggered
        );
    }

    [Fact]
    public void Combat_outcome_fires_two_synced_beats_and_suppresses_draws_and_double_deaths()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        // CombatSimReceived arms without firing early.
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.FlushFrame(canEmit: true);
        Assert.Empty(sink.Triggered);

        // Beat 1: final blow bypasses interaction cooldown and prepares Beat 2 (VictoryBanner).
        controller.OnRerollPressed(liveInteractive: true);
        clock.Advance(10);
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        Assert.Equal(new[] { HapticCue.Reroll, HapticCue.CombatImpactWin }, sink.Triggered);
        Assert.Contains(HapticCue.VictoryBanner, sink.Prepared);

        // Duplicate death in same combat is ignored.
        clock.Advance(50);
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        Assert.Equal(2, sink.Triggered.Count);

        // Light cue inside 300ms post-outcome quiet window is suppressed.
        clock.Advance(100);
        controller.OnUiButtonClicked(uiTapAllowed: true);
        Assert.Equal(2, sink.Triggered.Count);

        // Beat 2: VICTORY banner rising triggers VictoryBanner once, even if CombatEnded fired already.
        clock.Advance(2000);
        controller.OnCombatEnded();
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        Assert.Equal(
            new[] { HapticCue.Reroll, HapticCue.CombatImpactWin, HapticCue.VictoryBanner },
            sink.Triggered
        );

        // Defeat fires CombatImpactLoss at death blow, then DefeatBanner when DEFEAT banner rises.
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Opponent, HapticCombatant.Player, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Player, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        clock.Advance(250);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        Assert.Equal(
            new[]
            {
                HapticCue.Reroll,
                HapticCue.CombatImpactWin,
                HapticCue.VictoryBanner,
                HapticCue.CombatImpactLoss,
                HapticCue.DefeatBanner,
            },
            sink.Triggered
        );

        // Draw stays silent on both death and banner.
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: true),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        Assert.Equal(5, sink.Triggered.Count);

        // Simultaneous double-death in same frame stays silent.
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.OnCombatantDied(HapticCombatant.Player, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        Assert.Equal(5, sink.Triggered.Count);

        // Expired banner window (>6000ms) never fires late.
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        clock.Advance(6001);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        Assert.Equal(6, sink.Triggered.Count);
        Assert.Equal(HapticCue.CombatImpactWin, sink.Triggered[^1]);
    }

    [Fact]
    public void In_game_pause_freezes_banner_window_and_exact_6000ms_still_fires()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false, isGamePaused: false);
        Assert.Equal(new[] { HapticCue.CombatImpactWin }, sink.Triggered);

        // 7000ms elapsed while paused does not consume the 6000ms active banner window,
        // including the first unpaused frame after a long pause with no intermediate ticks.
        controller.FlushFrame(canEmit: true, isBannerAnimating: false, isGamePaused: true);
        clock.Advance(7000);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false, isGamePaused: false);

        clock.Advance(6000);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true, isGamePaused: false);
        Assert.Equal(new[] { HapticCue.CombatImpactWin, HapticCue.VictoryBanner }, sink.Triggered);
    }

    [Fact]
    public void Brief_app_suspend_clears_transient_cues_but_preserves_unconsumed_combat_outcome()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnAppSuspended();
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        Assert.Empty(sink.Triggered);

        // Returning before death blow still fires Beat 1 and Beat 2.
        clock.Advance(500);
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        Assert.Equal(new[] { HapticCue.CombatImpactWin, HapticCue.VictoryBanner }, sink.Triggered);

        // Suspending while Beat 2 is pending drops Beat 2 so returning later never replays stale buzz.
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        controller.OnAppSuspended();
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        Assert.Equal(3, sink.Triggered.Count);
        Assert.Equal(HapticCue.CombatImpactWin, sink.Triggered[^1]);
    }

    [Fact]
    public void Toggle_on_previews_once_and_toggle_off_or_unavailable_silences_immediately()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var enabled = true;
        var controller = new MobileHapticController(() => enabled, clock.Now, sink);

        enabled = false;
        controller.OnSettingsToggled(false);
        controller.OnUiButtonClicked(uiTapAllowed: true);
        Assert.Empty(sink.Triggered);

        enabled = true;
        var seqBefore = controller.DomainEventSequence;
        controller.OnSettingsToggled(true);
        Assert.True(controller.DomainEventSequence > seqBefore);
        Assert.Equal(new[] { HapticCue.EventSelect }, sink.Triggered);

        sink.IsAvailable = false;
        clock.Advance(200);
        controller.OnSettingsToggled(true);
        controller.OnItemPurchased(liveInteractive: true);
        Assert.Single(sink.Triggered);
    }

    private sealed class FakeClock(long startMs)
    {
        private long _now = startMs;

        public long Now() => _now;

        public void Advance(long ms) => _now += ms;
    }

    private sealed class RecordingSink : IHapticFeedbackSink
    {
        public bool IsAvailable { get; set; } = true;

        public List<HapticCue> Prepared { get; } = new();

        public List<HapticCue> Triggered { get; } = new();

        public void Prepare(HapticCue cue) => Prepared.Add(cue);

        public void Trigger(HapticCue cue) => Triggered.Add(cue);
    }
}

file sealed class MemoryStore : IBppSettingsStore
{
    private readonly Dictionary<string, object?> _values = new();

    public ISetting<T> Bind<T>(
        string section,
        string key,
        T defaultValue,
        string description,
        SettingRange<T>? range = null
    )
        where T : IComparable => new Entry<T>(_values, $"{section}/{key}", defaultValue);

    private sealed class Entry<T>(Dictionary<string, object?> values, string key, T defaultValue)
        : ISetting<T>
    {
        public T Value
        {
            get =>
                values.TryGetValue(key, out var stored) && stored is T typed ? typed : defaultValue;
            set => values[key] = value;
        }
    }
}
