#nullable enable
using System.Diagnostics;
using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.Haptics;
using Il2Cpp;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Infra.Messages.CombatSimEvents;
using Il2CppInterop.Runtime;
using Il2CppNetworking;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;
using Il2CppTheBazaar.Inputs;
using UnityEngine;

namespace BazaarPlusPlus.Android.Game.Haptics;

internal sealed class AndroidHapticsObserver : IDisposable
{
    private static readonly long TickFrequency = Stopwatch.Frequency;

    private static AndroidHapticsObserver? _current;

    private readonly IHapticFeedbackSink _sink;
    private readonly Func<bool> _isSavedReplayActive;
    private readonly MobileHapticController _controller;

    private readonly Il2CppSystem.Action<CardController> _cardStartedMoving;
    private readonly Il2CppSystem.Action<CardController> _cardStoppedMoving;
    private readonly Il2CppSystem.Action<ItemController> _itemMoveCancelled;
    private readonly Il2CppSystem.Action<ItemController> _itemDropped;
    private readonly Il2CppSystem.Action<ItemController> _itemDroppedOnPedestal;
    private readonly Il2CppSystem.Action<Card> _itemPurchased;
    private readonly Il2CppSystem.Action<ItemCard> _cardSoldLocal;
    private readonly Il2CppSystem.Action<GameObject> _rerollPressed;
    private readonly Il2CppSystem.Action _skillSelected;
    private readonly Il2CppSystem.Action _encounterSelected;
    private readonly Il2CppSystem.Action<bool> _storageToggled;
    private readonly Il2CppSystem.Action<Card> _actionRejectedCard;
    private readonly Il2CppSystem.Action _actionRejected;
    private readonly Il2CppSystem.Action<CombatSim> _combatSimReceived;
    private readonly Il2CppSystem.Action<CombatSimEventCombatantDied> _combatantDied;
    private readonly Il2CppSystem.Action _combatEnded;
    private readonly Il2CppSystem.Action<EffectTriggeredEvent> _effectTriggered;
    private readonly Il2CppSystem.Action<PlayerHealthChangedEvent> _playerHealthChanged;
    private readonly Il2CppSystem.Action<CombatSimEventSandstormCountdownStarted> _sandstormCountdownStarted;
    private readonly Il2CppSystem.Action<CombatSimEventSandstormStarted> _sandstormStarted;
    private readonly Il2CppSystem.Action _contextInterrupted;
    private readonly Il2CppSystem.Action<TournamentSpectateSessionDto> _spectateStarted;
    private readonly Il2CppSystem.Action<InputScheme> _inputSchemeChanged;

    private bool _disposed;
    private bool _isGamepadScheme;
    private bool _wasAnyCardDragging;
    private bool _wasSocketConnectionLost;
    private bool _wasSyncingRun;

    public AndroidHapticsObserver(
        BppSettings settings,
        IHapticFeedbackSink sink,
        Func<bool> isSavedReplayActive
    )
    {
        ArgumentNullException.ThrowIfNull(settings);
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _isSavedReplayActive =
            isSavedReplayActive ?? throw new ArgumentNullException(nameof(isSavedReplayActive));
        _isGamepadScheme = ReadInitialGamepadScheme();
        _controller = new MobileHapticController(
            () => settings.EnableHapticFeedbackConfig?.Value == true,
            NowMonotonicMs,
            _sink
        );

        _cardStartedMoving = Convert<Il2CppSystem.Action<CardController>>(
            new Action<CardController>(OnCardStartedMoving)
        );
        _cardStoppedMoving = Convert<Il2CppSystem.Action<CardController>>(
            new Action<CardController>(OnCardStoppedMoving)
        );
        _itemMoveCancelled = Convert<Il2CppSystem.Action<ItemController>>(
            new Action<ItemController>(OnItemMoveCancelled)
        );
        _itemDropped = Convert<Il2CppSystem.Action<ItemController>>(
            new Action<ItemController>(OnItemDropped)
        );
        _itemDroppedOnPedestal = Convert<Il2CppSystem.Action<ItemController>>(
            new Action<ItemController>(OnItemDroppedOnPedestal)
        );
        _itemPurchased = Convert<Il2CppSystem.Action<Card>>(new Action<Card>(OnItemPurchased));
        _cardSoldLocal = Convert<Il2CppSystem.Action<ItemCard>>(
            new Action<ItemCard>(OnCardSoldLocal)
        );
        _rerollPressed = Convert<Il2CppSystem.Action<GameObject>>(
            new Action<GameObject>(OnRerollButtonPressed)
        );
        _skillSelected = Convert<Il2CppSystem.Action>(new Action(OnSkillSelected));
        _encounterSelected = Convert<Il2CppSystem.Action>(new Action(OnEncounterSelected));
        _storageToggled = Convert<Il2CppSystem.Action<bool>>(new Action<bool>(OnStorageToggled));
        _actionRejectedCard = Convert<Il2CppSystem.Action<Card>>(
            new Action<Card>(OnActionRejectedCard)
        );
        _actionRejected = Convert<Il2CppSystem.Action>(new Action(OnActionRejected));
        _combatSimReceived = Convert<Il2CppSystem.Action<CombatSim>>(
            new Action<CombatSim>(OnCombatSimReceived)
        );
        _combatantDied = Convert<Il2CppSystem.Action<CombatSimEventCombatantDied>>(
            new Action<CombatSimEventCombatantDied>(OnCombatantDied)
        );
        _combatEnded = Convert<Il2CppSystem.Action>(new Action(OnCombatEnded));
        _effectTriggered = Convert<Il2CppSystem.Action<EffectTriggeredEvent>>(
            new Action<EffectTriggeredEvent>(OnEffectTriggered)
        );
        _playerHealthChanged = Convert<Il2CppSystem.Action<PlayerHealthChangedEvent>>(
            new Action<PlayerHealthChangedEvent>(OnPlayerHealthChanged)
        );
        _sandstormCountdownStarted =
            Convert<Il2CppSystem.Action<CombatSimEventSandstormCountdownStarted>>(
                new Action<CombatSimEventSandstormCountdownStarted>(OnSandstormCountdownStarted)
            );
        _sandstormStarted = Convert<Il2CppSystem.Action<CombatSimEventSandstormStarted>>(
            new Action<CombatSimEventSandstormStarted>(OnSandstormStarted)
        );
        _contextInterrupted = Convert<Il2CppSystem.Action>(new Action(OnContextInterrupted));
        _spectateStarted = Convert<Il2CppSystem.Action<TournamentSpectateSessionDto>>(
            new Action<TournamentSpectateSessionDto>(_ => OnContextInterrupted())
        );
        _inputSchemeChanged = Convert<Il2CppSystem.Action<InputScheme>>(
            new Action<InputScheme>(OnInputSchemeChanged)
        );

        try
        {
            Events.CardStartedMoving.AddListener(_cardStartedMoving, null);
            Events.CardStoppedMoving.AddListener(_cardStoppedMoving, null);
            Events.ItemMoveCancelled.AddListener(_itemMoveCancelled, null);
            Events.ItemDropped.AddListener(_itemDropped, null);
            Events.ItemDroppedOnPedestal.AddListener(_itemDroppedOnPedestal, null);
            AppState.add_ItemPurchased(_itemPurchased);
            Events.CardSoldLocal.AddListener(_cardSoldLocal, null);
            Events.RerollButtonPressed.AddListener(_rerollPressed, null);
            AppState.add_SkillSelected(_skillSelected);
            AppState.add_EncounterEntered(_encounterSelected);
            AppState.add_EncounterStepSelected(_encounterSelected);
            Events.StorageToggled.AddListener(_storageToggled, null);
            Events.CantAffordCard.AddListener(_actionRejectedCard, null);
            Events.NotEnoughSpace.AddListener(_actionRejectedCard, null);
            Events.UnsellableItemSaleAttempt.AddListener(_actionRejectedCard, null);
            Events.PedestalRequirementNotMet.AddListener(_actionRejected, null);
            Events.CombatSimReceived.AddListener(_combatSimReceived, null);
            Events.CombatantDied.AddListener(_combatantDied, null);
            Events.CombatEnded.AddListener(_combatEnded, null);
            Events.EffectTriggered.AddListener(_effectTriggered, null);
            Events.PlayerHealthChanged.AddListener(_playerHealthChanged, null);
            Events.SandstormCountdownStarted.AddListener(_sandstormCountdownStarted, null);
            Events.SandstormStarted.AddListener(_sandstormStarted, null);
            Events.ReplayStarted.AddListener(_contextInterrupted, null);
            Events.RecapStarted.AddListener(_contextInterrupted, null);
            Events.RunEnded.AddListener(_contextInterrupted, null);
            Events.RunInterrupted.AddListener(_contextInterrupted, null);
            Events.TournamentSpectateStarted.AddListener(_spectateStarted, null);
            Events.InputSchemeChanged.AddListener(_inputSchemeChanged, null);
            _current = this;
        }
        catch (Exception)
        {
            UnsubscribeCore();
            throw;
        }
    }

    public bool IsAvailable => _sink.IsAvailable;

    internal static long CurrentDomainSequence() =>
        _current is { _disposed: false } current ? current._controller.DomainEventSequence : 0;

    internal static void NotifyUiButtonClicked()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            current._controller.OnUiButtonClicked(current.IsUiTapAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyCardFocused()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            current._controller.OnCardFocused(current.IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyQuickConfirmArmed()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            current._controller.OnQuickConfirmArmed(current.IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyQuickConfirmEnded()
    {
        var current = _current;
        if (current == null || current._disposed)
            return;
        try
        {
            current._controller.OnQuickConfirmEnded();
        }
        catch (Exception) { }
    }

    internal static void NotifyCardLanded(
        int cardSize = 2,
        int cardTier = 0,
        string? cardInstanceId = null
    )
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnCardLanded(
                current.IsLiveNonCombatAllowed(),
                cardSize,
                cardTier,
                cardInstanceId
            );
        }
        catch (Exception) { }
    }

    internal static void NotifyCardDealt(
        int cardSize = 2,
        int cardTier = 0,
        string? cardInstanceId = null
    )
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene || IsGamePaused())
                return;
            current._controller.OnCardDealt(
                current.IsLiveNonCombatAllowed(),
                cardSize,
                cardTier,
                cardInstanceId
            );
        }
        catch (Exception) { }
    }

    internal static void NotifySkillRevealCard(
        int index,
        int cardTier = 0,
        string? cardInstanceId = null
    )
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnSkillRevealCard(
                index,
                cardTier,
                current.IsLiveNonCombatAllowed(),
                cardInstanceId,
                Time.frameCount
            );
        }
        catch (Exception) { }
    }

    internal static void NotifyRewardAppeared()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene || IsGamePaused())
                return;
            current._controller.OnRewardAppeared(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyPortraitAppeared()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnPortraitAppeared(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyEncounterClickSlam(long slamDelayMs, Func<bool>? isValid = null)
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnEncounterClickPresentationStarted(
                current.IsLiveGameplayAllowed(),
                slamDelayMs,
                isValid,
                Time.frameCount
            );
        }
        catch (Exception) { }
    }

    internal static void NotifySkillPurchaseFly(
        int skillTier,
        Func<bool>? isValid = null,
        bool isFusion = false,
        string? skillTemplateId = null
    )
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnSkillPurchaseFlyStarted(
                skillTier,
                current.IsLiveNonCombatAllowed(),
                isValid: isValid,
                isFusion: isFusion,
                skillTemplateId: skillTemplateId,
                currentFrame: Time.frameCount
            );
        }
        catch (Exception) { }
    }

    internal static void NotifySkillUpgraded(
        string? skillTemplateId = null,
        bool suppressedByBoardAnim = false
    )
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnSkillUpgraded(
                current.IsLiveNonCombatAllowed(),
                skillTemplateId,
                suppressedByBoardAnim,
                Time.frameCount
            );
        }
        catch (Exception) { }
    }

    internal static void NotifyCardCarpetPurchaseFly(int cardSize, Func<bool>? isValid = null)
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnCardPurchaseCarpetFlyStarted(
                cardSize,
                current.IsLiveNonCombatAllowed(),
                isValid: isValid,
                currentFrame: Time.frameCount
            );
        }
        catch (Exception) { }
    }

    internal static void NotifyCardStashPurchaseFly(Func<bool>? isValid = null)
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnCardPurchaseStashFlyStarted(
                current.IsLiveNonCombatAllowed(),
                isValid: isValid,
                currentFrame: Time.frameCount
            );
        }
        catch (Exception) { }
    }

    internal static void NotifyCardStashFlash()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnCardStashFlash(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyFusionBurst()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnFusionBurst(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyHeavyBoardSlam(int cardSize)
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnHeavyBoardSlam(cardSize, current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyCardUpgraded()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnCardUpgraded(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyCardEnchanted()
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnCardEnchanted(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyCombatHitStun(float travelTimeSec, float pctHpLost, bool isLethal)
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnCombatHitStunStarted(
                travelTimeSec,
                pctHpLost,
                current.IsLiveCombatAllowed(),
                isLethal,
                Time.frameCount
            );
        }
        catch (Exception) { }
    }

    internal static void NotifyLevelUpStarted(Func<bool>? isValid = null)
    {
        var current = _current;
        if (current == null || current._disposed || !current._controller.IsEnabled)
            return;
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            current._controller.OnLevelUpStarted(
                current.IsLiveNonCombatAllowed(),
                isValid: isValid,
                currentFrame: Time.frameCount
            );
        }
        catch (Exception) { }
    }

    public void OnSettingsToggled(bool enabled) => _controller.OnSettingsToggled(enabled);

    public void OnAppSuspended()
    {
        _wasAnyCardDragging = false;
        _controller.OnAppSuspended();
    }

    public void OnContextInterrupted()
    {
        _wasAnyCardDragging = false;
        _wasSocketConnectionLost = false;
        _wasSyncingRun = false;
        _controller.OnContextInterrupted();
    }

    public void FlushFrame()
    {
        if (_disposed)
            return;
        if (!_controller.IsEnabled)
        {
            _wasAnyCardDragging = false;
            return;
        }
        try
        {
            var hasFrameWork = _controller.HasPendingFrameWork;
            var needsEdgeChecks =
                _controller.HasCancellableWork
                || _wasAnyCardDragging
                || _wasSocketConnectionLost
                || _wasSyncingRun;
            if (!hasFrameWork && !needsEdgeChecks)
            {
                _controller.TickIdleFrame();
                return;
            }

            var board = BoardManager.Instance;
            var boardAlive = board is { WasCollected: false } && board != null;
            var socketLost = boardAlive && board!.SocketConnectionLost;
            if (socketLost && !_wasSocketConnectionLost)
            {
                _wasAnyCardDragging = false;
                _controller.OnDragEnded();
                _controller.OnAnimationQueueCancelled();
            }
            _wasSocketConnectionLost = socketLost;

            var syncingRun = AppState.IsSyncingRun;
            if (syncingRun && !_wasSyncingRun)
                _controller.OnAnimationQueueCancelled();
            _wasSyncingRun = syncingRun;

            var dragging = CardController.IsAnyCardDragging;
            if (_wasAnyCardDragging && !dragging)
                _controller.OnDragEnded();
            _wasAnyCardDragging = dragging;

            if (AndroidNativeHud.IsChangingScene)
            {
                if (_controller.HasCancellableWork)
                    _controller.OnAnimationQueueCancelled();
                if (!_controller.HasPendingFrameWork)
                {
                    _controller.TickIdleFrame(Time.frameCount);
                    return;
                }
            }

            if (!_controller.HasPendingFrameWork)
            {
                _controller.TickIdleFrame(Time.frameCount);
                return;
            }

            var deltaGameMs = Math.Clamp((double)Time.deltaTime * 1000.0, 0.0, 500.0);
            var state = AppState.CurrentState;
            var stateAlive = state is { WasCollected: false } && state != null;
            var isCombatActive = stateAlive && state!.TryCast<CombatState>() != null;
            var canEmit =
                !AndroidNativeHud.IsChangingScene
                && IsLiveGameplayAllowed(
                    boardAlive ? board : null,
                    socketLost,
                    syncingRun,
                    stateAlive ? state : null
                );
            var isBannerAnimating =
                _controller.HasPendingBannerWork && IsEndBattleBannerAnimating();
            _controller.FlushFrame(
                canEmit,
                isBannerAnimating,
                IsGamePaused(),
                deltaGameMs,
                isCombatActive,
                Time.frameCount
            );
        }
        catch (Exception)
        {
            _controller.OnAppSuspended();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (ReferenceEquals(_current, this))
            _current = null;
        UnsubscribeCore();
        _wasAnyCardDragging = false;
        _wasSocketConnectionLost = false;
        _controller.OnContextInterrupted();
    }

    private void UnsubscribeCore()
    {
        Safe(() => Events.InputSchemeChanged.RemoveListener(_inputSchemeChanged));
        Safe(() => Events.TournamentSpectateStarted.RemoveListener(_spectateStarted));
        Safe(() => Events.RunInterrupted.RemoveListener(_contextInterrupted));
        Safe(() => Events.RunEnded.RemoveListener(_contextInterrupted));
        Safe(() => Events.RecapStarted.RemoveListener(_contextInterrupted));
        Safe(() => Events.ReplayStarted.RemoveListener(_contextInterrupted));
        Safe(() => Events.SandstormStarted.RemoveListener(_sandstormStarted));
        Safe(() => Events.SandstormCountdownStarted.RemoveListener(_sandstormCountdownStarted));
        Safe(() => Events.PlayerHealthChanged.RemoveListener(_playerHealthChanged));
        Safe(() => Events.EffectTriggered.RemoveListener(_effectTriggered));
        Safe(() => Events.CombatEnded.RemoveListener(_combatEnded));
        Safe(() => Events.CombatantDied.RemoveListener(_combatantDied));
        Safe(() => Events.CombatSimReceived.RemoveListener(_combatSimReceived));
        Safe(() => Events.PedestalRequirementNotMet.RemoveListener(_actionRejected));
        Safe(() => Events.UnsellableItemSaleAttempt.RemoveListener(_actionRejectedCard));
        Safe(() => Events.NotEnoughSpace.RemoveListener(_actionRejectedCard));
        Safe(() => Events.CantAffordCard.RemoveListener(_actionRejectedCard));
        Safe(() => Events.StorageToggled.RemoveListener(_storageToggled));
        Safe(() => AppState.remove_EncounterStepSelected(_encounterSelected));
        Safe(() => AppState.remove_EncounterEntered(_encounterSelected));
        Safe(() => AppState.remove_SkillSelected(_skillSelected));
        Safe(() => Events.RerollButtonPressed.RemoveListener(_rerollPressed));
        Safe(() => Events.CardSoldLocal.RemoveListener(_cardSoldLocal));
        Safe(() => AppState.remove_ItemPurchased(_itemPurchased));
        Safe(() => Events.ItemDroppedOnPedestal.RemoveListener(_itemDroppedOnPedestal));
        Safe(() => Events.ItemDropped.RemoveListener(_itemDropped));
        Safe(() => Events.ItemMoveCancelled.RemoveListener(_itemMoveCancelled));
        Safe(() => Events.CardStoppedMoving.RemoveListener(_cardStoppedMoving));
        Safe(() => Events.CardStartedMoving.RemoveListener(_cardStartedMoving));
    }

    private void OnInputSchemeChanged(InputScheme scheme) =>
        _isGamepadScheme = scheme is InputScheme.Gamepad or InputScheme.SteamDeck;

    private void OnCardStartedMoving(CardController? cardController)
    {
        try
        {
            var card =
                cardController is { WasCollected: false } && cardController != null
                    ? cardController.CardData
                    : null;
            var cardId = card is { WasCollected: false } ? card.InstanceId?.Value : null;
            _controller.OnCardDragStarted(TryReadSlot(card), IsLiveGameplayAllowed(), cardId);
        }
        catch (Exception) { }
    }

    private void OnCardStoppedMoving(CardController? _)
    {
        try
        {
            if (!CardController.IsAnyCardDragging)
                _controller.OnDragHoverEnded();
        }
        catch (Exception) { }
    }

    private void OnItemMoveCancelled(ItemController? _)
    {
        try
        {
            _controller.OnDragEnded();
        }
        catch (Exception) { }
    }

    private void OnItemDropped(ItemController? itemController)
    {
        try
        {
            var card =
                itemController is { WasCollected: false } && itemController != null
                    ? itemController.CardData
                    : null;
            _controller.OnItemDropped(TryReadSlot(card), IsLiveGameplayAllowed());
        }
        catch (Exception)
        {
            _controller.OnDragEnded();
        }
    }

    private void OnItemDroppedOnPedestal(ItemController? itemController)
    {
        try
        {
            var card =
                itemController is { WasCollected: false } && itemController != null
                    ? itemController.CardData
                    : null;
            var id = card is { WasCollected: false } ? card.InstanceId?.Value : null;
            _controller.OnItemDroppedOnPedestal(id, IsLiveGameplayAllowed());
        }
        catch (Exception)
        {
            _controller.OnDragEnded();
        }
    }

    private void OnItemPurchased(Card? card)
    {
        try
        {
            var cardId = card is { WasCollected: false } ? card.InstanceId?.Value : null;
            _controller.OnItemPurchased(IsLiveGameplayAllowed(), cardId);
        }
        catch (Exception)
        {
            _controller.OnDragEnded();
        }
    }

    private void OnCardSoldLocal(ItemCard? card)
    {
        try
        {
            var cardId = card is { WasCollected: false } ? card.InstanceId?.Value : null;
            _controller.OnCardSold(IsLiveGameplayAllowed(), cardId);
        }
        catch (Exception)
        {
            _controller.OnDragEnded();
        }
    }

    private void OnRerollButtonPressed(GameObject? _)
    {
        try
        {
            _controller.OnRerollPressed(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnSkillSelected()
    {
        try
        {
            _controller.OnSkillSelected(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnEncounterSelected()
    {
        try
        {
            _controller.OnEncounterSelected(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnStorageToggled(bool isOpen)
    {
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            _controller.OnStorageToggled(isOpen, IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnActionRejectedCard(Card? card)
    {
        try
        {
            var cardId = card is { WasCollected: false } ? card.InstanceId?.Value : null;
            _controller.OnActionRejected(IsLiveGameplayAllowed(), cardId);
        }
        catch (Exception) { }
    }

    private void OnActionRejected()
    {
        try
        {
            _controller.OnActionRejected(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnCombatSimReceived(CombatSim? sim)
    {
        try
        {
            if (sim is not { WasCollected: false })
            {
                _controller.OnCombatEnded();
                return;
            }
            _controller.OnCombatSimReceived(
                new HapticCombatResult(ToCombatant(sim.Winner), ToCombatant(sim.Loser), sim.IsDraw),
                IsLiveCombatAllowed()
            );
        }
        catch (Exception) { }
    }

    private void OnCombatantDied(CombatSimEventCombatantDied? died)
    {
        try
        {
            if (died is not { WasCollected: false })
                return;
            _controller.OnCombatantDied(ToCombatant(died.CombatantId), IsLiveCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnCombatEnded()
    {
        try
        {
            _controller.OnCombatEnded();
        }
        catch (Exception) { }
    }

    private void OnEffectTriggered(EffectTriggeredEvent? evt)
    {
        if (_disposed || !_controller.IsEnabled || AndroidNativeHud.IsChangingScene)
            return;
        try
        {
            if (evt is not { WasCollected: false })
                return;
            var data = evt.Data;
            if (data is not { WasCollected: false })
                return;
            var sourceCard = data.SourceCard;
            if (sourceCard is not { WasCollected: false })
                return;
            if (sourceCard.TryCast<ItemCard>() == null)
                return;
            var owner = sourceCard.Owner;
            var player = Data.Run?.Player;
            var isPlayerOwned =
                owner is { WasCollected: false }
                && player is { WasCollected: false }
                && owner.Pointer == player.Pointer;
            _controller.OnCombatItemTriggered(
                isPlayerOwned,
                (int)sourceCard.Size,
                CombatSimHandler.SpeedMultiplier > 1.5f,
                IsLiveCombatAllowed()
            );
        }
        catch (Exception) { }
    }

    private void OnPlayerHealthChanged(PlayerHealthChangedEvent? evt)
    {
        if (_disposed || !_controller.IsEnabled || AndroidNativeHud.IsChangingScene)
            return;
        try
        {
            if (evt is not { WasCollected: false })
                return;
            var update = evt.Update;
            if (update is not { WasCollected: false } || update.Amount == 0)
                return;
            if (update.IsCrit && update.DamageType == EDamageType.Damage)
                _controller.OnCombatCriticalHit(
                    evt.CombatantId == ECombatantId.Opponent,
                    IsLiveCombatAllowed()
                );
            else if (update.DamageType == EDamageType.Sandstorm)
                _controller.OnSandstormTick(IsLiveCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnSandstormCountdownStarted(CombatSimEventSandstormCountdownStarted? _)
    {
        if (_disposed || !_controller.IsEnabled || AndroidNativeHud.IsChangingScene)
            return;
        try
        {
            _controller.OnSandstormCountdownStarted(IsLiveCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnSandstormStarted(CombatSimEventSandstormStarted? _)
    {
        if (_disposed || !_controller.IsEnabled || AndroidNativeHud.IsChangingScene)
            return;
        try
        {
            _controller.OnSandstormStarted(IsLiveCombatAllowed());
        }
        catch (Exception) { }
    }

    private bool IsUiTapAllowed() => Application.isFocused && !_isGamepadScheme;

    private bool IsLiveGameplayAllowed()
    {
        if (!IsUiTapAllowed())
            return false;
        if (FullRunReplayGuard.IsActive || AndroidReplayGuard.IsActive || _isSavedReplayActive())
            return false;
        if (AppState.IsSyncingRun)
            return false;
        var state = AppState.CurrentState;
        if (state is { WasCollected: false } && state.TryCast<ReplayState>() != null)
            return false;
        if (AndroidGameStateProbe.IsSpectating(state))
            return false;
        if (BoardManager.IsObservedBoardSyncActive())
            return false;
        var board = BoardManager.Instance;
        if (
            board is { WasCollected: false }
            && board != null
            && (board.IsRecapViewOpen || board.SocketConnectionLost)
        )
            return false;
        return true;
    }

    private bool IsLiveGameplayAllowed(
        BoardManager? board,
        bool socketLost,
        bool syncingRun,
        AppState? state
    )
    {
        if (!IsUiTapAllowed())
            return false;
        if (FullRunReplayGuard.IsActive || AndroidReplayGuard.IsActive || _isSavedReplayActive())
            return false;
        if (syncingRun || socketLost)
            return false;
        if (state != null && state.TryCast<ReplayState>() != null)
            return false;
        if (AndroidGameStateProbe.IsSpectating(state))
            return false;
        if (BoardManager.IsObservedBoardSyncActive())
            return false;
        if (board != null && board.IsRecapViewOpen)
            return false;
        return true;
    }

    private bool IsLiveNonCombatAllowed()
    {
        if (!IsLiveGameplayAllowed())
            return false;
        var state = AppState.CurrentState;
        return state is not { WasCollected: false } || state.TryCast<CombatState>() == null;
    }

    private bool IsLiveCombatAllowed()
    {
        if (!IsLiveGameplayAllowed())
            return false;
        var state = AppState.CurrentState;
        return state is { WasCollected: false } && state.TryCast<CombatState>() != null;
    }

    private static bool IsEndBattleBannerAnimating()
    {
        try
        {
            var dialog = Singleton<EndBattleDialog>.Instance;
            return dialog is { WasCollected: false } && dialog != null && dialog.IsBannerAnimating;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsGamePaused()
    {
        try
        {
            var manager = Singleton<GameServiceManager>.Instance;
            return manager is { WasCollected: false } && manager != null && manager.GamePaused;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ReadInitialGamepadScheme()
    {
        try
        {
            var input = Services.TryGet<InputManager>(out _);
            var scheme = input is { WasCollected: false } && input != null ? input.Scheme : null;
            return scheme is { WasCollected: false } && scheme.IsGamepad;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static HapticCardSlot? TryReadSlot(Card? card)
    {
        if (card is not { WasCollected: false })
            return null;
        var id = card.InstanceId?.Value;
        if (string.IsNullOrEmpty(id))
            return null;
        var section = AndroidGameIds.Unboxed(() => card.Section);
        var socket = AndroidGameIds.Unboxed(() => card.LeftSocketId);
        if (section is not { } s || socket is not { } left)
            return null;
        var owner = card.Owner;
        var player = Data.Run?.Player;
        var isPlayerOwned =
            owner is { WasCollected: false }
            && player is { WasCollected: false }
            && owner.Pointer == player.Pointer;
        return new HapticCardSlot(id, isPlayerOwned, (int)s, (int)left, (int)card.Size);
    }

    private static HapticCombatant ToCombatant(ECombatantId id) =>
        id == ECombatantId.Player ? HapticCombatant.Player : HapticCombatant.Opponent;

    private static T Convert<T>(Delegate handler)
        where T : Il2CppSystem.Delegate =>
        DelegateSupport.ConvertDelegate<T>(handler)
        ?? throw new InvalidOperationException(
            $"Could not bind {typeof(T).Name} haptics listener."
        );

    private static long NowMonotonicMs() => Stopwatch.GetTimestamp() * 1000L / TickFrequency;

    private static void Safe(Action action)
    {
        try
        {
            action();
        }
        catch (Exception) { }
    }
}
