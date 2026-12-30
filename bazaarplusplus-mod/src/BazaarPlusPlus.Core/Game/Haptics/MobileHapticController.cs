#nullable enable

namespace BazaarPlusPlus.Game.Haptics;

public sealed class MobileHapticController
{
    public const long DefaultInteractionCooldownMs = 35;
    public const long DefaultPostOutcomeQuietMs = 300;
    public const long DefaultBannerWindowMs = 6000;
    public const long DefaultPrewarmCooldownMs = 350;
    public const long DefaultCardLandCooldownMs = 150;
    public const long DefaultPortraitAppearCooldownMs = 100;
    public const long DefaultCardLandWaveWindowMs = 1500;
    public const int DefaultCardLandMaxPerWave = 3;
    public const long DefaultManualDropLandSuppressMs = 650;
    public const long DefaultEncounterClickSlamMs = 667;
    public const long DefaultMagicMirrorClickSlamMs = 1295;
    public const long DefaultSkillPurchaseSlamMs = 883;
    public const long DefaultCardCarpetPurchaseSlamMs = 400;
    public const long DefaultCardStashPurchaseSlamMs = 585;
    public const long DefaultLevelUpBurstMs = 1417;
    public const long DefaultFusionBurstCooldownMs = 450;
    public const long DefaultHeavySlamCooldownMs = 300;
    public const long DefaultStashFlashCooldownMs = 180;
    public const long DefaultCombatHeavyHitCooldownMs = 350;
    public const long DefaultLevelUpCooldownMs = 2000;
    public const double ScheduledPrewarmLeadMs = 140.0;
    public const double MaxScheduledOvershootMs = 250.0;

    private const int MaxScheduledImpacts = 8;
    private const byte TagNone = 0;
    private const byte TagEncounterSlam = 1;
    private const byte TagLevelUpBurst = 2;
    private const byte TagSkillSlam = 3;

    private struct ScheduledImpact
    {
        public HapticCue Cue;
        public double RemainingGameMs;
        public float IntensityScale;
        public float SharpnessBias;
        public bool Prewarmed;
        public bool RequiresCombat;
        public bool RequiresNonCombat;
        public byte DedupeTag;
        public int EnqueuedFrame;
        public Func<bool>? IsValid;
    }

    private readonly Func<bool> _isEnabled;
    private readonly Func<long> _nowMs;
    private readonly IHapticFeedbackSink _sink;
    private readonly long _interactionCooldownMs;
    private readonly long _postOutcomeQuietMs;
    private readonly long _bannerWindowMs;
    private readonly long _prewarmCooldownMs;
    private readonly ScheduledImpact[] _scheduled = new ScheduledImpact[MaxScheduledImpacts];
    private int _scheduledCount;

    private HapticCardSlot? _activeDrag;
    private string? _draggingCardId;
    private long _lastPrewarmAtMs = long.MinValue;
    private long _lastCardLandAtMs = long.MinValue;
    private long _cardLandWaveStartMs = long.MinValue;
    private int _cardLandWaveCount;
    private long _lastFusionBurstAtMs = long.MinValue;
    private long _lastHeavySlamAtMs = long.MinValue;
    private long _lastStashFlashAtMs = long.MinValue;
    private long _lastCombatHeavyHitAtMs = long.MinValue;
    private long _lastLevelUpBurstAtMs = long.MinValue;
    private string? _suppressedFusionSkillTemplateId;
    private string? _lastBoardSuppressedSkillTemplateId;
    private int _lastBoardSuppressedSkillFrame = -1;
    private readonly Dictionary<string, long> _suppressedLandUntilByCard = new(
        StringComparer.Ordinal
    );

    private HapticCombatResult? _pendingCombatOutcome;
    private bool _combatOutcomeConsumed;
    private byte _combatDeadInFrame;
    private bool _anyDeathInFrame;
    private HapticCue? _pendingBannerCue;
    private long _pendingBannerRemainingMs;
    private long _lastFlushAtMs = long.MinValue;
    private bool _wasBannerAnimating;
    private bool _wasGamePaused;
    private long _lastInteractionHoldUntilMs = long.MinValue;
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
        long bannerWindowMs = DefaultBannerWindowMs,
        long prewarmCooldownMs = DefaultPrewarmCooldownMs
    )
    {
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _nowMs = nowMs ?? throw new ArgumentNullException(nameof(nowMs));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _interactionCooldownMs = Math.Max(0, interactionCooldownMs);
        _postOutcomeQuietMs = Math.Max(0, postOutcomeQuietMs);
        _bannerWindowMs = Math.Max(0, bannerWindowMs);
        _prewarmCooldownMs = Math.Max(0, prewarmCooldownMs);
    }

    public long DomainEventSequence => _domainEventSequence;

    public bool IsEnabled => IsReady;

    public bool HasPendingFrameWork =>
        _anyDeathInFrame
        || _combatDeadInFrame != 0
        || _pendingBannerCue.HasValue
        || _wasBannerAnimating
        || _scheduledCount > 0;

    public bool HasPendingBannerWork =>
        _anyDeathInFrame
        || _combatDeadInFrame != 0
        || _pendingBannerCue.HasValue
        || _wasBannerAnimating;

    public bool HasCancellableWork =>
        _scheduledCount > 0
        || _activeDrag.HasValue
        || _draggingCardId != null
        || _suppressedFusionSkillTemplateId != null
        || _lastBoardSuppressedSkillTemplateId != null;

    public void TickIdleFrame(int currentFrame = -1)
    {
        _lastFlushAtMs = _nowMs();
        _wasGamePaused = false;
        ExpireBoardSuppression(currentFrame);
    }

    private void ExpireBoardSuppression(int currentFrame)
    {
        if (
            _lastBoardSuppressedSkillTemplateId != null
            && currentFrame >= 0
            && currentFrame > _lastBoardSuppressedSkillFrame
        )
        {
            _lastBoardSuppressedSkillTemplateId = null;
            _lastBoardSuppressedSkillFrame = -1;
        }
    }

    private bool IsReady => _isEnabled() && _sink.IsAvailable;

    public void OnPointerPressed(bool uiTapAllowed)
    {
        if (!uiTapAllowed || !IsReady)
            return;

        var now = _nowMs();
        if (_lastPrewarmAtMs != long.MinValue && now - _lastPrewarmAtMs < _prewarmCooldownMs)
            return;

        _lastPrewarmAtMs = now;
        _sink.Prepare(HapticCue.ButtonTap);
    }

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

        RecordEmission(_nowMs(), HapticCue.EventSelect);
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

    public void OnCardDragStarted(
        HapticCardSlot? slot,
        bool liveInteractive,
        string? cardInstanceId = null
    )
    {
        ClearDragState();
        if (!liveInteractive || !IsReady)
            return;

        _draggingCardId = !string.IsNullOrEmpty(cardInstanceId) ? cardInstanceId : slot?.InstanceId;
        if (slot is { IsPlayerOwned: true } origin && !string.IsNullOrEmpty(origin.InstanceId))
            _activeDrag = origin;

        _sink.Prepare(HapticCue.CardDrop);
        TryEmitImmediate(HapticCue.SoftTick, liveInteractive, isDomainEvent: true);
    }

    public void OnDragHoverEnded()
    {
        SuppressManualCardLand(_draggingCardId);
        _draggingCardId = null;
    }

    public void OnDragEnded()
    {
        SuppressManualCardLand(_draggingCardId);
        ClearDragState();
    }

    public void OnItemDropped(HapticCardSlot? currentSlot, bool liveInteractive)
    {
        var origin = _activeDrag;
        var draggedId = _draggingCardId;
        SuppressManualCardLand(origin?.InstanceId ?? currentSlot?.InstanceId ?? draggedId);
        ClearDragState();
        if (origin is not { } start || !liveInteractive || !IsReady)
            return;
        if (
            currentSlot is not { IsPlayerOwned: true } dropped
            || !string.Equals(start.InstanceId, dropped.InstanceId, StringComparison.Ordinal)
        )
            return;

        var moved = start.Section != dropped.Section || start.LeftSocketId != dropped.LeftSocketId;
        if (!moved)
            return;

        var (scale, sharpness) = CardDropModulation(dropped.Size);
        TryEmitImmediate(
            HapticCue.CardDrop,
            liveInteractive,
            isDomainEvent: true,
            intensityScale: scale,
            sharpnessBias: sharpness
        );
    }

    public void OnItemDroppedOnPedestal(string? instanceId, bool liveInteractive)
    {
        var origin = _activeDrag;
        var draggedId = _draggingCardId;
        SuppressManualCardLand(instanceId ?? origin?.InstanceId ?? draggedId);
        ClearDragState();
        if (origin is not { } start || !liveInteractive || !IsReady)
            return;
        if (
            string.IsNullOrEmpty(instanceId)
            || !string.Equals(start.InstanceId, instanceId, StringComparison.Ordinal)
        )
            return;

        var (scale, sharpness) = CardDropModulation(start.Size);
        TryEmitImmediate(
            HapticCue.CardDrop,
            liveInteractive,
            isDomainEvent: true,
            intensityScale: scale,
            sharpnessBias: sharpness
        );
    }

    public void OnItemPurchased(bool liveInteractive, string? cardInstanceId = null)
    {
        var targetId = !string.IsNullOrEmpty(cardInstanceId) ? cardInstanceId : _draggingCardId;
        if (liveInteractive && IsReady)
            SuppressManualCardLand(targetId);
        ClearDragState();
        TryEmitImmediate(HapticCue.CoinClink, liveInteractive, isDomainEvent: true);
    }

    public void OnCardSold(bool liveInteractive, string? cardInstanceId = null)
    {
        var targetId = !string.IsNullOrEmpty(cardInstanceId) ? cardInstanceId : _draggingCardId;
        if (liveInteractive && IsReady)
            SuppressManualCardLand(targetId);
        ClearDragState();
        TryEmitImmediate(HapticCue.CoinClink, liveInteractive, isDomainEvent: true);
    }

    public void OnCardLanded(
        bool liveNonCombatAllowed,
        int cardSize = 2,
        int cardTier = 0,
        string? cardInstanceId = null
    )
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        var now = _nowMs();
        if (!string.IsNullOrEmpty(cardInstanceId))
        {
            if (string.Equals(cardInstanceId, _draggingCardId, StringComparison.Ordinal))
                return;
            if (IsCardLandSuppressed(cardInstanceId, now))
                return;
        }
        TryEmitWaveLand(now, liveNonCombatAllowed, cardSize, cardTier, isPortrait: false);
    }

    public void OnPortraitAppeared(bool liveNonCombatAllowed)
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        TryEmitWaveLand(_nowMs(), liveNonCombatAllowed, cardSize: 2, cardTier: 1, isPortrait: true);
    }

    public void OnEncounterClickPresentationStarted(
        bool liveGameplayAllowed,
        long slamDelayMs = DefaultEncounterClickSlamMs,
        Func<bool>? isValid = null,
        int currentFrame = -1
    )
    {
        if (!liveGameplayAllowed || !IsReady)
            return;

        var delayMs = Math.Clamp(slamDelayMs, 100L, 1500L);
        ScheduleImpact(
            HapticCue.BoardSlam,
            delayMs,
            intensityScale: 1.00f,
            sharpnessBias: 0.00f,
            requiresCombat: false,
            requiresNonCombat: false,
            dedupeTag: TagEncounterSlam,
            preserveExistingOnDedupe: false,
            isValid: isValid,
            enqueuedFrame: currentFrame
        );
    }

    public void OnSkillPurchaseFlyStarted(
        int skillTier,
        bool liveNonCombatAllowed,
        long slamDelayMs = DefaultSkillPurchaseSlamMs,
        Func<bool>? isValid = null,
        bool isFusion = false,
        string? skillTemplateId = null,
        int currentFrame = -1
    )
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        if (isFusion && !string.IsNullOrEmpty(skillTemplateId))
        {
            var alreadySuppressedThisFrame =
                currentFrame >= 0
                && _lastBoardSuppressedSkillFrame == currentFrame
                && string.Equals(
                    _lastBoardSuppressedSkillTemplateId,
                    skillTemplateId,
                    StringComparison.Ordinal
                );
            if (alreadySuppressedThisFrame)
            {
                _lastBoardSuppressedSkillTemplateId = null;
                _lastBoardSuppressedSkillFrame = -1;
            }
            else
            {
                _suppressedFusionSkillTemplateId = skillTemplateId;
            }
        }
        var (scale, sharpness) = SkillSlamModulation(skillTier);
        ScheduleImpact(
            HapticCue.SkillSlam,
            Math.Clamp(slamDelayMs, 100L, 2000L),
            intensityScale: scale,
            sharpnessBias: sharpness,
            requiresCombat: false,
            requiresNonCombat: true,
            dedupeTag: TagSkillSlam,
            preserveExistingOnDedupe: false,
            isValid: isValid,
            enqueuedFrame: currentFrame
        );
    }

    public void OnSkillUpgraded(
        bool liveNonCombatAllowed,
        string? skillTemplateId = null,
        bool suppressedByBoardAnim = false,
        int currentFrame = -1
    )
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        if (
            !string.IsNullOrEmpty(skillTemplateId)
            && string.Equals(
                _suppressedFusionSkillTemplateId,
                skillTemplateId,
                StringComparison.Ordinal
            )
        )
        {
            _suppressedFusionSkillTemplateId = null;
            return;
        }

        if (suppressedByBoardAnim)
        {
            if (!string.IsNullOrEmpty(skillTemplateId) && currentFrame >= 0)
            {
                _lastBoardSuppressedSkillTemplateId = skillTemplateId;
                _lastBoardSuppressedSkillFrame = currentFrame;
            }
            return;
        }

        TryEmitImmediate(HapticCue.UpgradeSpark, liveNonCombatAllowed, isDomainEvent: true);
    }

    public void OnCardPurchaseCarpetFlyStarted(
        int cardSize,
        bool liveNonCombatAllowed,
        long slamDelayMs = DefaultCardCarpetPurchaseSlamMs,
        Func<bool>? isValid = null,
        int currentFrame = -1
    )
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        var (scale, sharpness) = CardDropModulation(cardSize);
        ScheduleImpact(
            HapticCue.CardDrop,
            Math.Clamp(slamDelayMs, 50L, 1500L),
            intensityScale: scale,
            sharpnessBias: sharpness,
            requiresCombat: false,
            requiresNonCombat: true,
            isValid: isValid,
            enqueuedFrame: currentFrame
        );
    }

    public void OnCardPurchaseStashFlyStarted(
        bool liveNonCombatAllowed,
        long slamDelayMs = DefaultCardStashPurchaseSlamMs,
        Func<bool>? isValid = null,
        int currentFrame = -1
    )
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        ScheduleImpact(
            HapticCue.CardDrop,
            Math.Clamp(slamDelayMs, 50L, 1500L),
            intensityScale: 0.74f,
            sharpnessBias: 0.18f,
            requiresCombat: false,
            requiresNonCombat: true,
            isValid: isValid,
            enqueuedFrame: currentFrame
        );
    }

    public void OnCardStashFlash(bool liveNonCombatAllowed)
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        var now = _nowMs();
        if (
            _lastStashFlashAtMs != long.MinValue
            && now - _lastStashFlashAtMs < DefaultStashFlashCooldownMs
        )
            return;

        if (
            TryEmitImmediate(
                HapticCue.CardDrop,
                liveNonCombatAllowed,
                isDomainEvent: false,
                intensityScale: 0.74f,
                sharpnessBias: 0.18f
            )
        )
            _lastStashFlashAtMs = now;
    }

    public void OnFusionBurst(bool liveNonCombatAllowed)
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        var now = _nowMs();
        if (
            _lastFusionBurstAtMs != long.MinValue
            && now - _lastFusionBurstAtMs < DefaultFusionBurstCooldownMs
        )
            return;

        if (TryEmitImmediate(HapticCue.UpgradeSpark, liveNonCombatAllowed, isDomainEvent: true))
            _lastFusionBurstAtMs = now;
    }

    public void OnHeavyBoardSlam(int cardSize, bool liveNonCombatAllowed)
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        var now = _nowMs();
        if (
            _lastHeavySlamAtMs != long.MinValue
            && now - _lastHeavySlamAtMs < DefaultHeavySlamCooldownMs
        )
            return;

        var (scale, sharpness) = HeavyBoardSlamModulation(cardSize);
        if (
            TryEmitImmediate(
                HapticCue.BoardSlam,
                liveNonCombatAllowed,
                isDomainEvent: true,
                intensityScale: scale,
                sharpnessBias: sharpness
            )
        )
            _lastHeavySlamAtMs = now;
    }

    public void OnLevelUpStarted(
        bool liveNonCombatAllowed,
        long burstDelayMs = DefaultLevelUpBurstMs,
        Func<bool>? isValid = null,
        int currentFrame = -1
    )
    {
        if (!liveNonCombatAllowed || !IsReady)
            return;

        var now = _nowMs();
        if (
            _lastLevelUpBurstAtMs != long.MinValue
            && now - _lastLevelUpBurstAtMs < DefaultLevelUpCooldownMs
        )
            return;

        ScheduleImpact(
            HapticCue.UpgradeSpark,
            Math.Clamp(burstDelayMs, 0L, 3000L),
            intensityScale: 1.00f,
            sharpnessBias: 0.00f,
            requiresCombat: false,
            requiresNonCombat: true,
            dedupeTag: TagLevelUpBurst,
            preserveExistingOnDedupe: true,
            isValid: isValid,
            enqueuedFrame: currentFrame
        );
    }

    public void OnCombatHitStunStarted(
        float travelTimeSec,
        float pctHpLost,
        bool liveCombatAllowed,
        bool isLethal = false,
        int currentFrame = -1
    )
    {
        if (!liveCombatAllowed || !IsReady || _combatOutcomeConsumed || isLethal)
            return;

        var delayMs = float.IsFinite(travelTimeSec)
            ? Math.Clamp((double)travelTimeSec * 1000.0, 0.0, 2000.0)
            : 0.0;
        var clampedPct = float.IsFinite(pctHpLost) ? Math.Clamp(pctHpLost, 0.15f, 1.0f) : 0.35f;
        var scale = Math.Clamp(0.68f + (clampedPct - 0.15f) * 0.36f, 0.68f, 0.98f);
        var sharpness = Math.Clamp(0.06f - (clampedPct - 0.15f) * 0.12f, -0.06f, 0.06f);
        ScheduleImpact(
            HapticCue.CombatHeavyHit,
            delayMs,
            intensityScale: scale,
            sharpnessBias: sharpness,
            requiresCombat: true,
            requiresNonCombat: false,
            enqueuedFrame: currentFrame
        );
    }

    public void OnAnimationQueueCancelled()
    {
        ClearScheduled();
        _suppressedFusionSkillTemplateId = null;
        _lastBoardSuppressedSkillTemplateId = null;
        _lastBoardSuppressedSkillFrame = -1;
    }

    public void OnRerollPressed(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.Reroll, liveInteractive, isDomainEvent: true);

    public void OnEncounterSelected(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.EventSelect, liveInteractive, isDomainEvent: true);

    public void OnSkillSelected(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.EventSelect, liveInteractive, isDomainEvent: true);

    public void OnStorageToggled(bool isOpen, bool liveInteractive) =>
        TryEmitImmediate(
            isOpen ? HapticCue.StorageOpen : HapticCue.StorageClose,
            liveInteractive,
            isDomainEvent: true
        );

    public void OnCardUpgraded(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.UpgradeSpark, liveInteractive, isDomainEvent: true);

    public void OnCardEnchanted(bool liveInteractive) =>
        TryEmitImmediate(HapticCue.UpgradeSpark, liveInteractive, isDomainEvent: true);

    public void OnActionRejected(bool liveInteractive, string? cardInstanceId = null)
    {
        var targetId = !string.IsNullOrEmpty(cardInstanceId) ? cardInstanceId : _draggingCardId;
        if (liveInteractive && IsReady)
            SuppressManualCardLand(targetId);
        TryEmitImmediate(HapticCue.SoftReject, liveInteractive, isDomainEvent: true);
    }

    public void OnCombatSpeedChanged(bool uiTapAllowed) =>
        TryEmitImmediate(HapticCue.SoftTick, uiTapAllowed, isDomainEvent: true);

    public void OnCombatSimReceived(HapticCombatResult result, bool liveCombatAllowed)
    {
        ClearDragState();
        _combatDeadInFrame = 0;
        _anyDeathInFrame = false;
        _combatOutcomeConsumed = false;
        _pendingBannerCue = null;
        _pendingBannerRemainingMs = 0;
        _pendingCombatOutcome =
            liveCombatAllowed && !result.IsDraw && result.Winner != result.Loser ? result : null;
    }

    public void OnCombatantDied(HapticCombatant deadCombatant, bool liveCombatAllowed)
    {
        CancelScheduledCue(HapticCue.CombatHeavyHit);
        if (!liveCombatAllowed || !IsReady || _combatOutcomeConsumed)
            return;

        _anyDeathInFrame = true;
        if (_pendingCombatOutcome is null)
            return;

        _combatDeadInFrame |= CombatantBit(deadCombatant);
    }

    public void OnCombatEnded()
    {
        CancelScheduledCue(HapticCue.CombatHeavyHit);
        _pendingCombatOutcome = null;
        _combatOutcomeConsumed = false;
        _combatDeadInFrame = 0;
        _anyDeathInFrame = false;
    }

    public void OnAppSuspended()
    {
        ClearDragState();
        ClearScheduled();
        _combatDeadInFrame = 0;
        _anyDeathInFrame = false;
        _pendingBannerCue = null;
        _pendingBannerRemainingMs = 0;
        _lastFlushAtMs = long.MinValue;
        _lastPrewarmAtMs = long.MinValue;
        _lastCardLandAtMs = long.MinValue;
        _cardLandWaveStartMs = long.MinValue;
        _cardLandWaveCount = 0;
        _lastFusionBurstAtMs = long.MinValue;
        _lastHeavySlamAtMs = long.MinValue;
        _lastStashFlashAtMs = long.MinValue;
        _lastCombatHeavyHitAtMs = long.MinValue;
        _lastLevelUpBurstAtMs = long.MinValue;
        _suppressedFusionSkillTemplateId = null;
        _lastBoardSuppressedSkillTemplateId = null;
        _lastBoardSuppressedSkillFrame = -1;
        _suppressedLandUntilByCard.Clear();
        _wasBannerAnimating = false;
        _wasGamePaused = false;
    }

    public void OnContextInterrupted()
    {
        OnAppSuspended();
        _pendingCombatOutcome = null;
        _combatOutcomeConsumed = false;
        _lastInteractionHoldUntilMs = long.MinValue;
        _lastInteractionPriority = 0;
        _quietLightUntilMs = long.MinValue;
        _suppressCardFocusUntilMs = long.MinValue;
    }

    public void FlushFrame(
        bool canEmit,
        bool isBannerAnimating = false,
        bool isGamePaused = false,
        double deltaGameMs = -1.0,
        bool isCombatActive = false,
        int currentFrame = -1
    )
    {
        var now = _nowMs();
        var deltaMs = _lastFlushAtMs == long.MinValue ? 0L : Math.Max(0L, now - _lastFlushAtMs);
        _lastFlushAtMs = now;
        ExpireBoardSuppression(currentFrame);
        var wasGamePaused = _wasGamePaused;
        _wasGamePaused = isGamePaused;

        var bannerJustStarted = isBannerAnimating && !_wasBannerAnimating;
        _wasBannerAnimating = isBannerAnimating;

        var anyDeathInFrame = _anyDeathInFrame;
        var deadMask = _combatDeadInFrame;
        _anyDeathInFrame = false;
        _combatDeadInFrame = 0;

        if (isGamePaused)
        {
            if (deadMask != 0 || anyDeathInFrame)
            {
                _combatOutcomeConsumed = true;
                CancelScheduledCue(HapticCue.CombatHeavyHit);
            }
            return;
        }

        HapticCue? combatCue = null;
        var armedBannerThisFrame = false;
        if (
            deadMask != 0
            && canEmit
            && IsReady
            && !_combatOutcomeConsumed
            && _pendingCombatOutcome is { } result
        )
        {
            _combatOutcomeConsumed = true;
            CancelScheduledCue(HapticCue.CombatHeavyHit);
            var expectedLoserBit = CombatantBit(result.Loser);
            if (deadMask == expectedLoserBit)
            {
                var playerWon = result.Winner == HapticCombatant.Player;
                combatCue = playerWon ? HapticCue.CombatImpactWin : HapticCue.CombatImpactLoss;
                _pendingBannerCue = playerWon ? HapticCue.VictoryBanner : HapticCue.DefeatBanner;
                _pendingBannerRemainingMs = _bannerWindowMs;
                armedBannerThisFrame = true;
                _sink.Prepare(_pendingBannerCue.Value);
            }
        }
        else if (deadMask != 0 || anyDeathInFrame)
        {
            _combatOutcomeConsumed = true;
            CancelScheduledCue(HapticCue.CombatHeavyHit);
        }

        if (_pendingBannerCue is { } bannerCue)
        {
            if (!armedBannerThisFrame && !wasGamePaused)
                _pendingBannerRemainingMs -= deltaMs;

            if (_pendingBannerRemainingMs < 0)
            {
                _pendingBannerCue = null;
                _pendingBannerRemainingMs = 0;
            }
            else if (!armedBannerThisFrame && bannerJustStarted && canEmit && IsReady)
            {
                _pendingBannerCue = null;
                _pendingBannerRemainingMs = 0;
                if (combatCue is null || Priority(bannerCue) > Priority(combatCue.Value))
                    combatCue = bannerCue;
            }
        }

        if (combatCue is { } chosen)
        {
            if (canEmit && IsReady)
            {
                _quietLightUntilMs = now + _postOutcomeQuietMs;
                RecordEmission(now, chosen);
                _sink.Trigger(chosen);
            }
            return;
        }

        var effectiveGameDelta =
            deltaGameMs >= 0.0
                ? (double.IsFinite(deltaGameMs) ? deltaGameMs : 0.0)
                : (wasGamePaused ? 0.0 : (double)deltaMs);
        TickScheduledImpacts(now, effectiveGameDelta, canEmit, isCombatActive, currentFrame);
    }

    private void SuppressManualCardLand(string? cardInstanceId)
    {
        if (string.IsNullOrEmpty(cardInstanceId))
            return;
        var now = _nowMs();
        PruneSuppressedLand(now);
        _suppressedLandUntilByCard[cardInstanceId] = now + DefaultManualDropLandSuppressMs;
    }

    private bool IsCardLandSuppressed(string cardInstanceId, long now)
    {
        if (!_suppressedLandUntilByCard.TryGetValue(cardInstanceId, out var untilMs))
            return false;
        if (now < untilMs)
            return true;
        _suppressedLandUntilByCard.Remove(cardInstanceId);
        return false;
    }

    private void PruneSuppressedLand(long now)
    {
        if (_suppressedLandUntilByCard.Count < 8)
            return;
        List<string>? expired = null;
        foreach (var pair in _suppressedLandUntilByCard)
        {
            if (now >= pair.Value)
                (expired ??= new List<string>()).Add(pair.Key);
        }
        if (expired != null)
        {
            for (var i = 0; i < expired.Count; i++)
                _suppressedLandUntilByCard.Remove(expired[i]);
        }
    }

    private void ClearDragState()
    {
        _draggingCardId = null;
        _activeDrag = null;
    }

    private bool TryEmitImmediate(
        HapticCue cue,
        bool canEmit,
        bool isDomainEvent,
        float intensityScale = 1f,
        float sharpnessBias = 0f
    )
    {
        if (!canEmit || !IsReady)
            return false;

        if (isDomainEvent)
            _domainEventSequence++;

        var now = _nowMs();
        if (_quietLightUntilMs != long.MinValue && now < _quietLightUntilMs)
            return false;

        if (IsBlockedByHold(now, Priority(cue)))
            return false;

        RecordEmission(now, cue);
        _sink.Trigger(cue, intensityScale, sharpnessBias);
        return true;
    }

    private void TryEmitWaveLand(
        long now,
        bool liveNonCombatAllowed,
        int cardSize,
        int cardTier,
        bool isPortrait
    )
    {
        var cooldownMs = isPortrait ? DefaultPortraitAppearCooldownMs : DefaultCardLandCooldownMs;
        if (_lastCardLandAtMs != long.MinValue && now - _lastCardLandAtMs < cooldownMs)
            return;

        if (
            _cardLandWaveStartMs == long.MinValue
            || now - _cardLandWaveStartMs >= DefaultCardLandWaveWindowMs
        )
        {
            _cardLandWaveStartMs = now;
            _cardLandWaveCount = 0;
        }
        if (_cardLandWaveCount >= DefaultCardLandMaxPerWave)
            return;

        var waveFade = _cardLandWaveCount switch
        {
            0 => 1.00f,
            1 => 0.86f,
            _ => 0.72f,
        };
        var (scale, sharpness) = isPortrait
            ? (Math.Clamp(0.82f * waveFade, 0.50f, 1.00f), -0.04f)
            : CardLandModulation(cardSize, cardTier, waveFade);
        if (
            TryEmitImmediate(
                HapticCue.CardLand,
                liveNonCombatAllowed,
                isDomainEvent: false,
                intensityScale: scale,
                sharpnessBias: sharpness
            )
        )
        {
            _lastCardLandAtMs = now;
            _cardLandWaveCount++;
        }
    }

    private void ScheduleImpact(
        HapticCue cue,
        double delayGameMs,
        float intensityScale,
        float sharpnessBias,
        bool requiresCombat,
        bool requiresNonCombat,
        byte dedupeTag = TagNone,
        bool preserveExistingOnDedupe = false,
        Func<bool>? isValid = null,
        int enqueuedFrame = -1
    )
    {
        if (dedupeTag != TagNone && preserveExistingOnDedupe)
        {
            for (var i = 0; i < _scheduledCount; i++)
            {
                if (_scheduled[i].DedupeTag == dedupeTag)
                {
                    if (isValid != null)
                        _scheduled[i].IsValid = isValid;
                    return;
                }
            }
        }

        var prewarmed = false;
        if (delayGameMs <= ScheduledPrewarmLeadMs)
        {
            _sink.Prepare(cue);
            prewarmed = true;
        }

        var entry = new ScheduledImpact
        {
            Cue = cue,
            RemainingGameMs = delayGameMs,
            IntensityScale = intensityScale,
            SharpnessBias = sharpnessBias,
            Prewarmed = prewarmed,
            RequiresCombat = requiresCombat,
            RequiresNonCombat = requiresNonCombat,
            DedupeTag = dedupeTag,
            EnqueuedFrame = enqueuedFrame,
            IsValid = isValid,
        };

        if (dedupeTag != TagNone)
        {
            for (var i = 0; i < _scheduledCount; i++)
            {
                if (_scheduled[i].DedupeTag == dedupeTag)
                {
                    _scheduled[i] = entry;
                    return;
                }
            }
        }

        if (_scheduledCount < MaxScheduledImpacts)
        {
            _scheduled[_scheduledCount++] = entry;
            return;
        }

        var replaceIndex = 0;
        var lowestPriority = Priority(_scheduled[0].Cue);
        for (var i = 1; i < _scheduledCount; i++)
        {
            var prio = Priority(_scheduled[i].Cue);
            if (prio < lowestPriority)
            {
                lowestPriority = prio;
                replaceIndex = i;
            }
        }
        if (Priority(cue) >= lowestPriority)
            _scheduled[replaceIndex] = entry;
    }

    private void ClearScheduled()
    {
        Array.Clear(_scheduled, 0, _scheduledCount);
        _scheduledCount = 0;
    }

    private void CancelScheduledCue(HapticCue cue)
    {
        var write = 0;
        for (var read = 0; read < _scheduledCount; read++)
        {
            if (_scheduled[read].Cue != cue)
                _scheduled[write++] = _scheduled[read];
        }
        if (write < _scheduledCount)
            Array.Clear(_scheduled, write, _scheduledCount - write);
        _scheduledCount = write;
    }

    private void TickScheduledImpacts(
        long now,
        double deltaGameMs,
        bool canEmit,
        bool isCombatActive,
        int currentFrame
    )
    {
        if (_scheduledCount == 0)
            return;

        var hasCandidate = false;
        ScheduledImpact best = default;
        var write = 0;

        for (var read = 0; read < _scheduledCount; read++)
        {
            var item = _scheduled[read];
            if (
                (item.RequiresCombat && !isCombatActive)
                || (item.RequiresNonCombat && isCombatActive)
            )
                continue;

            if (!EvaluateValidity(item.IsValid))
                continue;

            var sameFrameAsEnqueue = currentFrame >= 0 && item.EnqueuedFrame == currentFrame;
            if (!sameFrameAsEnqueue)
                item.RemainingGameMs -= deltaGameMs;
            if (item.RemainingGameMs <= 0.001)
            {
                if (
                    item.RemainingGameMs >= -MaxScheduledOvershootMs
                    && (!hasCandidate || Priority(item.Cue) > Priority(best.Cue))
                )
                {
                    best = item;
                    hasCandidate = true;
                }
                continue;
            }

            if (
                !item.Prewarmed
                && item.RemainingGameMs <= ScheduledPrewarmLeadMs
                && canEmit
                && IsReady
            )
            {
                _sink.Prepare(item.Cue);
                item.Prewarmed = true;
            }
            _scheduled[write++] = item;
        }
        if (write < _scheduledCount)
            Array.Clear(_scheduled, write, _scheduledCount - write);
        _scheduledCount = write;

        if (!hasCandidate || !canEmit || !IsReady)
            return;

        if (best.Cue == HapticCue.CombatHeavyHit)
        {
            if (
                _combatOutcomeConsumed
                || (
                    _lastCombatHeavyHitAtMs != long.MinValue
                    && now - _lastCombatHeavyHitAtMs < DefaultCombatHeavyHitCooldownMs
                )
            )
                return;
        }

        if (best.DedupeTag == TagLevelUpBurst)
        {
            if (
                _lastLevelUpBurstAtMs != long.MinValue
                && now - _lastLevelUpBurstAtMs < DefaultLevelUpCooldownMs
            )
                return;
        }

        if (
            TryEmitImmediate(
                best.Cue,
                canEmit: true,
                isDomainEvent: false,
                intensityScale: best.IntensityScale,
                sharpnessBias: best.SharpnessBias
            )
        )
        {
            if (best.Cue == HapticCue.CombatHeavyHit)
                _lastCombatHeavyHitAtMs = now;
            else if (best.DedupeTag == TagLevelUpBurst)
                _lastLevelUpBurstAtMs = now;
        }
    }

    private static bool EvaluateValidity(Func<bool>? isValid)
    {
        if (isValid == null)
            return true;
        try
        {
            return isValid();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static (float IntensityScale, float SharpnessBias) CardDropModulation(int cardSize) =>
        cardSize switch
        {
            <= 1 => (0.72f, 0.22f),
            2 => (0.84f, 0.10f),
            _ => (1.00f, 0.00f),
        };

    private static (float IntensityScale, float SharpnessBias) HeavyBoardSlamModulation(
        int cardSize
    ) =>
        cardSize switch
        {
            <= 1 => (0.84f, 0.10f),
            2 => (0.92f, 0.04f),
            _ => (1.00f, 0.00f),
        };

    private static (float IntensityScale, float SharpnessBias) SkillSlamModulation(int skillTier) =>
        skillTier switch
        {
            <= 0 => (0.86f, 0.06f),
            1 => (0.90f, 0.03f),
            2 => (0.94f, 0.00f),
            3 => (0.97f, -0.02f),
            _ => (1.00f, -0.04f),
        };

    private static (float IntensityScale, float SharpnessBias) CardLandModulation(
        int cardSize,
        int cardTier,
        float waveFade
    )
    {
        var (baseScale, baseSharp) = cardSize switch
        {
            <= 1 => (0.64f, 0.24f),
            2 => (0.78f, 0.12f),
            _ => (0.90f, 0.02f),
        };
        var (tierBoost, tierSharp) = cardTier switch
        {
            >= 4 => (0.10f, -0.02f),
            3 => (0.06f, -0.02f),
            2 => (0.03f, 0.00f),
            _ => (0f, 0f),
        };
        return (
            Math.Clamp((baseScale + tierBoost) * waveFade, 0.42f, 1.00f),
            Math.Clamp(baseSharp + tierSharp, -0.16f, 0.28f)
        );
    }

    private bool IsBlockedByHold(long now, int priority) =>
        _lastInteractionHoldUntilMs != long.MinValue
        && now < _lastInteractionHoldUntilMs
        && priority <= _lastInteractionPriority;

    private void RecordEmission(long now, HapticCue cue)
    {
        var holdMs = Math.Max(_interactionCooldownMs, HoldWindowMs(cue));
        _lastInteractionHoldUntilMs = now + holdMs;
        _lastInteractionPriority = Priority(cue);
    }

    private static long HoldWindowMs(HapticCue cue) =>
        cue switch
        {
            HapticCue.DefeatBanner => 360,
            HapticCue.VictoryBanner => 300,
            HapticCue.CombatImpactWin or HapticCue.CombatImpactLoss => 300,
            HapticCue.SkillSlam => 210,
            HapticCue.UpgradeSpark => 125,
            HapticCue.Reroll => 115,
            HapticCue.BoardSlam => 105,
            HapticCue.CombatHeavyHit => 100,
            HapticCue.SoftReject => 95,
            HapticCue.CoinClink => 75,
            HapticCue.StorageOpen or HapticCue.StorageClose => 65,
            HapticCue.EventSelect => 55,
            HapticCue.CardDrop => 45,
            _ => DefaultInteractionCooldownMs,
        };

    private static int Priority(HapticCue cue) =>
        cue switch
        {
            HapticCue.VictoryBanner or HapticCue.DefeatBanner => 6,
            HapticCue.CombatImpactWin or HapticCue.CombatImpactLoss => 5,
            HapticCue.CoinClink
            or HapticCue.Reroll
            or HapticCue.UpgradeSpark
            or HapticCue.BoardSlam
            or HapticCue.SkillSlam
            or HapticCue.CombatHeavyHit => 4,
            HapticCue.EventSelect
            or HapticCue.CardDrop
            or HapticCue.StorageOpen
            or HapticCue.StorageClose
            or HapticCue.SoftReject => 3,
            HapticCue.ButtonTap => 2,
            HapticCue.SoftTick or HapticCue.CardLand => 1,
            _ => 0,
        };

    private static byte CombatantBit(HapticCombatant combatant) =>
        combatant == HapticCombatant.Player ? (byte)1 : (byte)2;
}
