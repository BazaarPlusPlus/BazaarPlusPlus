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
    public void Drag_pickup_and_moved_drop_emit_while_same_slot_drop_stays_silent()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        var origin = new HapticCardSlot("card-1", IsPlayerOwned: true, Section: 0, LeftSocketId: 1);
        controller.OnCardDragStarted(origin, liveInteractive: true);
        Assert.Equal(new[] { HapticCue.CardDrop }, sink.Prepared);
        Assert.Equal(new[] { HapticCue.SoftTick }, sink.Triggered);

        // Quick move to a different slot cuts through SoftTick cooldown with CardDrop.
        clock.Advance(10);
        controller.OnItemDropped(origin with { LeftSocketId = 4 }, liveInteractive: true);
        Assert.Equal(new[] { HapticCue.SoftTick, HapticCue.CardDrop }, sink.Triggered);

        // Dropping back onto the exact same slot stays completely silent (no pointless settle tick).
        clock.Advance(100);
        controller.OnCardDragStarted(origin, liveInteractive: true);
        clock.Advance(60);
        controller.OnItemDropped(origin, liveInteractive: true);
        Assert.Equal(
            new[] { HapticCue.SoftTick, HapticCue.CardDrop, HapticCue.SoftTick },
            sink.Triggered
        );

        // Dropping after context interruption stays silent.
        clock.Advance(100);
        controller.OnCardDragStarted(origin, liveInteractive: true);
        controller.OnContextInterrupted();
        clock.Advance(60);
        controller.OnItemDropped(origin with { Section = 1 }, liveInteractive: true);
        Assert.Equal(4, sink.Triggered.Count);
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

        controller.OnCardDragStarted(playerCard, liveInteractive: true);
        controller.OnCardSold(liveInteractive: true, cardInstanceId: "card-1");
        controller.OnItemDropped(playerCard with { LeftSocketId = 2 }, liveInteractive: true);
        Assert.Equal(new[] { HapticCue.SoftTick, HapticCue.CoinClink }, sink.Triggered);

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

        clock.Advance(100);
        controller.OnItemDroppedOnPedestal("card-1", liveInteractive: true);
        Assert.Equal(4, sink.Triggered.Count);

        clock.Advance(100);
        controller.OnItemPurchased(liveInteractive: true, cardInstanceId: "card-2");
        controller.OnItemDropped(playerCard with { LeftSocketId = 3 }, liveInteractive: true);
        Assert.Equal(HapticCue.CoinClink, sink.Triggered[^1]);
        Assert.Equal(5, sink.Triggered.Count);
    }

    [Fact]
    public void Buttons_events_storage_progression_and_domain_sequence_dedupe_behave_cleanly()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        var seq = controller.DomainEventSequence;
        if (controller.DomainEventSequence == seq)
            controller.OnUiButtonClicked(uiTapAllowed: true);
        Assert.Equal(new[] { HapticCue.ButtonTap }, sink.Triggered);

        clock.Advance(100);
        seq = controller.DomainEventSequence;
        controller.OnRerollPressed(liveInteractive: true);
        if (controller.DomainEventSequence == seq)
            controller.OnUiButtonClicked(uiTapAllowed: true);
        Assert.Equal(new[] { HapticCue.ButtonTap, HapticCue.Reroll }, sink.Triggered);

        clock.Advance(120);
        controller.OnEncounterSelected(liveInteractive: true);
        controller.OnEncounterSelected(liveInteractive: true);
        controller.OnSkillSelected(liveInteractive: true);
        Assert.Equal(
            new[] { HapticCue.ButtonTap, HapticCue.Reroll, HapticCue.EventSelect },
            sink.Triggered
        );

        // StorageOpen uses a short 65ms hold so quick interaction shortly after opening still feels responsive.
        clock.Advance(100);
        controller.OnCardFocused(liveInteractive: true);
        clock.Advance(50);
        controller.OnQuickConfirmArmed(liveInteractive: true);
        clock.Advance(50);
        controller.OnStorageToggled(isOpen: true, liveInteractive: true);
        clock.Advance(40);
        controller.OnCardFocused(liveInteractive: true);
        clock.Advance(40);
        controller.OnCardFocused(liveInteractive: true);
        clock.Advance(80);
        controller.OnStorageToggled(isOpen: false, liveInteractive: true);
        clock.Advance(80);
        controller.OnCardUpgraded(liveInteractive: true);
        clock.Advance(130);
        controller.OnActionRejected(liveInteractive: true);
        clock.Advance(110);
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
                HapticCue.StorageOpen,
                HapticCue.SoftTick,
                HapticCue.StorageClose,
                HapticCue.UpgradeSpark,
                HapticCue.SoftReject,
                HapticCue.SoftTick,
                HapticCue.EventSelect,
            },
            sink.Triggered
        );
    }

    [Fact]
    public void Priority_override_and_context_interrupt_reset_windows_cleanly()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        controller.OnUiButtonClicked(uiTapAllowed: true);
        controller.OnItemPurchased(liveInteractive: true);
        Assert.Equal(new[] { HapticCue.ButtonTap, HapticCue.CoinClink }, sink.Triggered);

        clock.Advance(50);
        controller.OnSkillSelected(liveInteractive: true);
        Assert.Equal(2, sink.Triggered.Count);

        clock.Advance(30);
        controller.OnSkillSelected(liveInteractive: true);
        Assert.Equal(
            new[] { HapticCue.ButtonTap, HapticCue.CoinClink, HapticCue.EventSelect },
            sink.Triggered
        );

        // Context interruption clears active hold and focus-suppression windows immediately.
        clock.Advance(100);
        controller.OnCardUpgraded(liveInteractive: true);
        controller.OnContextInterrupted();
        controller.OnCardFocused(liveInteractive: true);
        Assert.Equal(5, sink.Triggered.Count);
        Assert.Equal(HapticCue.SoftTick, sink.Triggered[^1]);
    }

    [Fact]
    public void Combat_outcome_fires_two_synced_beats_and_suppresses_draws_double_deaths_and_paused_frames()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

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

        // Death on a paused frame stays silent and consumes the outcome cleanly.
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Opponent, HapticCombatant.Player, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Player, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false, isGamePaused: true);
        clock.Advance(100);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true, isGamePaused: false);
        Assert.Equal(3, sink.Triggered.Count);

        // Ambiguous non-loser death consumes the combat outcome so a later death cannot misfire.
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Player, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        clock.Advance(50);
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        Assert.Equal(3, sink.Triggered.Count);

        // Defeat fires CombatImpactLoss then DefeatBanner.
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

        // Draw and simultaneous double-death stay silent.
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

        clock.Advance(500);
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, isBannerAnimating: false);
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, isBannerAnimating: true);
        Assert.Equal(new[] { HapticCue.CombatImpactWin, HapticCue.VictoryBanner }, sink.Triggered);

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

    [Fact]
    public void Pointer_press_prewarms_engine_with_cooldown_and_resets_on_suspend()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        controller.OnPointerPressed(uiTapAllowed: true);
        Assert.Equal(new[] { HapticCue.ButtonTap }, sink.Prepared);

        clock.Advance(200);
        controller.OnPointerPressed(uiTapAllowed: true);
        Assert.Single(sink.Prepared);

        clock.Advance(200);
        controller.OnPointerPressed(uiTapAllowed: true);
        Assert.Equal(2, sink.Prepared.Count);

        controller.OnAppSuspended();
        clock.Advance(10);
        controller.OnPointerPressed(uiTapAllowed: true);
        Assert.Equal(3, sink.Prepared.Count);
    }

    [Fact]
    public void Transition_card_landings_cap_waves_fade_gracefully_and_suppress_manual_echoes()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        // 10-card seen batch staggered by 133ms fires up to 6 gently fading taps per 1.5s wave (covering full 3-6 item shops).
        for (var i = 0; i < 10; i++)
        {
            controller.OnCardLanded(
                liveNonCombatAllowed: true,
                cardSize: 2,
                cardTier: 0,
                cardInstanceId: $"seen-{i}"
            );
            clock.Advance(133);
        }
        Assert.Equal(6, sink.Triggered.Count);
        Assert.All(sink.Triggered, cue => Assert.Equal(HapticCue.CardLand, cue));
        Assert.True(
            sink.TriggeredCalls[0].Scale > sink.TriggeredCalls[1].Scale
                && sink.TriggeredCalls[1].Scale > sink.TriggeredCalls[2].Scale
                && sink.TriggeredCalls[2].Scale > sink.TriggeredCalls[5].Scale
        );

        // Next wave after 1500ms fires cleanly again.
        clock.Advance(1600);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 0,
            cardInstanceId: "next-wave"
        );
        Assert.Equal(7, sink.Triggered.Count);

        // Non-combat gate keeps combat silent.
        clock.Advance(200);
        controller.OnCardLanded(
            liveNonCombatAllowed: false,
            cardSize: 2,
            cardTier: 0,
            cardInstanceId: "combat-card"
        );
        Assert.Equal(7, sink.Triggered.Count);

        // Manual drag-drop suppresses THAT card both during drag (MoveSequence == null) and for 650ms after drop.
        clock.Advance(1600);
        var origin = new HapticCardSlot("card-1", IsPlayerOwned: true, Section: 0, LeftSocketId: 1);
        controller.OnCardDragStarted(origin, liveInteractive: true);
        clock.Advance(50);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 0,
            cardInstanceId: "card-1"
        );
        clock.Advance(50);
        controller.OnItemDropped(origin with { LeftSocketId = 3 }, liveInteractive: true);
        var countAfterDrop = sink.Triggered.Count;
        clock.Advance(150);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 0,
            cardInstanceId: "card-1"
        );
        Assert.Equal(countAfterDrop, sink.Triggered.Count);

        // Interleaved failed drag-buy of shop card A followed by dropping owned card B still suppresses A's 300ms bounce.
        clock.Advance(200);
        controller.OnCardDragStarted(slot: null, liveInteractive: true, cardInstanceId: "shop-9");
        clock.Advance(60);
        controller.OnActionRejected(liveInteractive: true, cardInstanceId: "shop-9");
        controller.OnDragEnded();
        clock.Advance(120);
        var cardB = new HapticCardSlot("card-2", IsPlayerOwned: true, Section: 0, LeftSocketId: 2);
        controller.OnCardDragStarted(cardB, liveInteractive: true);
        clock.Advance(60);
        controller.OnItemDropped(cardB with { LeftSocketId = 4 }, liveInteractive: true);
        var countAfterDropB = sink.Triggered.Count;
        clock.Advance(120);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 0,
            cardInstanceId: "shop-9"
        );
        Assert.Equal(countAfterDropB, sink.Triggered.Count);

        // After 650ms expiry, a fresh transition wave emits normally.
        clock.Advance(1600);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 0,
            cardInstanceId: "card-1"
        );
        Assert.Equal(countAfterDropB + 1, sink.Triggered.Count);
        Assert.Equal(HapticCue.CardLand, sink.Triggered[^1]);
    }

    [Fact]
    public void Physical_modulation_scales_weight_and_sharpness_by_card_size_and_tier()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        var small = new HapticCardSlot(
            "s",
            IsPlayerOwned: true,
            Section: 0,
            LeftSocketId: 1,
            Size: 1
        );
        controller.OnCardDragStarted(small, liveInteractive: true);
        clock.Advance(60);
        controller.OnItemDropped(small with { LeftSocketId = 2 }, liveInteractive: true);
        var smallDrop = sink.TriggeredCalls[^1];

        clock.Advance(100);
        var medium = new HapticCardSlot(
            "m",
            IsPlayerOwned: true,
            Section: 0,
            LeftSocketId: 1,
            Size: 2
        );
        controller.OnCardDragStarted(medium, liveInteractive: true);
        clock.Advance(60);
        controller.OnItemDropped(medium with { LeftSocketId = 2 }, liveInteractive: true);
        var mediumDrop = sink.TriggeredCalls[^1];

        clock.Advance(100);
        var large = new HapticCardSlot(
            "l",
            IsPlayerOwned: true,
            Section: 0,
            LeftSocketId: 1,
            Size: 3
        );
        controller.OnCardDragStarted(large, liveInteractive: true);
        clock.Advance(60);
        controller.OnItemDropped(large with { LeftSocketId = 2 }, liveInteractive: true);
        var largeDrop = sink.TriggeredCalls[^1];

        Assert.Equal(HapticCue.CardDrop, smallDrop.Cue);
        Assert.True(smallDrop.Scale < mediumDrop.Scale && mediumDrop.Scale < largeDrop.Scale);
        Assert.True(
            smallDrop.Sharpness > mediumDrop.Sharpness && mediumDrop.Sharpness > largeDrop.Sharpness
        );
        Assert.InRange(smallDrop.Scale, 0.42f, 1.0f);
        Assert.InRange(largeDrop.Scale, 0.42f, 1.0f);

        // Transition card lands modulate cleanly across fresh waves by size and tier.
        clock.Advance(1600);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 1,
            cardTier: 0,
            cardInstanceId: "t-small"
        );
        var smallBronzeLand = sink.TriggeredCalls[^1];

        clock.Advance(1600);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 3,
            cardTier: 4,
            cardInstanceId: "t-large"
        );
        var largeLegendLand = sink.TriggeredCalls[^1];

        Assert.Equal(HapticCue.CardLand, smallBronzeLand.Cue);
        Assert.Equal(HapticCue.CardLand, largeLegendLand.Cue);
        Assert.True(smallBronzeLand.Scale < largeLegendLand.Scale);
        Assert.True(smallBronzeLand.Sharpness > largeLegendLand.Sharpness);
    }

    [Fact]
    public void Encounter_click_slam_tracks_game_time_freezes_while_paused_and_cancels_on_suspend()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        controller.OnEncounterSelected(liveInteractive: true);
        controller.OnEncounterClickPresentationStarted(liveGameplayAllowed: true);
        Assert.Equal(new[] { HapticCue.EventSelect }, sink.Triggered);

        // Advances to 550ms -> within 140ms prewarm lead, prepares BoardSlam without firing yet.
        clock.Advance(550);
        controller.FlushFrame(canEmit: true, isGamePaused: false, deltaGameMs: 550);
        Assert.Single(sink.Triggered);
        Assert.Contains(HapticCue.BoardSlam, sink.Prepared);

        // Pausing for 5000ms wall-time does not fire the slam early.
        clock.Advance(5000);
        controller.FlushFrame(canEmit: true, isGamePaused: true, deltaGameMs: 0);
        Assert.Single(sink.Triggered);

        // Resuming and advancing the remaining 117ms fires BoardSlam at the exact 667ms frame.
        clock.Advance(117);
        controller.FlushFrame(canEmit: true, isGamePaused: false, deltaGameMs: 117);
        Assert.Equal(new[] { HapticCue.EventSelect, HapticCue.BoardSlam }, sink.Triggered);

        // Suspending cancels any pending slam cleanly.
        clock.Advance(500);
        controller.OnEncounterClickPresentationStarted(liveGameplayAllowed: true, slamDelayMs: 667);
        controller.OnAppSuspended();
        clock.Advance(800);
        controller.FlushFrame(canEmit: true, isGamePaused: false, deltaGameMs: 800);
        Assert.Equal(2, sink.Triggered.Count);
    }

    [Fact]
    public void Skill_purchase_carpet_and_stash_landings_sync_to_real_flight_frames_and_tier_size()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        // Skill fly -> 883ms SkillSlam modulated by tier.
        controller.OnSkillPurchaseFlyStarted(skillTier: 0, liveNonCombatAllowed: true);
        clock.Advance(800);
        controller.FlushFrame(canEmit: true, deltaGameMs: 800, isCombatActive: false);
        Assert.Empty(sink.Triggered);
        Assert.Contains(HapticCue.SkillSlam, sink.Prepared);
        clock.Advance(83);
        controller.FlushFrame(canEmit: true, deltaGameMs: 83, isCombatActive: false);
        var bronzeSkill = sink.TriggeredCalls[^1];
        Assert.Equal(HapticCue.SkillSlam, bronzeSkill.Cue);

        clock.Advance(500);
        controller.OnSkillPurchaseFlyStarted(skillTier: 4, liveNonCombatAllowed: true);
        clock.Advance(883);
        controller.FlushFrame(canEmit: true, deltaGameMs: 883, isCombatActive: false);
        var legendarySkill = sink.TriggeredCalls[^1];
        Assert.Equal(HapticCue.SkillSlam, legendarySkill.Cue);
        Assert.True(legendarySkill.Scale > bronzeSkill.Scale);

        // Tap-buy card to carpet -> 0ms CoinClink, 400ms CardDrop scaled by size.
        clock.Advance(500);
        controller.OnItemPurchased(liveInteractive: true, cardInstanceId: "buy-1");
        controller.OnCardPurchaseCarpetFlyStarted(cardSize: 3, liveNonCombatAllowed: true);
        clock.Advance(350);
        controller.FlushFrame(canEmit: true, deltaGameMs: 350, isCombatActive: false);
        Assert.Equal(HapticCue.CoinClink, sink.Triggered[^1]);
        clock.Advance(50);
        controller.FlushFrame(canEmit: true, deltaGameMs: 50, isCombatActive: false);
        Assert.Equal(HapticCue.CardDrop, sink.Triggered[^1]);
        Assert.Equal(1.00f, sink.TriggeredCalls[^1].Scale);

        // Tap-buy card to stash -> 585ms crisp CardDrop (not early at 550ms), and StashFlash dedupes within 180ms.
        clock.Advance(500);
        var countBeforeStashFly = sink.Triggered.Count;
        controller.OnCardPurchaseStashFlyStarted(liveNonCombatAllowed: true);
        clock.Advance(550);
        controller.FlushFrame(canEmit: true, deltaGameMs: 550, isCombatActive: false);
        Assert.Equal(countBeforeStashFly, sink.Triggered.Count);
        clock.Advance(35);
        controller.FlushFrame(canEmit: true, deltaGameMs: 35, isCombatActive: false);
        Assert.Equal(countBeforeStashFly + 1, sink.Triggered.Count);
        Assert.Equal(HapticCue.CardDrop, sink.Triggered[^1]);
        Assert.True(sink.TriggeredCalls[^1].Sharpness > 0.10f);

        // Skill fusion deduplicates matching templateId even >2s late without blocking unrelated skill B or later upgrades.
        clock.Advance(500);
        var countBeforeSkillFusion = sink.Triggered.Count;
        controller.OnSkillPurchaseFlyStarted(
            skillTier: 2,
            liveNonCombatAllowed: true,
            isFusion: true,
            skillTemplateId: "skill-a",
            currentFrame: 50
        );
        clock.Advance(883);
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 883,
            isCombatActive: false,
            currentFrame: 51
        );
        Assert.Equal(countBeforeSkillFusion + 1, sink.Triggered.Count);
        Assert.Equal(HapticCue.SkillSlam, sink.Triggered[^1]);

        // Hold window of 210ms protects SkillSlam's 184ms bounce-lock transient from lower-priority preemption.
        clock.Advance(100);
        controller.OnUiButtonClicked(uiTapAllowed: true);
        Assert.Equal(countBeforeSkillFusion + 1, sink.Triggered.Count);

        // Unrelated skill B upgrade after hold expires is NOT swallowed while skill-a fusion callback is still pending.
        clock.Advance(400);
        controller.OnSkillUpgraded(
            liveNonCombatAllowed: true,
            skillTemplateId: "skill-b",
            suppressedByBoardAnim: false,
            currentFrame: 60
        );
        Assert.Equal(countBeforeSkillFusion + 2, sink.Triggered.Count);
        Assert.Equal(HapticCue.UpgradeSpark, sink.Triggered[^1]);

        // Late (>2s) fusion callback for skill-a is still matched by templateId and consumed once.
        clock.Advance(1200);
        controller.OnSkillUpgraded(
            liveNonCombatAllowed: true,
            skillTemplateId: "skill-a",
            suppressedByBoardAnim: false,
            currentFrame: 70
        );
        Assert.Equal(countBeforeSkillFusion + 2, sink.Triggered.Count);

        // Subsequent independent pedestal upgrade of skill-a fires normally after the one-shot token was consumed.
        clock.Advance(500);
        controller.OnSkillUpgraded(
            liveNonCombatAllowed: true,
            skillTemplateId: "skill-a",
            suppressedByBoardAnim: false,
            currentFrame: 80
        );
        Assert.Equal(countBeforeSkillFusion + 3, sink.Triggered.Count);
        Assert.Equal(HapticCue.UpgradeSpark, sink.Triggered[^1]);

        // Synchronous PlayUpdateImpact before SkillPurchaseAnimationDriver.Play on the same frame must not leave stale suppression.
        clock.Advance(500);
        controller.OnSkillUpgraded(
            liveNonCombatAllowed: true,
            skillTemplateId: "skill-c",
            suppressedByBoardAnim: true,
            currentFrame: 90
        );
        controller.OnSkillPurchaseFlyStarted(
            skillTier: 2,
            liveNonCombatAllowed: true,
            isFusion: true,
            skillTemplateId: "skill-c",
            currentFrame: 90
        );
        clock.Advance(883);
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 883,
            isCombatActive: false,
            currentFrame: 91
        );
        Assert.Equal(countBeforeSkillFusion + 4, sink.Triggered.Count);
        Assert.Equal(HapticCue.SkillSlam, sink.Triggered[^1]);
        clock.Advance(400);
        controller.OnSkillUpgraded(
            liveNonCombatAllowed: true,
            skillTemplateId: "skill-c",
            suppressedByBoardAnim: false,
            currentFrame: 95
        );
        Assert.Equal(countBeforeSkillFusion + 5, sink.Triggered.Count);
        Assert.Equal(HapticCue.UpgradeSpark, sink.Triggered[^1]);

        // Normal (non-fusion) skill purchase does NOT suppress any skill upgrade after hold expires.
        clock.Advance(500);
        controller.OnSkillPurchaseFlyStarted(
            skillTier: 1,
            liveNonCombatAllowed: true,
            isFusion: false,
            skillTemplateId: "skill-d",
            currentFrame: 100
        );
        clock.Advance(883);
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 883,
            isCombatActive: false,
            currentFrame: 101
        );
        Assert.Equal(countBeforeSkillFusion + 6, sink.Triggered.Count);
        Assert.Equal(HapticCue.SkillSlam, sink.Triggered[^1]);
        clock.Advance(400);
        controller.OnSkillUpgraded(
            liveNonCombatAllowed: true,
            skillTemplateId: "skill-d",
            suppressedByBoardAnim: false,
            currentFrame: 105
        );
        Assert.Equal(countBeforeSkillFusion + 7, sink.Triggered.Count);
        Assert.Equal(HapticCue.UpgradeSpark, sink.Triggered[^1]);

        clock.Advance(200);
        var countBeforeStashFlash = sink.Triggered.Count;
        controller.OnCardStashFlash(liveNonCombatAllowed: true);
        clock.Advance(60);
        controller.OnCardStashFlash(liveNonCombatAllowed: true);
        Assert.Equal(countBeforeStashFlash + 1, sink.Triggered.Count);
    }

    [Fact]
    public void Cancelled_animations_fractional_120hz_clock_and_duplicate_level_up_behave_accurately()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        // LevelUp exited early via EndLoop (isValid flips false) must cancel silently.
        var levelUpActive = true;
        controller.OnLevelUpStarted(liveNonCombatAllowed: true, isValid: () => levelUpActive);
        clock.Advance(500);
        controller.FlushFrame(canEmit: true, deltaGameMs: 500, isCombatActive: false);
        levelUpActive = false;
        clock.Advance(1000);
        controller.FlushFrame(canEmit: true, deltaGameMs: 1000, isCombatActive: false);
        Assert.Empty(sink.Triggered);

        // 120Hz fractional frames (8.333333ms) accumulate with zero drift and duplicate StartLevelUp preserves first countdown.
        levelUpActive = true;
        controller.OnLevelUpStarted(liveNonCombatAllowed: true, isValid: () => levelUpActive);
        const double frame120Hz = 1000.0 / 120.0;
        for (var i = 0; i < 60; i++)
        {
            clock.Advance(8);
            controller.FlushFrame(canEmit: true, deltaGameMs: frame120Hz, isCombatActive: false);
        }
        // Duplicate StartLevelUp at 500ms must NOT reset the remaining ~917ms countdown.
        controller.OnLevelUpStarted(liveNonCombatAllowed: true, isValid: () => levelUpActive);
        for (var i = 0; i < 110; i++)
        {
            clock.Advance(8);
            controller.FlushFrame(canEmit: true, deltaGameMs: frame120Hz, isCombatActive: false);
        }
        Assert.Empty(sink.Triggered);
        clock.Advance(8);
        controller.FlushFrame(canEmit: true, deltaGameMs: frame120Hz, isCombatActive: false);
        Assert.Equal(new[] { HapticCue.UpgradeSpark }, sink.Triggered);

        // Disconnect / resync cancels pending flight queues cleanly.
        clock.Advance(500);
        controller.OnCardPurchaseCarpetFlyStarted(cardSize: 2, liveNonCombatAllowed: true);
        controller.OnAnimationQueueCancelled();
        clock.Advance(450);
        controller.FlushFrame(canEmit: true, deltaGameMs: 450, isCombatActive: false);
        Assert.Single(sink.Triggered);

        // Second SkillPurchaseFly replaces the destroyed first graph so only one SkillSlam fires.
        clock.Advance(500);
        controller.OnSkillPurchaseFlyStarted(skillTier: 0, liveNonCombatAllowed: true);
        clock.Advance(300);
        controller.FlushFrame(canEmit: true, deltaGameMs: 300, isCombatActive: false);
        controller.OnSkillPurchaseFlyStarted(skillTier: 3, liveNonCombatAllowed: true);
        clock.Advance(600);
        controller.FlushFrame(canEmit: true, deltaGameMs: 600, isCombatActive: false);
        Assert.Single(sink.Triggered);
        clock.Advance(283);
        controller.FlushFrame(canEmit: true, deltaGameMs: 283, isCombatActive: false);
        Assert.Equal(2, sink.Triggered.Count);
        Assert.Equal(HapticCue.SkillSlam, sink.Triggered[^1]);
    }

    [Fact]
    public void Fusion_enchant_portrait_arrival_and_level_up_fire_once_at_visual_impact_frames()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        // Two-card fusion emits one mid-air UpgradeSpark (450ms dedupe) and one heavy BoardSlam on landing.
        controller.OnFusionBurst(liveNonCombatAllowed: true);
        clock.Advance(40);
        controller.OnFusionBurst(liveNonCombatAllowed: true);
        Assert.Equal(new[] { HapticCue.UpgradeSpark }, sink.Triggered);

        // Fusion heavy BoardSlam bypasses CardLand wave cap and manual buy suppression.
        clock.Advance(1300);
        controller.OnHeavyBoardSlam(cardSize: 3, liveNonCombatAllowed: true);
        clock.Advance(60);
        controller.OnHeavyBoardSlam(cardSize: 3, liveNonCombatAllowed: true);
        Assert.Equal(new[] { HapticCue.UpgradeSpark, HapticCue.BoardSlam }, sink.Triggered);

        // 3 encounter portraits arriving at real 133ms game stagger emit all 3 fading CardLand taps, capped at 3 per wave.
        clock.Advance(1600);
        var beforePortraits = sink.Triggered.Count;
        for (var i = 0; i < 4; i++)
        {
            controller.OnPortraitAppeared(liveNonCombatAllowed: true);
            clock.Advance(133);
        }
        Assert.Equal(beforePortraits + 3, sink.Triggered.Count);
        Assert.Equal(HapticCue.CardLand, sink.Triggered[^1]);

        // Exact portrait cooldown boundary: 99ms suppressed, 100ms allowed.
        clock.Advance(1600);
        var beforePortraitBoundary = sink.Triggered.Count;
        controller.OnPortraitAppeared(liveNonCombatAllowed: true);
        clock.Advance(99);
        controller.OnPortraitAppeared(liveNonCombatAllowed: true);
        Assert.Equal(beforePortraitBoundary + 1, sink.Triggered.Count);
        clock.Advance(1);
        controller.OnPortraitAppeared(liveNonCombatAllowed: true);
        Assert.Equal(beforePortraitBoundary + 2, sink.Triggered.Count);

        // Exact card-land cooldown boundary is 85ms: 84ms suppressed, 85ms allowed (staggered merchant/reward cascade).
        clock.Advance(1600);
        var beforeCardBoundary = sink.Triggered.Count;
        controller.OnCardLanded(liveNonCombatAllowed: true);
        clock.Advance(84);
        controller.OnCardLanded(liveNonCombatAllowed: true);
        Assert.Equal(beforeCardBoundary + 1, sink.Triggered.Count);
        clock.Advance(1);
        controller.OnCardLanded(liveNonCombatAllowed: true);
        Assert.Equal(beforeCardBoundary + 2, sink.Triggered.Count);

        // LevelUp schedules one UpgradeSpark at 1417ms even if StartLevelUp fires twice back-to-back.
        clock.Advance(500);
        var beforeLevelUp = sink.Triggered.Count;
        controller.OnLevelUpStarted(liveNonCombatAllowed: true);
        clock.Advance(50);
        controller.OnLevelUpStarted(liveNonCombatAllowed: true);
        clock.Advance(1417);
        controller.FlushFrame(canEmit: true, deltaGameMs: 1417, isCombatActive: false);
        Assert.Equal(beforeLevelUp + 1, sink.Triggered.Count);
        Assert.Equal(HapticCue.UpgradeSpark, sink.Triggered[^1]);
    }

    [Fact]
    public void Merchant_deal_skill_reveal_and_reward_cascades_fire_crisp_deduped_waves()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        // Throttled deal (B at 60ms < 85ms cooldown) must NOT record a deal timestamp or block B's Impact at 180ms.
        controller.OnCardDealt(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 1,
            cardInstanceId: "shop-A"
        );
        clock.Advance(60);
        controller.OnCardDealt(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 1,
            cardInstanceId: "shop-B"
        );
        Assert.Single(sink.Triggered);
        clock.Advance(120);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 1,
            cardInstanceId: "shop-B"
        );
        Assert.Equal(2, sink.Triggered.Count);

        // Exact 259ms vs 260ms deal-to-land dedupe boundary for a card whose deal actually emitted.
        clock.Advance(1600);
        var beforeBoundary = sink.Triggered.Count;
        controller.OnCardDealt(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 1,
            cardInstanceId: "shop-edge"
        );
        Assert.Equal(beforeBoundary + 1, sink.Triggered.Count);
        clock.Advance(259);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 1,
            cardInstanceId: "shop-edge"
        );
        Assert.Equal(beforeBoundary + 1, sink.Triggered.Count);
        clock.Advance(1);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 1,
            cardInstanceId: "shop-edge"
        );
        Assert.Equal(beforeBoundary + 2, sink.Triggered.Count);

        // 5 merchant items dealing in at 105ms stagger emit all 5 tapering taps.
        clock.Advance(1600);
        var beforeFive = sink.Triggered.Count;
        for (var i = 0; i < 5; i++)
        {
            controller.OnCardDealt(
                liveNonCombatAllowed: true,
                cardSize: 2,
                cardTier: 1,
                cardInstanceId: $"shop-{i}"
            );
            clock.Advance(105);
        }
        Assert.Equal(beforeFive + 5, sink.Triggered.Count);
        Assert.True(
            sink.TriggeredCalls[beforeFive].Scale > sink.TriggeredCalls[beforeFive + 4].Scale
        );

        // Skill reveal hitch: if skill-0 already landed via Impact and skill-0 + skill-1 mature
        // in the same long frame, skill-0 is filtered before candidate selection so skill-1 still fires.
        clock.Advance(1600);
        var beforeSkills = sink.Triggered.Count;
        controller.OnSkillRevealCard(
            index: 0,
            cardTier: 2,
            liveNonCombatAllowed: true,
            cardInstanceId: "skill-0",
            currentFrame: 10
        );
        controller.OnSkillRevealCard(
            index: 1,
            cardTier: 2,
            liveNonCombatAllowed: true,
            cardInstanceId: "skill-1",
            currentFrame: 10
        );
        clock.Advance(100);
        controller.OnCardLanded(
            liveNonCombatAllowed: true,
            cardSize: 2,
            cardTier: 2,
            cardInstanceId: "skill-0"
        );
        Assert.Equal(beforeSkills + 1, sink.Triggered.Count);
        clock.Advance(270);
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 270,
            isCombatActive: false,
            currentFrame: 11
        );
        Assert.Equal(beforeSkills + 2, sink.Triggered.Count);

        // 4 monster rewards staggered by 110ms emit all 4 celebratory CardLand taps.
        clock.Advance(1600);
        var beforeRewards = sink.Triggered.Count;
        for (var i = 0; i < 4; i++)
        {
            controller.OnRewardAppeared(liveNonCombatAllowed: true);
            clock.Advance(110);
        }
        Assert.Equal(beforeRewards + 4, sink.Triggered.Count);
    }

    [Fact]
    public void Combat_rhythm_arbitrates_frames_respects_death_pause_and_heavy_hit_priority()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );

        // Item triggers respect 190ms normal cooldown (300ms fast-forward) and differentiate player vs opponent intensity.
        controller.OnCombatItemTriggered(
            isPlayerOwned: true,
            cardSize: 3,
            isFastForward: false,
            liveCombatAllowed: true
        );
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        clock.Advance(189);
        controller.OnCombatItemTriggered(
            isPlayerOwned: true,
            cardSize: 2,
            isFastForward: false,
            liveCombatAllowed: true
        );
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Single(sink.Triggered);
        Assert.Equal(HapticCue.SoftTick, sink.Triggered[0]);

        clock.Advance(1);
        controller.OnCombatItemTriggered(
            isPlayerOwned: false,
            cardSize: 2,
            isFastForward: false,
            liveCombatAllowed: true
        );
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Equal(2, sink.Triggered.Count);
        Assert.True(sink.TriggeredCalls[0].Scale > sink.TriggeredCalls[1].Scale);

        // Fast-forward raises cooldown to 300ms.
        clock.Advance(250);
        controller.OnCombatItemTriggered(
            isPlayerOwned: true,
            cardSize: 2,
            isFastForward: true,
            liveCombatAllowed: true
        );
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Equal(2, sink.Triggered.Count);
        clock.Advance(50);
        controller.OnCombatItemTriggered(
            isPlayerOwned: true,
            cardSize: 2,
            isFastForward: true,
            liveCombatAllowed: true
        );
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Equal(3, sink.Triggered.Count);

        // Pause drops per-frame triggers without emitting.
        clock.Advance(400);
        controller.OnCombatItemTriggered(
            isPlayerOwned: true,
            cardSize: 2,
            isFastForward: false,
            liveCombatAllowed: true
        );
        controller.FlushFrame(
            canEmit: true,
            isGamePaused: true,
            deltaGameMs: 0,
            isCombatActive: true
        );
        Assert.Equal(3, sink.Triggered.Count);

        // Crit collides with SandstormCountdown: Crit fires, SandstormCountdown defers 45ms and still fires once.
        clock.Advance(100);
        controller.OnCombatCriticalHit(isPlayerDealt: true, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Equal(4, sink.Triggered.Count);
        Assert.Equal(HapticCue.CardDrop, sink.Triggered[^1]);
        clock.Advance(20);
        controller.OnSandstormCountdownStarted(liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 20, isCombatActive: true);
        Assert.Equal(4, sink.Triggered.Count);
        clock.Advance(30);
        controller.FlushFrame(canEmit: true, deltaGameMs: 30, isCombatActive: true);
        Assert.Equal(5, sink.Triggered.Count);
        Assert.Equal(HapticCue.SoftReject, sink.Triggered[^1]);

        // Direction 1: SandstormStart fires first (priority 4), scheduled CombatHeavyHit (priority 5) 50ms later cuts through!
        clock.Advance(300);
        controller.OnCombatHitStunStarted(
            travelTimeSec: 0.05f,
            pctHpLost: 0.4f,
            liveCombatAllowed: true,
            currentFrame: 20
        );
        controller.OnSandstormStarted(liveCombatAllowed: true);
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 16,
            isCombatActive: true,
            currentFrame: 20
        );
        Assert.Equal(6, sink.Triggered.Count);
        Assert.Equal(HapticCue.BoardSlam, sink.Triggered[^1]);
        clock.Advance(50);
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 50,
            isCombatActive: true,
            currentFrame: 21
        );
        Assert.Equal(7, sink.Triggered.Count);
        Assert.Equal(HapticCue.CombatHeavyHit, sink.Triggered[^1]);

        // Direction 2 (fresh combat): CombatHeavyHit fires first, SandstormStart 40ms later defers past 100ms hold and still fires!
        clock.Advance(500);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        var beforeDir2 = sink.Triggered.Count;
        controller.OnCombatHitStunStarted(
            travelTimeSec: 0f,
            pctHpLost: 0.4f,
            liveCombatAllowed: true,
            currentFrame: 30
        );
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 16,
            isCombatActive: true,
            currentFrame: 31
        );
        Assert.Equal(beforeDir2 + 1, sink.Triggered.Count);
        Assert.Equal(HapticCue.CombatHeavyHit, sink.Triggered[^1]);
        clock.Advance(40);
        controller.OnSandstormStarted(liveCombatAllowed: true);
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 40,
            isCombatActive: true,
            currentFrame: 32
        );
        Assert.Equal(beforeDir2 + 1, sink.Triggered.Count);
        clock.Advance(70);
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 70,
            isCombatActive: true,
            currentFrame: 33
        );
        Assert.Equal(beforeDir2 + 2, sink.Triggered.Count);
        Assert.Equal(HapticCue.BoardSlam, sink.Triggered[^1]);

        // Sandstorm ticks throttle to 450ms.
        clock.Advance(200);
        controller.OnSandstormTick(liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        var afterTick1 = sink.Triggered.Count;
        Assert.Equal(HapticCue.CardLand, sink.Triggered[^1]);
        clock.Advance(449);
        controller.OnSandstormTick(liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Equal(afterTick1, sink.Triggered.Count);
        clock.Advance(1);
        controller.OnSandstormTick(liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Equal(afterTick1 + 1, sink.Triggered.Count);

        // Same-frame lethal silencing (Order A: Crit -> Died -> Flush => ONLY CombatImpactWin).
        clock.Advance(500);
        var beforeDeathA = sink.Triggered.Count;
        controller.OnCombatCriticalHit(isPlayerDealt: true, liveCombatAllowed: true);
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Equal(beforeDeathA + 1, sink.Triggered.Count);
        Assert.Equal(HapticCue.CombatImpactWin, sink.Triggered[^1]);

        // Same-frame lethal silencing (Order B: Died -> Crit -> Flush => ONLY CombatImpactWin).
        clock.Advance(500);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        var beforeDeathB = sink.Triggered.Count;
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.OnCombatCriticalHit(isPlayerDealt: true, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 16, isCombatActive: true);
        Assert.Equal(beforeDeathB + 1, sink.Triggered.Count);
        Assert.Equal(HapticCue.CombatImpactWin, sink.Triggered[^1]);
    }

    [Fact]
    public void Combat_hit_stun_syncs_to_travel_time_respects_cooldown_and_skips_lethal_blows()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );

        // Long-frame hitch (205ms) on the launch frame must NOT fire a 200ms projectile on that same frame.
        controller.OnCombatHitStunStarted(
            travelTimeSec: 0.2f,
            pctHpLost: 0.4f,
            liveCombatAllowed: true,
            isLethal: false,
            currentFrame: 10
        );
        controller.FlushFrame(
            canEmit: true,
            deltaGameMs: 205.0,
            isCombatActive: true,
            currentFrame: 10
        );
        Assert.Empty(sink.Triggered);

        // Subsequent frames accumulate 200ms of scaled game time and fire CombatHeavyHit exactly once.
        for (var i = 0; i < 10; i++)
        {
            clock.Advance(20);
            controller.FlushFrame(
                canEmit: true,
                deltaGameMs: 20.0,
                isCombatActive: true,
                currentFrame: 11 + i
            );
        }
        Assert.Equal(new[] { HapticCue.CombatHeavyHit }, sink.Triggered);

        // Second HitStun within 350ms cooldown is suppressed.
        clock.Advance(100);
        controller.OnCombatHitStunStarted(
            travelTimeSec: 0.05f,
            pctHpLost: 0.4f,
            liveCombatAllowed: true,
            isLethal: false
        );
        clock.Advance(50);
        controller.FlushFrame(canEmit: true, deltaGameMs: 50, isCombatActive: true);
        Assert.Single(sink.Triggered);

        // Lethal HitStun (70ms travel before 100ms CombatantDied) is skipped so CombatImpactWin owns the KO exclusively.
        clock.Advance(500);
        controller.OnCombatHitStunStarted(
            travelTimeSec: 0.07f,
            pctHpLost: 0.9f,
            liveCombatAllowed: true,
            isLethal: true
        );
        clock.Advance(80);
        controller.FlushFrame(canEmit: true, deltaGameMs: 80, isCombatActive: true);
        Assert.Single(sink.Triggered);

        clock.Advance(20);
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 20, isCombatActive: true);
        Assert.Equal(new[] { HapticCue.CombatHeavyHit, HapticCue.CombatImpactWin }, sink.Triggered);

        // Pending non-lethal HitStun on a draw is also cancelled cleanly when CombatantDied fires.
        clock.Advance(500);
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: true),
            liveCombatAllowed: true
        );
        controller.OnCombatHitStunStarted(
            travelTimeSec: 0.07f,
            pctHpLost: 0.9f,
            liveCombatAllowed: true,
            isLethal: true
        );
        clock.Advance(80);
        controller.FlushFrame(canEmit: true, deltaGameMs: 80, isCombatActive: true);
        controller.OnCombatantDied(HapticCombatant.Player, liveCombatAllowed: true);
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        controller.FlushFrame(canEmit: true, deltaGameMs: 20, isCombatActive: true);
        Assert.Equal(2, sink.Triggered.Count);
    }

    [Fact]
    public void Idle_frame_fast_path_tracks_pending_and_cancellable_work_without_dropping_edges()
    {
        var clock = new FakeClock(1_000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        Assert.False(controller.HasPendingFrameWork);
        Assert.False(controller.HasPendingBannerWork);
        Assert.False(controller.HasCancellableWork);

        clock.Advance(16);
        controller.TickIdleFrame();
        Assert.Empty(sink.Triggered);

        controller.OnCardDragStarted(
            new HapticCardSlot("c1", IsPlayerOwned: true, Section: 0, LeftSocketId: 1),
            liveInteractive: true
        );
        Assert.Equal(new[] { HapticCue.SoftTick }, sink.Triggered);
        Assert.False(controller.HasPendingFrameWork);
        Assert.True(controller.HasCancellableWork);
        controller.OnDragEnded();
        Assert.False(controller.HasCancellableWork);

        // Encounter slam clamps below 100ms to 100ms; use 120ms and verify pending before/after.
        controller.OnEncounterClickPresentationStarted(
            liveGameplayAllowed: true,
            slamDelayMs: 120,
            currentFrame: 10
        );
        Assert.True(controller.HasPendingFrameWork);
        Assert.False(controller.HasPendingBannerWork);
        Assert.True(controller.HasCancellableWork);

        clock.Advance(60);
        controller.FlushFrame(
            canEmit: true,
            isBannerAnimating: false,
            isGamePaused: false,
            deltaGameMs: 60,
            isCombatActive: false,
            currentFrame: 11
        );
        Assert.Equal(new[] { HapticCue.SoftTick }, sink.Triggered);
        Assert.True(controller.HasPendingFrameWork);

        clock.Advance(70);
        controller.FlushFrame(
            canEmit: true,
            isBannerAnimating: false,
            isGamePaused: false,
            deltaGameMs: 70,
            isCombatActive: false,
            currentFrame: 12
        );
        Assert.Equal(new[] { HapticCue.SoftTick, HapticCue.BoardSlam }, sink.Triggered);
        Assert.False(controller.HasPendingFrameWork);
        Assert.False(controller.HasCancellableWork);

        // Pre-existing isBannerAnimating=true on the death frame after idle ticks must not false-fire
        // VictoryBanner on the same frame it is armed; only a genuine false->true transition fires it.
        clock.Advance(500);
        controller.TickIdleFrame();
        controller.OnCombatSimReceived(
            new HapticCombatResult(HapticCombatant.Player, HapticCombatant.Opponent, IsDraw: false),
            liveCombatAllowed: true
        );
        controller.OnCombatantDied(HapticCombatant.Opponent, liveCombatAllowed: true);
        Assert.True(controller.HasPendingFrameWork);
        Assert.True(controller.HasPendingBannerWork);

        controller.FlushFrame(
            canEmit: true,
            isBannerAnimating: true,
            isGamePaused: false,
            deltaGameMs: 16,
            isCombatActive: true,
            currentFrame: 20
        );
        Assert.Equal(
            new[] { HapticCue.SoftTick, HapticCue.BoardSlam, HapticCue.CombatImpactWin },
            sink.Triggered
        );
        Assert.True(controller.HasPendingFrameWork);
        Assert.True(controller.HasPendingBannerWork);

        clock.Advance(100);
        controller.FlushFrame(
            canEmit: true,
            isBannerAnimating: false,
            isGamePaused: false,
            deltaGameMs: 100,
            isCombatActive: false,
            currentFrame: 21
        );
        Assert.True(controller.HasPendingFrameWork);
        Assert.True(controller.HasPendingBannerWork);

        clock.Advance(100);
        controller.FlushFrame(
            canEmit: true,
            isBannerAnimating: true,
            isGamePaused: false,
            deltaGameMs: 100,
            isCombatActive: false,
            currentFrame: 22
        );
        Assert.Contains(HapticCue.VictoryBanner, sink.Triggered);
        Assert.True(controller.HasPendingFrameWork);
        Assert.True(controller.HasPendingBannerWork);

        clock.Advance(100);
        controller.FlushFrame(
            canEmit: true,
            isBannerAnimating: false,
            isGamePaused: false,
            deltaGameMs: 100,
            isCombatActive: false,
            currentFrame: 23
        );
        Assert.False(controller.HasPendingFrameWork);
        Assert.False(controller.HasPendingBannerWork);
    }

    [Fact]
    public void Unmatched_board_suppression_expires_on_next_frame_while_fusion_suppression_persists()
    {
        var clock = new FakeClock(1000);
        var sink = new RecordingSink();
        var controller = new MobileHapticController(() => true, clock.Now, sink);

        controller.OnSkillUpgraded(
            liveNonCombatAllowed: true,
            skillTemplateId: "skill-board",
            suppressedByBoardAnim: true,
            currentFrame: 10
        );
        Assert.True(controller.HasCancellableWork);

        controller.TickIdleFrame(currentFrame: 10);
        Assert.True(controller.HasCancellableWork);

        controller.TickIdleFrame(currentFrame: 11);
        Assert.False(controller.HasCancellableWork);

        controller.OnSkillPurchaseFlyStarted(
            skillTier: 2,
            liveNonCombatAllowed: true,
            slamDelayMs: 120,
            isFusion: true,
            skillTemplateId: "skill-fusion",
            currentFrame: 12
        );
        clock.Advance(130);
        controller.FlushFrame(
            canEmit: true,
            isBannerAnimating: false,
            isGamePaused: false,
            deltaGameMs: 130,
            isCombatActive: false,
            currentFrame: 13
        );
        Assert.Single(sink.Triggered, HapticCue.SkillSlam);
        Assert.True(controller.HasCancellableWork);

        controller.TickIdleFrame(currentFrame: 14);
        Assert.True(controller.HasCancellableWork);

        controller.OnSkillUpgraded(
            liveNonCombatAllowed: true,
            skillTemplateId: "skill-fusion",
            suppressedByBoardAnim: false,
            currentFrame: 15
        );
        Assert.Single(sink.Triggered);
        Assert.False(controller.HasCancellableWork);
    }

    private sealed class FakeClock(long startMs)
    {
        private long _now = startMs;

        public long Now() => _now;

        public void Advance(long ms) => _now += ms;
    }

    private readonly record struct TriggerCall(HapticCue Cue, float Scale, float Sharpness);

    private sealed class RecordingSink : IHapticFeedbackSink
    {
        public bool IsAvailable { get; set; } = true;

        public List<HapticCue> Prepared { get; } = new();

        public List<HapticCue> Triggered { get; } = new();

        public List<TriggerCall> TriggeredCalls { get; } = new();

        public void Prepare(HapticCue cue) => Prepared.Add(cue);

        public void Trigger(HapticCue cue, float intensityScale = 1f, float sharpnessBias = 0f)
        {
            Triggered.Add(cue);
            TriggeredCalls.Add(new TriggerCall(cue, intensityScale, sharpnessBias));
        }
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
        public string Key { get; } = key;

        public T DefaultValue { get; } = defaultValue;

        public T Value
        {
            get =>
                values.TryGetValue(Key, out var value) && value is T typed ? typed : DefaultValue;
            set => values[Key] = value;
        }
    }
}
