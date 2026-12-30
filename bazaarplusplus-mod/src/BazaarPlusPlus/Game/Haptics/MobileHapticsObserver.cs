#nullable enable
using System.Diagnostics;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.Inputs;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace BazaarPlusPlus.Game.Haptics;

internal sealed class MobileHapticsObserver : MonoBehaviour
{
    private static readonly long TickFrequency = Stopwatch.Frequency;

    private static MobileHapticsObserver? _current;

    private IHapticFeedbackSink? _sink;
    private MobileHapticController? _controller;
    private bool _subscribed;
    private bool _isGamepadScheme;
    private bool _wasAnyCardDragging;
    private bool _wasSocketConnectionLost;
    private bool _wasSyncingRun;
    private Scene _lastScene;
    private bool _hasLastScene;

    public bool IsAvailable => _controller != null && _sink?.IsAvailable == true;

    internal static long CurrentDomainSequence() => _current?._controller?.DomainEventSequence ?? 0;

    internal static void NotifyUiButtonClicked()
    {
        var current = _current;
        if (current == null || current._controller == null || !current._controller.IsEnabled)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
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
        if (current == null || current._controller == null)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene || IsGamePaused())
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene || IsGamePaused())
                return;
            current._controller.OnRewardAppeared(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyPortraitAppeared()
    {
        var current = _current;
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            current._controller.OnPortraitAppeared(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyEncounterClickSlam(long slamDelayMs, Func<bool>? isValid = null)
    {
        var current = _current;
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            current._controller.OnCardStashFlash(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyFusionBurst()
    {
        var current = _current;
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            current._controller.OnFusionBurst(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyHeavyBoardSlam(int cardSize)
    {
        var current = _current;
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            current._controller.OnHeavyBoardSlam(cardSize, current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyCardUpgraded()
    {
        var current = _current;
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            current._controller.OnCardUpgraded(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyCardEnchanted()
    {
        var current = _current;
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            current._controller.OnCardEnchanted(current.IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    internal static void NotifyCombatHitStun(float travelTimeSec, float pctHpLost, bool isLethal)
    {
        var current = _current;
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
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
        if (current == null || current._controller == null || !current._controller.IsEnabled)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            current._controller.OnLevelUpStarted(
                current.IsLiveNonCombatAllowed(),
                isValid: isValid,
                currentFrame: Time.frameCount
            );
        }
        catch (Exception) { }
    }

    public void Initialize(BppSettings settings, IHapticFeedbackSink sink)
    {
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        if (sink == null)
            throw new ArgumentNullException(nameof(sink));

        Unsubscribe();
        _sink = sink;
        _isGamepadScheme = ReadInitialGamepadScheme();
        var controller = new MobileHapticController(
            () => settings.EnableHapticFeedbackConfig?.Value == true,
            NowMonotonicMs,
            sink
        );
        try
        {
            _controller = controller;
            Subscribe();
            _current = this;
        }
        catch (Exception exception)
        {
            _controller = null;
            if (ReferenceEquals(_current, this))
                _current = null;
            BppLog.WarnEvent(
                new BppLogEvent(BppLogFeatureScope.Touch, "touch.haptics.init_failed"),
                ("error", exception.GetType().Name)
            );
        }
    }

    public void OnSettingsToggled(bool enabled) => _controller?.OnSettingsToggled(enabled);

    public void OnAppSuspended()
    {
        _wasAnyCardDragging = false;
        _controller?.OnAppSuspended();
    }

    private void Update()
    {
        if (_controller == null || !_controller.IsEnabled)
            return;
        try
        {
            if (WasPointerPressedThisFrame())
                _controller.OnPointerPressed(IsUiTapAllowed());
        }
        catch (Exception) { }
    }

    private void LateUpdate()
    {
        if (_controller == null)
            return;
        try
        {
            var scene = SceneManager.GetActiveScene();
            if (_hasLastScene && scene != _lastScene)
            {
                _wasAnyCardDragging = false;
                _wasSocketConnectionLost = false;
                _wasSyncingRun = false;
                _controller.OnContextInterrupted();
            }
            _lastScene = scene;
            _hasLastScene = true;

            if (!_controller.IsEnabled)
            {
                _wasAnyCardDragging = false;
                return;
            }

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

            var board = Singleton<BoardManager>.Instance;
            var socketLost = board != null && board.SocketConnectionLost;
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

            var changingScene = GameInterop.Touch.TouchNativeHud.IsChangingScene;
            if (changingScene && _controller.HasCancellableWork)
                _controller.OnAnimationQueueCancelled();

            if (!_controller.HasPendingFrameWork)
            {
                _controller.TickIdleFrame(Time.frameCount);
                return;
            }

            var deltaGameMs = Math.Clamp((double)Time.deltaTime * 1000.0, 0.0, 500.0);
            _controller.FlushFrame(
                !changingScene && IsLiveGameplayAllowed(),
                _controller.HasPendingBannerWork && IsEndBattleBannerAnimating(),
                IsGamePaused(),
                deltaGameMs,
                AppState.CurrentState is CombatState,
                Time.frameCount
            );
        }
        catch (Exception)
        {
            _controller.OnAppSuspended();
        }
    }

    private void OnDestroy()
    {
        if (ReferenceEquals(_current, this))
            _current = null;
        Unsubscribe();
        _wasAnyCardDragging = false;
        _wasSocketConnectionLost = false;
        _controller?.OnContextInterrupted();
        _controller = null;
    }

    private void Subscribe()
    {
        if (_subscribed)
            return;

        try
        {
            Events.CardStartedMoving.AddListener(OnCardStartedMoving, this);
            Events.CardStoppedMoving.AddListener(OnCardStoppedMoving, this);
            Events.ItemMoveCancelled.AddListener(OnItemMoveCancelled, this);
            Events.ItemDropped.AddListener(OnItemDropped, this);
            Events.ItemDroppedOnPedestal.AddListener(OnItemDroppedOnPedestal, this);
            AppState.ItemPurchased += OnItemPurchased;
            Events.CardSoldLocal.AddListener(OnCardSoldLocal, this);
            Events.RerollButtonPressed.AddListener(OnRerollButtonPressed, this);
            AppState.SkillSelected += OnSkillSelected;
            AppState.EncounterEntered += OnEncounterSelected;
            AppState.EncounterStepSelected += OnEncounterSelected;
            Events.StorageToggled.AddListener(OnStorageToggled, this);
            Events.CantAffordCard.AddListener(OnActionRejectedCard, this);
            Events.NotEnoughSpace.AddListener(OnActionRejectedCard, this);
            Events.UnsellableItemSaleAttempt.AddListener(OnActionRejectedCard, this);
            Events.PedestalRequirementNotMet.AddListener(OnActionRejected, this);
            Events.CombatSimReceived.AddListener(OnCombatSimReceived, this);
            Events.CombatantDied.AddListener(OnCombatantDied, this);
            Events.CombatEnded.AddListener(OnCombatEnded, this);
            Events.EffectTriggered.AddListener(OnEffectTriggered, this);
            Events.PlayerHealthChanged.AddListener(OnPlayerHealthChanged, this);
            Events.SandstormCountdownStarted.AddListener(OnSandstormCountdownStarted, this);
            Events.SandstormStarted.AddListener(OnSandstormStarted, this);
            Events.ReplayStarted.AddListener(OnContextInterruptedEvent, this);
            Events.RecapStarted.AddListener(OnContextInterruptedEvent, this);
            Events.RunEnded.AddListener(OnContextInterruptedEvent, this);
            Events.RunInterrupted.AddListener(OnContextInterruptedEvent, this);
            Events.TournamentSpectateStarted.AddListener(OnTournamentSpectateStarted, this);
            Events.InputSchemeChanged.AddListener(OnInputSchemeChanged, this);
            _lastScene = SceneManager.GetActiveScene();
            _hasLastScene = true;
            _subscribed = true;
        }
        catch (Exception)
        {
            UnsubscribeCore();
            throw;
        }
    }

    private void Unsubscribe()
    {
        if (!_subscribed)
            return;
        _subscribed = false;
        UnsubscribeCore();
    }

    private void UnsubscribeCore()
    {
        SafeUnsubscribe(() => Events.InputSchemeChanged.RemoveListener(OnInputSchemeChanged));
        SafeUnsubscribe(() =>
            Events.TournamentSpectateStarted.RemoveListener(OnTournamentSpectateStarted)
        );
        SafeUnsubscribe(() => Events.RunInterrupted.RemoveListener(OnContextInterruptedEvent));
        SafeUnsubscribe(() => Events.RunEnded.RemoveListener(OnContextInterruptedEvent));
        SafeUnsubscribe(() => Events.RecapStarted.RemoveListener(OnContextInterruptedEvent));
        SafeUnsubscribe(() => Events.ReplayStarted.RemoveListener(OnContextInterruptedEvent));
        SafeUnsubscribe(() => Events.SandstormStarted.RemoveListener(OnSandstormStarted));
        SafeUnsubscribe(() =>
            Events.SandstormCountdownStarted.RemoveListener(OnSandstormCountdownStarted)
        );
        SafeUnsubscribe(() => Events.PlayerHealthChanged.RemoveListener(OnPlayerHealthChanged));
        SafeUnsubscribe(() => Events.EffectTriggered.RemoveListener(OnEffectTriggered));
        SafeUnsubscribe(() => Events.CombatEnded.RemoveListener(OnCombatEnded));
        SafeUnsubscribe(() => Events.CombatantDied.RemoveListener(OnCombatantDied));
        SafeUnsubscribe(() => Events.CombatSimReceived.RemoveListener(OnCombatSimReceived));
        SafeUnsubscribe(() => Events.PedestalRequirementNotMet.RemoveListener(OnActionRejected));
        SafeUnsubscribe(() =>
            Events.UnsellableItemSaleAttempt.RemoveListener(OnActionRejectedCard)
        );
        SafeUnsubscribe(() => Events.NotEnoughSpace.RemoveListener(OnActionRejectedCard));
        SafeUnsubscribe(() => Events.CantAffordCard.RemoveListener(OnActionRejectedCard));
        SafeUnsubscribe(() => Events.StorageToggled.RemoveListener(OnStorageToggled));
        SafeUnsubscribe(() => AppState.EncounterStepSelected -= OnEncounterSelected);
        SafeUnsubscribe(() => AppState.EncounterEntered -= OnEncounterSelected);
        SafeUnsubscribe(() => AppState.SkillSelected -= OnSkillSelected);
        SafeUnsubscribe(() => Events.RerollButtonPressed.RemoveListener(OnRerollButtonPressed));
        SafeUnsubscribe(() => Events.CardSoldLocal.RemoveListener(OnCardSoldLocal));
        SafeUnsubscribe(() => AppState.ItemPurchased -= OnItemPurchased);
        SafeUnsubscribe(() => Events.ItemDroppedOnPedestal.RemoveListener(OnItemDroppedOnPedestal));
        SafeUnsubscribe(() => Events.ItemDropped.RemoveListener(OnItemDropped));
        SafeUnsubscribe(() => Events.ItemMoveCancelled.RemoveListener(OnItemMoveCancelled));
        SafeUnsubscribe(() => Events.CardStoppedMoving.RemoveListener(OnCardStoppedMoving));
        SafeUnsubscribe(() => Events.CardStartedMoving.RemoveListener(OnCardStartedMoving));
    }

    private void OnContextInterruptedEvent()
    {
        _wasAnyCardDragging = false;
        _controller?.OnContextInterrupted();
    }

    private void OnTournamentSpectateStarted(object? _)
    {
        _wasAnyCardDragging = false;
        _controller?.OnContextInterrupted();
    }

    private void OnInputSchemeChanged(InputScheme scheme) =>
        _isGamepadScheme = scheme is InputScheme.Gamepad or InputScheme.SteamDeck;

    private void OnCardStartedMoving(CardController? cardController)
    {
        try
        {
            var card = cardController?.CardData;
            var cardId = card != null ? card.InstanceId.ToString() : null;
            _controller?.OnCardDragStarted(TryReadSlot(card), IsLiveGameplayAllowed(), cardId);
        }
        catch (Exception) { }
    }

    private void OnCardStoppedMoving(CardController? _)
    {
        try
        {
            if (!CardController.IsAnyCardDragging)
                _controller?.OnDragHoverEnded();
        }
        catch (Exception) { }
    }

    private void OnItemMoveCancelled(ItemController? _)
    {
        try
        {
            _controller?.OnDragEnded();
        }
        catch (Exception) { }
    }

    private void OnItemDropped(ItemController? itemController)
    {
        try
        {
            _controller?.OnItemDropped(
                TryReadSlot(itemController?.CardData),
                IsLiveGameplayAllowed()
            );
        }
        catch (Exception)
        {
            _controller?.OnDragEnded();
        }
    }

    private void OnItemDroppedOnPedestal(ItemController? itemController)
    {
        try
        {
            var card = itemController?.CardData;
            var id = card != null ? card.InstanceId.ToString() : null;
            _controller?.OnItemDroppedOnPedestal(id, IsLiveGameplayAllowed());
        }
        catch (Exception)
        {
            _controller?.OnDragEnded();
        }
    }

    private void OnItemPurchased(Card? card)
    {
        try
        {
            var cardId = card != null ? card.InstanceId.ToString() : null;
            _controller?.OnItemPurchased(IsLiveGameplayAllowed(), cardId);
        }
        catch (Exception)
        {
            _controller?.OnDragEnded();
        }
    }

    private void OnCardSoldLocal(ItemCard? card)
    {
        try
        {
            var cardId = card != null ? card.InstanceId.ToString() : null;
            _controller?.OnCardSold(IsLiveGameplayAllowed(), cardId);
        }
        catch (Exception)
        {
            _controller?.OnDragEnded();
        }
    }

    private void OnRerollButtonPressed(GameObject? _)
    {
        try
        {
            _controller?.OnRerollPressed(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnSkillSelected()
    {
        try
        {
            _controller?.OnSkillSelected(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnEncounterSelected()
    {
        try
        {
            _controller?.OnEncounterSelected(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnStorageToggled(bool isOpen)
    {
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            _controller?.OnStorageToggled(isOpen, IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnActionRejectedCard(Card? card)
    {
        try
        {
            var cardId = card != null ? card.InstanceId.ToString() : null;
            _controller?.OnActionRejected(IsLiveGameplayAllowed(), cardId);
        }
        catch (Exception) { }
    }

    private void OnActionRejected()
    {
        try
        {
            _controller?.OnActionRejected(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnCombatSimReceived(CombatSim? sim)
    {
        try
        {
            if (sim == null)
            {
                _controller?.OnCombatEnded();
                return;
            }

            _controller?.OnCombatSimReceived(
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
            if (died == null)
                return;
            _controller?.OnCombatantDied(ToCombatant(died.CombatantId), IsLiveCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnCombatEnded()
    {
        try
        {
            _controller?.OnCombatEnded();
        }
        catch (Exception) { }
    }

    private void OnEffectTriggered(EffectTriggeredEvent? evt)
    {
        if (
            _controller == null
            || !_controller.IsEnabled
            || GameInterop.Touch.TouchNativeHud.IsChangingScene
        )
            return;
        try
        {
            var sourceCard = evt?.Data?.SourceCard;
            if (sourceCard is not ItemCard)
                return;
            var player = Data.Run?.Player;
            var isPlayerOwned = player != null && ReferenceEquals(sourceCard.Owner, player);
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
        if (
            _controller == null
            || !_controller.IsEnabled
            || GameInterop.Touch.TouchNativeHud.IsChangingScene
        )
            return;
        try
        {
            var update = evt?.Update;
            if (update == null || update.Amount == 0)
                return;
            if (update.IsCrit && update.DamageType == EDamageType.Damage)
                _controller.OnCombatCriticalHit(
                    evt!.CombatantId == ECombatantId.Opponent,
                    IsLiveCombatAllowed()
                );
            else if (update.DamageType == EDamageType.Sandstorm)
                _controller.OnSandstormTick(IsLiveCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnSandstormCountdownStarted(CombatSimEventSandstormCountdownStarted? _)
    {
        if (
            _controller == null
            || !_controller.IsEnabled
            || GameInterop.Touch.TouchNativeHud.IsChangingScene
        )
            return;
        try
        {
            _controller.OnSandstormCountdownStarted(IsLiveCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnSandstormStarted(CombatSimEventSandstormStarted? _)
    {
        if (
            _controller == null
            || !_controller.IsEnabled
            || GameInterop.Touch.TouchNativeHud.IsChangingScene
        )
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
        if (FullRunReplayGuard.IsActive)
            return false;
        var replay = CombatReplayRuntime.Instance;
        if (
            replay != null
            && (replay.IsReplayStartInProgress || replay.IsSavedReplayPlaybackActive)
        )
            return false;
        if (AppState.IsSyncingRun)
            return false;
        if (AppState.CurrentState is ReplayState)
            return false;
        if (TournamentSpectateState.IsSpectating())
            return false;
        if (BoardManager.IsObservedBoardSyncActive())
            return false;
        var board = Singleton<BoardManager>.Instance;
        if (board != null && (board.IsRecapViewOpen || board.SocketConnectionLost))
            return false;
        return true;
    }

    private bool IsLiveNonCombatAllowed() =>
        IsLiveGameplayAllowed() && AppState.CurrentState is not CombatState;

    private bool IsLiveCombatAllowed() =>
        IsLiveGameplayAllowed() && AppState.CurrentState is CombatState;

    private static bool WasPointerPressedThisFrame()
    {
        if (Touchscreen.current is { } touchscreen)
        {
            if (touchscreen.primaryTouch.press.wasPressedThisFrame)
                return true;
            var touches = touchscreen.touches;
            for (var i = 0; i < touches.Count; i++)
            {
                if (touches[i].press.wasPressedThisFrame)
                    return true;
            }
        }
        return UnityEngine.InputSystem.Pointer.current?.press.wasPressedThisFrame == true;
    }

    private static bool IsEndBattleBannerAnimating()
    {
        try
        {
            var dialog = Singleton<EndBattleDialog>.Instance;
            return dialog != null && dialog.IsBannerAnimating;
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
            return manager != null && manager.GamePaused;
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
            var input = Services.TryGet<TheBazaar.Inputs.InputManager>(out _);
            return input?.Scheme?.IsGamepad == true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static HapticCardSlot? TryReadSlot(Card? card)
    {
        if (card == null)
            return null;
        var id = card.InstanceId.ToString();
        if (string.IsNullOrEmpty(id))
            return null;
        if (card.Section is not { } section || card.LeftSocketId is not { } socket)
            return null;
        var player = Data.Run?.Player;
        var isPlayerOwned = player != null && ReferenceEquals(card.Owner, player);
        return new HapticCardSlot(id, isPlayerOwned, (int)section, (int)socket, (int)card.Size);
    }

    private static HapticCombatant ToCombatant(ECombatantId id) =>
        id == ECombatantId.Player ? HapticCombatant.Player : HapticCombatant.Opponent;

    private static long NowMonotonicMs() => Stopwatch.GetTimestamp() * 1000L / TickFrequency;

    private static void SafeUnsubscribe(Action action)
    {
        try
        {
            action();
        }
        catch (Exception) { }
    }
}
