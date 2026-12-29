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
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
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
    private readonly Il2CppSystem.Action<ItemController> _itemDropped;
    private readonly Il2CppSystem.Action<ItemController> _itemDroppedOnPedestal;
    private readonly Il2CppSystem.Action<Card> _itemPurchased;
    private readonly Il2CppSystem.Action<ItemCard> _cardSoldLocal;
    private readonly Il2CppSystem.Action<GameObject> _rerollPressed;
    private readonly Il2CppSystem.Action _skillSelected;
    private readonly Il2CppSystem.Action _encounterSelected;
    private readonly Il2CppSystem.Action _stateExited;
    private readonly Il2CppSystem.Action<bool> _storageToggled;
    private readonly Il2CppSystem.Action<ItemController> _itemUpgraded;
    private readonly Il2CppSystem.Action<GameSimEventCardUpgraded> _cardUpgradedSim;
    private readonly Il2CppSystem.Action<GameSimEventCardFused> _cardFusedSim;
    private readonly Il2CppSystem.Action<CardController> _itemEnchanted;
    private readonly Il2CppSystem.Action<bool> _levelUpVisuals;
    private readonly Il2CppSystem.Action<Card> _actionRejectedCard;
    private readonly Il2CppSystem.Action _actionRejected;
    private readonly Il2CppSystem.Action<CombatSim> _combatSimReceived;
    private readonly Il2CppSystem.Action<CombatSimEventCombatantDied> _combatantDied;
    private readonly Il2CppSystem.Action _combatEnded;
    private readonly Il2CppSystem.Action _contextInterrupted;
    private readonly Il2CppSystem.Action<TournamentSpectateSessionDto> _spectateStarted;
    private readonly Il2CppSystem.Action<InputScheme> _inputSchemeChanged;

    private bool _disposed;
    private bool _isGamepadScheme;
    private bool _levelUpVisualActive;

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
        _stateExited = Convert<Il2CppSystem.Action>(new Action(OnStateExited));
        _storageToggled = Convert<Il2CppSystem.Action<bool>>(new Action<bool>(OnStorageToggled));
        _itemUpgraded = Convert<Il2CppSystem.Action<ItemController>>(
            new Action<ItemController>(OnItemUpgraded)
        );
        _cardUpgradedSim = Convert<Il2CppSystem.Action<GameSimEventCardUpgraded>>(
            new Action<GameSimEventCardUpgraded>(OnCardUpgradedSim)
        );
        _cardFusedSim = Convert<Il2CppSystem.Action<GameSimEventCardFused>>(
            new Action<GameSimEventCardFused>(OnCardFusedSim)
        );
        _itemEnchanted = Convert<Il2CppSystem.Action<CardController>>(
            new Action<CardController>(OnItemEnchanted)
        );
        _levelUpVisuals = Convert<Il2CppSystem.Action<bool>>(new Action<bool>(OnLevelUpVisuals));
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
            Events.ItemDropped.AddListener(_itemDropped, null);
            Events.ItemDroppedOnPedestal.AddListener(_itemDroppedOnPedestal, null);
            AppState.add_ItemPurchased(_itemPurchased);
            Events.CardSoldLocal.AddListener(_cardSoldLocal, null);
            Events.RerollButtonPressed.AddListener(_rerollPressed, null);
            AppState.add_SkillSelected(_skillSelected);
            AppState.add_EncounterEntered(_encounterSelected);
            AppState.add_EncounterStepSelected(_encounterSelected);
            AppState.add_StateExited(_stateExited);
            Events.CardSelected.AddListener(_encounterSelected, null);
            Events.StorageToggled.AddListener(_storageToggled, null);
            Events.ItemUpgradedThroughPedestal.AddListener(_itemUpgraded, null);
            Events.CardUpgradedSimEvent.AddListener(_cardUpgradedSim, null);
            Events.CardFusedSimEvent.AddListener(_cardFusedSim, null);
            Events.ItemEnchantedThroughPedestal.AddListener(_itemEnchanted, null);
            Events.LevelUpVisuals.AddListener(_levelUpVisuals, null);
            Events.CantAffordCard.AddListener(_actionRejectedCard, null);
            Events.NotEnoughSpace.AddListener(_actionRejectedCard, null);
            Events.UnsellableItemSaleAttempt.AddListener(_actionRejectedCard, null);
            Events.PedestalRequirementNotMet.AddListener(_actionRejected, null);
            Events.CombatSimReceived.AddListener(_combatSimReceived, null);
            Events.CombatantDied.AddListener(_combatantDied, null);
            Events.CombatEnded.AddListener(_combatEnded, null);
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
        if (current == null || current._disposed)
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
        if (current == null || current._disposed)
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
        if (current == null || current._disposed)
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

    public void OnSettingsToggled(bool enabled) => _controller.OnSettingsToggled(enabled);

    public void OnAppSuspended() => _controller.OnAppSuspended();

    public void OnContextInterrupted()
    {
        _levelUpVisualActive = false;
        _controller.OnContextInterrupted();
    }

    public void FlushFrame()
    {
        if (_disposed)
            return;
        _controller.FlushFrame(
            IsLiveGameplayAllowed(),
            IsEndBattleBannerAnimating(),
            IsGamePaused()
        );
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (ReferenceEquals(_current, this))
            _current = null;
        UnsubscribeCore();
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
        Safe(() => Events.CombatEnded.RemoveListener(_combatEnded));
        Safe(() => Events.CombatantDied.RemoveListener(_combatantDied));
        Safe(() => Events.CombatSimReceived.RemoveListener(_combatSimReceived));
        Safe(() => Events.PedestalRequirementNotMet.RemoveListener(_actionRejected));
        Safe(() => Events.UnsellableItemSaleAttempt.RemoveListener(_actionRejectedCard));
        Safe(() => Events.NotEnoughSpace.RemoveListener(_actionRejectedCard));
        Safe(() => Events.CantAffordCard.RemoveListener(_actionRejectedCard));
        Safe(() => Events.LevelUpVisuals.RemoveListener(_levelUpVisuals));
        Safe(() => Events.ItemEnchantedThroughPedestal.RemoveListener(_itemEnchanted));
        Safe(() => Events.CardFusedSimEvent.RemoveListener(_cardFusedSim));
        Safe(() => Events.CardUpgradedSimEvent.RemoveListener(_cardUpgradedSim));
        Safe(() => Events.ItemUpgradedThroughPedestal.RemoveListener(_itemUpgraded));
        Safe(() => Events.StorageToggled.RemoveListener(_storageToggled));
        Safe(() => Events.CardSelected.RemoveListener(_encounterSelected));
        Safe(() => AppState.remove_StateExited(_stateExited));
        Safe(() => AppState.remove_EncounterStepSelected(_encounterSelected));
        Safe(() => AppState.remove_EncounterEntered(_encounterSelected));
        Safe(() => AppState.remove_SkillSelected(_skillSelected));
        Safe(() => Events.RerollButtonPressed.RemoveListener(_rerollPressed));
        Safe(() => Events.CardSoldLocal.RemoveListener(_cardSoldLocal));
        Safe(() => AppState.remove_ItemPurchased(_itemPurchased));
        Safe(() => Events.ItemDroppedOnPedestal.RemoveListener(_itemDroppedOnPedestal));
        Safe(() => Events.ItemDropped.RemoveListener(_itemDropped));
        Safe(() => Events.CardStartedMoving.RemoveListener(_cardStartedMoving));
    }

    private void OnInputSchemeChanged(InputScheme scheme) =>
        _isGamepadScheme = scheme is InputScheme.Gamepad or InputScheme.SteamDeck;

    private void OnCardStartedMoving(CardController? cardController)
    {
        try
        {
            _controller.OnCardDragStarted(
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
            _controller.OnItemDropped(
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
            var id = itemController?.CardData?.InstanceId?.Value;
            _controller.OnItemDroppedOnPedestal(id, IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnItemPurchased(Card? _)
    {
        try
        {
            _controller.OnItemPurchased(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnCardSoldLocal(ItemCard? _)
    {
        try
        {
            _controller.OnCardSold(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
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

    private void OnStateExited()
    {
        try
        {
            _controller.OnStateExited(IsLiveGameplayAllowed());
        }
        catch (Exception) { }
    }

    private void OnStorageToggled(bool _)
    {
        try
        {
            if (AndroidNativeHud.IsChangingScene)
                return;
            _controller.OnStorageToggled(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnItemUpgraded(ItemController? _)
    {
        try
        {
            _controller.OnCardUpgraded(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnCardUpgradedSim(GameSimEventCardUpgraded? _)
    {
        try
        {
            _controller.OnCardUpgraded(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnCardFusedSim(GameSimEventCardFused? _)
    {
        try
        {
            _controller.OnCardUpgraded(IsLiveNonCombatAllowed());
        }
        catch (Exception) { }
    }

    private void OnItemEnchanted(CardController? _)
    {
        try
        {
            _controller.OnCardEnchanted(IsLiveNonCombatAllowed());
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
            if (AndroidNativeHud.IsChangingScene)
                return;
            if (!IsLiveNonCombatAllowed())
                return;
            _levelUpVisualActive = true;
            _controller.OnLevelUp(liveInteractive: true);
        }
        catch (Exception) { }
    }

    private void OnActionRejectedCard(Card? _) => OnActionRejected();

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
            if (sim == null)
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
            if (died == null)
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

    private bool IsUiTapAllowed() => Application.isFocused && !_isGamepadScheme;

    private bool IsLiveGameplayAllowed()
    {
        if (!IsUiTapAllowed())
            return false;
        if (FullRunReplayGuard.IsActive || AndroidReplayGuard.IsActive || _isSavedReplayActive())
            return false;
        if (AppState.IsSyncingRun)
            return false;
        if (AppState.CurrentState?.TryCast<ReplayState>() != null)
            return false;
        if (AndroidGameStateProbe.IsSpectating())
            return false;
        if (BoardManager.IsObservedBoardSyncActive())
            return false;
        var board = BoardManager.Instance;
        if (board != null && board.IsRecapViewOpen)
            return false;
        return true;
    }

    private bool IsLiveNonCombatAllowed() =>
        IsLiveGameplayAllowed() && AppState.CurrentState?.TryCast<CombatState>() == null;

    private bool IsLiveCombatAllowed() =>
        IsLiveGameplayAllowed() && AppState.CurrentState?.TryCast<CombatState>() != null;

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
        var id = card.InstanceId?.Value;
        if (string.IsNullOrEmpty(id))
            return null;
        var section = AndroidGameIds.Unboxed(() => card.Section);
        var socket = AndroidGameIds.Unboxed(() => card.LeftSocketId);
        if (section is not { } s || socket is not { } left)
            return null;
        var owner = card.Owner;
        var player = Data.Run?.Player;
        var isPlayerOwned = owner != null && player != null && owner.Pointer == player.Pointer;
        return new HapticCardSlot(id, isPlayerOwned, (int)s, (int)left);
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
