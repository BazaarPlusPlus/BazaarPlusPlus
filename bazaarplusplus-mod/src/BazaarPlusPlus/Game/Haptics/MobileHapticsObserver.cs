#nullable enable
using System.Diagnostics;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarGameShared.Infra.Messages.GameSimEvents;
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
    private bool _levelUpVisualActive;
    private Scene _lastScene;
    private bool _hasLastScene;

    public bool IsAvailable => _controller != null && _sink?.IsAvailable == true;

    internal static long CurrentDomainSequence() => _current?._controller?.DomainEventSequence ?? 0;

    internal static void NotifyUiButtonClicked()
    {
        var current = _current;
        if (current == null || current._controller == null)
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
        if (current == null || current._controller == null)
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
        if (current == null || current._controller == null)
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

    public void OnAppSuspended() => _controller?.OnAppSuspended();

    private void LateUpdate()
    {
        if (_controller == null)
            return;
        try
        {
            var scene = SceneManager.GetActiveScene();
            if (_hasLastScene && scene != _lastScene)
            {
                _levelUpVisualActive = false;
                _controller.OnContextInterrupted();
            }
            _lastScene = scene;
            _hasLastScene = true;
            _controller.FlushFrame(
                IsLiveGameplayAllowed(),
                IsEndBattleBannerAnimating(),
                IsGamePaused()
            );
        }
        catch (Exception) { }
    }

    private void OnDestroy()
    {
        if (ReferenceEquals(_current, this))
            _current = null;
        Unsubscribe();
        _levelUpVisualActive = false;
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
            Events.ItemDropped.AddListener(OnItemDropped, this);
            Events.ItemDroppedOnPedestal.AddListener(OnItemDroppedOnPedestal, this);
            AppState.ItemPurchased += OnItemPurchased;
            Events.CardSoldLocal.AddListener(OnCardSoldLocal, this);
            Events.RerollButtonPressed.AddListener(OnRerollButtonPressed, this);
            AppState.SkillSelected += OnSkillSelected;
            AppState.EncounterEntered += OnEncounterSelected;
            AppState.EncounterStepSelected += OnEncounterSelected;
            AppState.StateExited += OnStateExited;
            Events.CardSelected.AddListener(OnEncounterSelected, this);
            Events.StorageToggled.AddListener(OnStorageToggled, this);
            Events.ItemUpgradedThroughPedestal.AddListener(OnItemUpgraded, this);
            Events.CardUpgradedSimEvent.AddListener(OnCardUpgradedSim, this);
            Events.CardFusedSimEvent.AddListener(OnCardFusedSim, this);
            Events.ItemEnchantedThroughPedestal.AddListener(OnItemEnchanted, this);
            Events.LevelUpVisuals.AddListener(OnLevelUpVisuals, this);
            Events.CantAffordCard.AddListener(OnActionRejectedCard, this);
            Events.NotEnoughSpace.AddListener(OnActionRejectedCard, this);
            Events.UnsellableItemSaleAttempt.AddListener(OnActionRejectedCard, this);
            Events.PedestalRequirementNotMet.AddListener(OnActionRejected, this);
            Events.CombatSimReceived.AddListener(OnCombatSimReceived, this);
            Events.CombatantDied.AddListener(OnCombatantDied, this);
            Events.CombatEnded.AddListener(OnCombatEnded, this);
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
        SafeUnsubscribe(() => Events.CombatEnded.RemoveListener(OnCombatEnded));
        SafeUnsubscribe(() => Events.CombatantDied.RemoveListener(OnCombatantDied));
        SafeUnsubscribe(() => Events.CombatSimReceived.RemoveListener(OnCombatSimReceived));
        SafeUnsubscribe(() => Events.PedestalRequirementNotMet.RemoveListener(OnActionRejected));
        SafeUnsubscribe(() =>
            Events.UnsellableItemSaleAttempt.RemoveListener(OnActionRejectedCard)
        );
        SafeUnsubscribe(() => Events.NotEnoughSpace.RemoveListener(OnActionRejectedCard));
        SafeUnsubscribe(() => Events.CantAffordCard.RemoveListener(OnActionRejectedCard));
        SafeUnsubscribe(() => Events.LevelUpVisuals.RemoveListener(OnLevelUpVisuals));
        SafeUnsubscribe(() => Events.ItemEnchantedThroughPedestal.RemoveListener(OnItemEnchanted));
        SafeUnsubscribe(() => Events.CardFusedSimEvent.RemoveListener(OnCardFusedSim));
        SafeUnsubscribe(() => Events.CardUpgradedSimEvent.RemoveListener(OnCardUpgradedSim));
        SafeUnsubscribe(() => Events.ItemUpgradedThroughPedestal.RemoveListener(OnItemUpgraded));
        SafeUnsubscribe(() => Events.StorageToggled.RemoveListener(OnStorageToggled));
        SafeUnsubscribe(() => Events.CardSelected.RemoveListener(OnEncounterSelected));
        SafeUnsubscribe(() => AppState.StateExited -= OnStateExited);
        SafeUnsubscribe(() => AppState.EncounterStepSelected -= OnEncounterSelected);
        SafeUnsubscribe(() => AppState.EncounterEntered -= OnEncounterSelected);
        SafeUnsubscribe(() => AppState.SkillSelected -= OnSkillSelected);
        SafeUnsubscribe(() => Events.RerollButtonPressed.RemoveListener(OnRerollButtonPressed));
        SafeUnsubscribe(() => Events.CardSoldLocal.RemoveListener(OnCardSoldLocal));
        SafeUnsubscribe(() => AppState.ItemPurchased -= OnItemPurchased);
        SafeUnsubscribe(() => Events.ItemDroppedOnPedestal.RemoveListener(OnItemDroppedOnPedestal));
        SafeUnsubscribe(() => Events.ItemDropped.RemoveListener(OnItemDropped));
        SafeUnsubscribe(() => Events.CardStartedMoving.RemoveListener(OnCardStartedMoving));
    }

    private void OnContextInterruptedEvent()
    {
        _levelUpVisualActive = false;
        _controller?.OnContextInterrupted();
    }

    private void OnTournamentSpectateStarted(object? _)
    {
        _levelUpVisualActive = false;
        _controller?.OnContextInterrupted();
    }

    private void OnInputSchemeChanged(InputScheme scheme) =>
        _isGamepadScheme = scheme is InputScheme.Gamepad or InputScheme.SteamDeck;

    private void OnCardStartedMoving(CardController? cardController)
    {
        try
        {
            _controller?.OnCardDragStarted(
                TryReadSlot(cardController?.CardData),
                IsLiveGameplayAllowed()
            );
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
        catch (Exception) { }
    }

    private void OnItemDroppedOnPedestal(ItemController? itemController)
    {
        try
        {
            var card = itemController?.CardData;
            var id = card != null ? card.InstanceId.ToString() : null;
            _controller?.OnItemDroppedOnPedestal(id, IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnItemPurchased(Card? _)
    {
        try
        {
            _controller?.OnItemPurchased(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnCardSoldLocal(ItemCard? _)
    {
        try
        {
            _controller?.OnCardSold(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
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

    private void OnStateExited()
    {
        try
        {
            _controller?.OnStateExited(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnStorageToggled(bool _)
    {
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            _controller?.OnStorageToggled(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnItemUpgraded(ItemController? _)
    {
        try
        {
            _controller?.OnCardUpgraded(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnCardUpgradedSim(GameSimEventCardUpgraded? _)
    {
        try
        {
            _controller?.OnCardUpgraded(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnCardFusedSim(GameSimEventCardFused? _)
    {
        try
        {
            _controller?.OnCardUpgraded(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnItemEnchanted(CardController? _)
    {
        try
        {
            _controller?.OnCardEnchanted(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnLevelUpVisuals(bool endLevelup)
    {
        if (endLevelup)
        {
            _levelUpVisualActive = false;
            return;
        }
        if (_levelUpVisualActive)
            return;
        try
        {
            if (GameInterop.Touch.TouchNativeHud.IsChangingScene)
                return;
            if (!IsLiveNonCombatAllowed())
                return;
            _levelUpVisualActive = true;
            _controller?.OnLevelUp(liveInteractive: true);
        }
        catch (Exception) { }
    }

    private void OnActionRejectedCard(Card? _) => OnActionRejected();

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
        if (board != null && board.IsRecapViewOpen)
            return false;
        return true;
    }

    private bool IsLiveNonCombatAllowed() =>
        IsLiveGameplayAllowed() && AppState.CurrentState is not CombatState;

    private bool IsLiveCombatAllowed() =>
        IsLiveGameplayAllowed() && AppState.CurrentState is CombatState;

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
            var input = Services.TryGet<InputManager>(out _);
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
        return new HapticCardSlot(id, isPlayerOwned, (int)section, (int)socket);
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
