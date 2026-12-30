#nullable enable
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatReplay.Bootstrap;
using DG.Tweening;
using TheBazaar;
using TheBazaar.UI.Components;
using UnityEngine;
using UnityEngine.UI;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopReplayActions(NetMessageGameSim sim) : IFullRunReplayActionHost
{
    private ItemController? _purchase;
    private ItemController? _move;
    private ItemController? _sale;
    private bool _clicked;
    private GameSimEventStateTransitioned? _transition;
    private readonly List<FullRunReplaySimEvent> _events = new();
    private Action<GameSimEventCardUpgraded>? _upgradeListener;
    private Action<string, bool>? _observe;

    public static async Task<FullRunReplayActionCoordinator?> BeforeAsync(
        NetMessageGameSim sim,
        byte[] bytes
    )
    {
        if (FullRunReplayGuard.LiveStep is not { } step)
            return null;
        var action = new DesktopReplayActions(sim);
        var first = step.Messages.FirstOrDefault(f =>
            f.Metadata.MessageKind == FullRunMessageKind.GameSim
        );
        action.ReadEvents();
        return await FullRunReplayActionCoordinator.BeginAsync(
            new(
                step.Kind,
                step.TargetInstanceId,
                ReferenceEquals(first?.Bytes, bytes),
                step.Kind == CommitToPedestal
                    && step.TargetInstanceId is { } target
                    && sim.Data.Cards.ContainsKey(target)
            ),
            action._events,
            action
        );
    }

    private void ReadEvents()
    {
        _events.Clear();
        foreach (var entry in sim.Data.Events)
        {
            if (entry == null)
                continue;
            if (entry is GameSimEventCardFused)
                _events.Add(new(FullRunReplaySimEventKind.CardFused, null));
            else if (entry is GameSimEventCardUpgraded cardUpgraded)
                _events.Add(new(FullRunReplaySimEventKind.CardUpgraded, cardUpgraded.InstanceId));
            else if (entry is GameSimEventCardPurchased cardPurchased)
                _events.Add(new(FullRunReplaySimEventKind.CardPurchased, cardPurchased.InstanceId));
            else if (entry is GameSimEventCardMoved cardMoved)
                _events.Add(new(FullRunReplaySimEventKind.CardMoved, cardMoved.InstanceId));
            else if (entry is GameSimEventCardSold cardSold)
                _events.Add(new(FullRunReplaySimEventKind.CardSold, cardSold.InstanceId));
            else if (entry is GameSimEventCardDisposed cardDisposed)
                _events.Add(new(FullRunReplaySimEventKind.CardDisposed, cardDisposed.InstanceId));
            else if (entry is GameSimEventCardEnchanted cardEnchanted)
                _events.Add(new(FullRunReplaySimEventKind.CardEnchanted, cardEnchanted.InstanceId));
            else if (entry is GameSimEventStateTransitioned stateTransitioned)
            {
                _transition = stateTransitioned;
                _events.Add(new(FullRunReplaySimEventKind.StateTransitioned, null));
            }
        }
    }

    public bool TrySelectItem(string instanceId, FullRunReplayItemRole role)
    {
        var item = Item(instanceId);
        switch (role)
        {
            case FullRunReplayItemRole.Move:
                if (item != null)
                    _move = item;
                break;
            case FullRunReplayItemRole.Sale:
                _sale = item;
                break;
            case FullRunReplayItemRole.Purchase:
                _purchase = item;
                if (item != null)
                {
                    _clicked = item.IsPurchasedFromClick;
                    item.IsPurchasedFromClick = true;
                }
                break;
        }
        return item != null;
    }

    public void PlayPickup(FullRunReplayItemRole role)
    {
        var item = role switch
        {
            FullRunReplayItemRole.Move => _move,
            FullRunReplayItemRole.Sale => _sale,
            _ => _purchase,
        };
        if (item != null)
            ReplayMusicSession.TryPlay(() =>
                item.soundCardHandler?.SoundCardPickup(item.transform.position)
            );
    }

    public async Task PlaySaleAsync()
    {
        if (_sale == null)
            return;
        await AnimateAsync(_sale, true);
        if (_sale.CardData is ItemCard sold)
            ReplayMusicSession.TryPlay(() => Events.CardSoldLocal?.Trigger(sold));
    }

    public void SubscribeUpgrades(Action<string, bool> onUpgradeObserved)
    {
        _observe = onUpgradeObserved;
        _upgradeListener = ObserveUpgrade;
        Events.CardUpgradedSimEvent.AddListener(_upgradeListener, null);
    }

    // Direct GameSim dispatch otherwise changes to Choice and removes the NPC before
    // the upgrade. Mirror PedestalState's observed drop and consume its upgrade once.
    public async Task TryPlayPedestalAsync(string target)
    {
        var state = AppState.CurrentState as PedestalState;
        var board = Singleton<BoardManager>.Instance;
        var item = Item(target);
        if (
            state == null
            || board == null
            || board.BoardStatePresentation == null
            || !board.BoardStatePresentation.HasFeature(
                BoardStatePresentationFeature.PedestalCollection
            )
            || item == null
            || _transition is not { } transition
        )
            return;

        if (Data.CurrentEncounterController == null)
            await DesktopFullRunReplayHost.EnsureEncounterPortraitAsync(board);
        state.CanHandleCurrentUpgradeMessage = true;
        try
        {
            item.ShowCard(true);
            Events.PedestalRequirementMet.Trigger();
            await Task.Yield();
            Events.ItemDroppedOnPedestal.Trigger(item);
            await Task.Yield();
            if (state.HandleCardUpgradedEvent(sim) | state.HandleCardEnchantmentEvent(sim))
            {
                // The native helpers remove the transition. Dispatch it once after the effect.
                sim.Data.Events.Add(transition);
                try
                {
                    await BootstrapManagerInitializer.WaitUntilAsync(
                        () => state._animationCompleted,
                        TimeSpan.FromSeconds(4)
                    );
                }
                catch (TimeoutException)
                {
                    // An interrupted visual script must not block the next choice.
                }
            }
        }
        finally
        {
            state.CanHandleCurrentUpgradeMessage = false;
            if (item != null)
                item.EnableMovement(true);
            // Native pedestal handlers can consume events before the normal dispatch.
            ReadEvents();
        }
    }

    // GameSim sets NewTier immediately before this event and disposes shop cards
    // later in the same message. Only here does CanFuse see both the right tier and duplicate.
    private void ObserveUpgrade(GameSimEventCardUpgraded upgrade) =>
        _observe?.Invoke(upgrade.InstanceId, ShouldDeferUpgrade(upgrade));

    internal static bool ShouldDeferUpgrade(GameSimEventCardUpgraded upgrade)
    {
        var card = DesktopFullRunReplayHost.FindCard(upgrade.InstanceId);
        return card != null
            && (
                TheBazaar.CardExtensions.CanFuse(card)
                || AppState.CurrentState is PedestalState { CanHandleCurrentUpgradeMessage: true }
            );
    }

    private static ItemController? Item(string id) =>
        DesktopFullRunReplayHighlightAdapter.TryResolveCardController(id) as ItemController;

    public async Task FinishPresentationAsync(
        bool animateMove,
        bool waitForAnimations,
        FullRunReplayItemRole? landRole,
        IReadOnlyList<string> skippedUpgradeIds
    )
    {
        if (animateMove && _move != null)
            await AnimateAsync(_move, false);
        if (waitForAnimations)
        {
            var board = Singleton<BoardManager>.Instance;
            try
            {
                await BootstrapManagerInitializer.WaitUntilAsync(
                    () =>
                        (_purchase == null || _purchase.IsCardIdle())
                        && (
                            board == null
                            || !board.IsPlayingUpgradeOrFuseAnimation
                                && board._enchantManager?.IsEnchanting != true
                        ),
                    TimeSpan.FromSeconds(4)
                );
            }
            catch (TimeoutException)
            {
                // A missing native animation callback must not block navigation.
            }
        }
        var landed =
            landRole == FullRunReplayItemRole.Move ? _move
            : landRole == FullRunReplayItemRole.Purchase ? _purchase
            : null;
        if (landed != null && landed.CardData != null)
            ReplayMusicSession.TryPlay(() =>
                landed.soundCardHandler?.SoundCardLand(landed.boardSection, landed.gameObject)
            );
        foreach (var id in skippedUpgradeIds)
        {
            var card = DesktopFullRunReplayHost.FindCard(id);
            if (card == null)
                continue;
            var controller = Data.CardAndSkillLookup?.GetCardController(card);
            if (controller == null)
                continue;
            controller.VFXController?.PlayCardUpgradeVFX();
            if (controller is ItemController item)
                await item.UpdateCard();
            else if (controller is SkillController skill)
                await skill.UpdateCard(card);
        }
    }

    public void Restore()
    {
        if (_upgradeListener != null)
            Events.CardUpgradedSimEvent.RemoveListener(_upgradeListener);
        if (_purchase != null)
            _purchase.IsPurchasedFromClick = _clicked;
        if (_sale != null)
            ResetSoldCard(_sale.Rig != null, _sale.ResetRig);
    }

    internal static void ResetSoldCard(bool hasRig, Action reset)
    {
        if (hasRig)
            reset();
    }

    private static async Task AnimateAsync(ItemController item, bool selling)
    {
        var rig = item.Rig;
        if (rig == null)
            return;
        var start = rig.localPosition;
        var scale = rig.localScale;
        var startTime = Time.unscaledTime;
        while (rig != null && item != null && item.gameObject.activeInHierarchy)
        {
            var t = Mathf.Clamp01((Time.unscaledTime - startTime) / (selling ? .2f : .3f));
            var (lift, size) = FullRunReplayBoard.Motion(t, selling);
            rig.localPosition = start + (selling ? Vector3.forward : Vector3.up) * lift;
            rig.localScale = scale * size;
            if (t >= 1)
                break;
            await Task.Yield();
        }
    }

    public void PlayButton(FullRunReplayStepKind kind) =>
        ReplayMusicSession.TryPlay(() => PlayNativeButton(kind));

    private static void PlayNativeButton(FullRunReplayStepKind kind)
    {
        var board = Singleton<BoardManager>.Instance;
        if (board == null || board.soundBoardHandler == null)
            return;
        if (kind == Reroll)
            board.soundBoardHandler.SoundReroll(
                DesktopFullRunReplayHighlightAdapter.Instance.ResolveReroll()?.gameObject
                    ?? board.gameObject
            );
        else if (kind == ExitState)
            board.soundBoardHandler.SoundExit(board.gameObject);
    }

    public static void KillCardTweens()
    {
        if (Data.CardAndSkillLookup == null)
            return;
        foreach (var card in Data.CardAndSkillLookup.CardControllerDictionary.Values)
        {
            if (card == null)
                continue;
            card.KillMoveSequence(false);
            foreach (var number in card.GetComponentsInChildren<GameNumber>(true))
            {
                number.FadeInSequence?.Kill();
                number.FadeOutSequence?.Kill();
            }
            foreach (var child in card.GetComponentsInChildren<Transform>(true))
                DOTween.Kill(child, false);
            foreach (var graphic in card.GetComponentsInChildren<Graphic>(true))
                DOTween.Kill(graphic, false);
            foreach (var group in card.GetComponentsInChildren<CanvasGroup>(true))
                DOTween.Kill(group, false);
        }
    }
}
