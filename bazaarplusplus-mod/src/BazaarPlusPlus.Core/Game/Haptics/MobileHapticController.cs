#nullable enable

namespace BazaarPlusPlus.Game.Haptics;

public sealed class MobileHapticController
{
    public const long DefaultInteractionCooldownMs = 35;
    public const long DefaultPostOutcomeQuietMs = 300;
    public const long DefaultBannerWindowMs = 6000;

    private readonly Func<bool> _isEnabled;
    private readonly Func<long> _nowMs;
    private readonly IHapticFeedbackSink _sink;
    private readonly long _interactionCooldownMs;
    private readonly long _postOutcomeQuietMs;
    private readonly long _bannerWindowMs;

    private HapticCardSlot? _activeDrag;
    private HapticCombatResult? _pendingCombatOutcome;
    private bool _combatOutcomeConsumed;
    private byte _combatDeadInFrame;
    private HapticCue? _pendingBannerCue;
    private long _pendingBannerRemainingMs;
    private long _lastFlushAtMs = long.MinValue;
    private bool _wasBannerAnimating;
    private bool _wasGamePaused;
    private long _lastInteractionAtMs = long.MinValue;
    private int _lastInteractionPriority;
    private long _quietLightUntilMs = long.MinValue;
    private long _suppressCardFocusUntilMs = long.MinValue;
    private long _domainEventSequence;

    public MobileHapticController(
        Func<bool> isEnabled,
        Func<long> nowMs,
        IHapticFeedbackSink sink,
        long interactionCooldownMs = DefaultInteractionCooldownMs,
        long postOutcomeQuietMs = DefaultPostOutcomeQuietMs,
        long bannerWindowMs = DefaultBannerWindowMs
    )
    {
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _nowMs = nowMs ?? throw new ArgumentNullException(nameof(nowMs));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _interactionCooldownMs = Math.Max(0, interactionCooldownMs);
        _postOutcomeQuietMs = Math.Max(0, postOutcomeQuietMs);
        _bannerWindowMs = Math.Max(0, bannerWindowMs);
    }

    public long DomainEventSequence => _domainEventSequence;

    private bool IsReady => _isEnabled() && _sink.IsAvailable;

    public void OnSettingsToggled(bool enabled)
    {
        _domainEventSequence++;
        if (!enabled)
        {
            OnContextInterrupted();
            return;
        }

        if (!_sink.IsAvailable)
            return;

        _lastInteractionAtMs = _nowMs();
        _lastInteractionPriority = Priority(HapticCue.EventSelect);
        _sink.Trigger(HapticCue.EventSelect);
    }

    public void OnUiButtonClicked(bool uiTapAllowed) =>
        TryEmitImmediate(HapticCue.ButtonTap, uiTapAllowed, isDomainEvent: false);

    public void OnCardFocused(bool liveInteractive)
    {
        if (!liveInteractive || !IsReady)
            return;
        var now = _nowMs();
        if (_suppressCardFocusUntilMs != long.MinValue && now < _suppressCardFocusUntilMs)
            return;
        TryEmitImmediate(HapticCue.SoftTick, liveInteractive, isDomainEvent: false);
    }

    public void OnQuickConfirmArmed(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.SoftTick, liveInteractive, isDomainEvent: false);

    public void OnQuickConfirmEnded() => _suppressCardFocusUntilMs = _nowMs() + 50;

    public void OnCardDragStarted(HapticCardSlot? slot, bool liveInteractive)
    {
        _activeDrag = null;
        if (!liveInteractive || !IsReady)
            return;
        if (slot is { IsPlayerOwned: true } origin && !string.IsNullOrEmpty(origin.InstanceId))
            _activeDrag = origin;

        _sink.Prepare(HapticCue.CardDrop);
        TryEmitImmediate(HapticCue.SoftTick, liveInteractive, isDomainEvent: true);
    }

    public void OnItemDropped(HapticCardSlot? currentSlot, bool liveInteractive)
    {
        var origin = _activeDrag;
        _activeDrag = null;
        if (origin is not { } start || !liveInteractive || !IsReady)
            return;
        if (
            currentSlot is not { IsPlayerOwned: true } dropped
            || !string.Equals(start.InstanceId, dropped.InstanceId, StringComparison.Ordinal)
        )
            return;

        var moved = start.Section != dropped.Section || start.LeftSocketId != dropped.LeftSocketId;
        TryEmitImmediate(
            moved ? HapticCue.CardDrop : HapticCue.SoftTick,
            liveInteractive,
            isDomainEvent: true
        );
    }

    public void OnItemDroppedOnPedestal(string? instanceId, bool liveInteractive)
    {
        var origin = _activeDrag;
        _activeDrag = null;
        if (origin is not { } start || !liveInteractive || !IsReady)
            return;
        if (
            string.IsNullOrEmpty(instanceId)
            || !string.Equals(start.InstanceId, instanceId, StringComparison.Ordinal)
        )
            return;

        TryEmitImmediate(HapticCue.CardDrop, liveInteractive, isDomainEvent: true);
    }

    public void OnItemPurchased(bool liveInteractive)
    {
        _activeDrag = null;
        TryEmitImmediate(HapticCue.CoinClink, liveInteractive, isDomainEvent: true);
    }

    public void OnCardSold(bool liveInteractive)
    {
        _activeDrag = null;
        TryEmitImmediate(HapticCue.CoinClink, liveInteractive, isDomainEvent: true);
    }

    public void OnRerollPressed(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.Reroll, liveInteractive, isDomainEvent: true);

    public void OnEncounterSelected(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.EventSelect, liveInteractive, isDomainEvent: true);

    public void OnSkillSelected(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.EventSelect, liveInteractive, isDomainEvent: true);

    public void OnStateExited(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.ButtonTap, liveInteractive, isDomainEvent: true);

    public void OnStorageToggled(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.CardDrop, liveInteractive, isDomainEvent: true);

    public void OnCardUpgraded(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.UpgradeSpark, liveInteractive, isDomainEvent: true);

    public void OnCardEnchanted(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.UpgradeSpark, liveInteractive, isDomainEvent: true);

    public void OnLevelUp(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.UpgradeSpark, liveInteractive, isDomainEvent: true);

    public void OnActionRejected(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.SoftReject, liveInteractive, isDomainEvent: true);

    public void OnCombatSpeedChanged(bool uiTapAllowed) =>
        TryEmitImmediate(HapticCue.SoftTick, uiTapAllowed, isDomainEvent: true);

    public void OnCombatSimReceived(HapticCombatResult result, bool liveCombatAllowed)
    {
        _activeDrag = null;
        _combatDeadInFrame = 0;
        _combatOutcomeConsumed = false;
        _pendingBannerCue = null;
        _pendingBannerRemainingMs = 0;
        _pendingCombatOutcome =
            liveCombatAllowed && !result.IsDraw && result.Winner != result.Loser ? result : null;
    }

    public void OnCombatantDied(HapticCombatant deadCombatant, bool liveCombatAllowed)
    {
        if (
            !liveCombatAllowed
            || !IsReady
            || _combatOutcomeConsumed
            || _pendingCombatOutcome is null
        )
            return;

        _combatDeadInFrame |= CombatantBit(deadCombatant);
    }

    public void OnCombatEnded()
    {
        _pendingCombatOutcome = null;
        _combatOutcomeConsumed = false;
        _combatDeadInFrame = 0;
    }

    public void OnAppSuspended()
    {
        _activeDrag = null;
        _combatDeadInFrame = 0;
        _pendingBannerCue = null;
        _pendingBannerRemainingMs = 0;
        _lastFlushAtMs = long.MinValue;
        _wasBannerAnimating = false;
        _wasGamePaused = false;
    }

    public void OnContextInterrupted()
    {
        OnAppSuspended();
        _pendingCombatOutcome = null;
        _combatOutcomeConsumed = false;
    }

    public void FlushFrame(bool canEmit, bool isBannerAnimating = false, bool isGamePaused = false)
    {
        var now = _nowMs();
        var deltaMs = _lastFlushAtMs == long.MinValue ? 0L : Math.Max(0L, now - _lastFlushAtMs);
        _lastFlushAtMs = now;
        var wasGamePaused = _wasGamePaused;
        _wasGamePaused = isGamePaused;

        var bannerJustStarted = isBannerAnimating && !_wasBannerAnimating;
        _wasBannerAnimating = isBannerAnimating;

        HapticCue? combatCue = null;
        var armedBannerThisFrame = false;
        var deadMask = _combatDeadInFrame;
        _combatDeadInFrame = 0;
        if (
            deadMask != 0
            && canEmit
            && IsReady
            && !_combatOutcomeConsumed
            && _pendingCombatOutcome is { } result
        )
        {
            var expectedLoserBit = CombatantBit(result.Loser);
            var bothMask = (byte)(
                CombatantBit(HapticCombatant.Player) | CombatantBit(HapticCombatant.Opponent)
            );
            if (deadMask == expectedLoserBit)
            {
                _combatOutcomeConsumed = true;
                var playerWon = result.Winner == HapticCombatant.Player;
                combatCue = playerWon ? HapticCue.CombatImpactWin : HapticCue.CombatImpactLoss;
                _pendingBannerCue = playerWon ? HapticCue.VictoryBanner : HapticCue.DefeatBanner;
                _pendingBannerRemainingMs = _bannerWindowMs;
                armedBannerThisFrame = true;
                _sink.Prepare(_pendingBannerCue.Value);
            }
            else if (deadMask == bothMask)
            {
                _combatOutcomeConsumed = true;
            }
        }

        if (_pendingBannerCue is { } bannerCue)
        {
            if (!armedBannerThisFrame && !isGamePaused && !wasGamePaused)
                _pendingBannerRemainingMs -= deltaMs;

            if (_pendingBannerRemainingMs < 0)
            {
                _pendingBannerCue = null;
                _pendingBannerRemainingMs = 0;
            }
            else if (bannerJustStarted && canEmit && IsReady)
            {
                _pendingBannerCue = null;
                _pendingBannerRemainingMs = 0;
                if (combatCue is null || Priority(bannerCue) > Priority(combatCue.Value))
                    combatCue = bannerCue;
            }
        }

        if (combatCue is not { } chosen || !canEmit || !IsReady)
            return;

        _quietLightUntilMs = now + _postOutcomeQuietMs;
        _lastInteractionAtMs = now;
        _lastInteractionPriority = Priority(chosen);
        _sink.Trigger(chosen);
    }

    private void TryEmitImmediate(HapticCue cue, bool canEmit, bool isDomainEvent)
    {
        if (!canEmit || !IsReady)
            return;

        if (isDomainEvent)
            _domainEventSequence++;

        var now = _nowMs();
        if (_quietLightUntilMs != long.MinValue && now < _quietLightUntilMs)
            return;

        var prio = Priority(cue);
        if (
            _lastInteractionAtMs != long.MinValue
            && now - _lastInteractionAtMs < _interactionCooldownMs
            && prio <= _lastInteractionPriority
        )
            return;

        _lastInteractionAtMs = now;
        _lastInteractionPriority = prio;
        _sink.Trigger(cue);
    }

    private static int Priority(HapticCue cue) =>
        cue switch
        {
            HapticCue.VictoryBanner or HapticCue.DefeatBanner => 6,
            HapticCue.CombatImpactWin or HapticCue.CombatImpactLoss => 5,
            HapticCue.CoinClink or HapticCue.Reroll or HapticCue.UpgradeSpark => 4,
            HapticCue.EventSelect or HapticCue.CardDrop or HapticCue.SoftReject => 3,
            HapticCue.ButtonTap => 2,
            _ => 1,
        };

    private static byte CombatantBit(HapticCombatant combatant) =>
        combatant == HapticCombatant.Player ? (byte)1 : (byte)2;
}
