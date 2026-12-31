#nullable enable
using BazaarPlusPlus.Android.CombatReplay.Bootstrap;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using Il2Cpp;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
using Il2CppDG.Tweening;
using Il2CppInterop.Runtime;
using Il2CppTheBazaar;
using Il2CppTheBazaar.UI.Components;
using UnityEngine;
using UnityEngine.UI;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidReplayActions(NetMessageGameSim sim) : IFullRunReplayActionHost
{
    private static bool Alive(
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] UnityEngine.Object? value
    ) => value is { WasCollected: false } && value != null;

    private ItemController? _purchase;
    private ItemController? _move;
    private ItemController? _sale;
    private bool _clicked;
    private GameSimEventStateTransitioned? _transition;
    private readonly List<FullRunReplaySimEvent> _events = new();
    private Il2CppSystem.Action<GameSimEventCardUpgraded>? _upgradeListener;
    private Action<string, bool>? _observe;

    public static async Task<FullRunReplayActionCoordinator?> BeforeAsync(
        NetMessageGameSim sim,
        byte[] bytes,
        FullRunReplayStep? step
    )
    {
        if (step == null)
            return null;
        var action = new AndroidReplayActions(sim);
        action.ReadEvents();
        return await FullRunReplayActionCoordinator.BeforeAsync(
            step,
            bytes,
            sim.Data.Cards.ContainsKey,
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
            if (entry.TryCast<GameSimEventCardFused>() is { })
                _events.Add(new(FullRunReplaySimEventKind.CardFused, null));
            else if (entry.TryCast<GameSimEventCardUpgraded>() is { } cardUpgraded)
                _events.Add(new(FullRunReplaySimEventKind.CardUpgraded, cardUpgraded.InstanceId));
            else if (entry.TryCast<GameSimEventCardPurchased>() is { } cardPurchased)
                _events.Add(new(FullRunReplaySimEventKind.CardPurchased, cardPurchased.InstanceId));
            else if (entry.TryCast<GameSimEventCardMoved>() is { } cardMoved)
                _events.Add(new(FullRunReplaySimEventKind.CardMoved, cardMoved.InstanceId));
            else if (entry.TryCast<GameSimEventCardSold>() is { } cardSold)
                _events.Add(new(FullRunReplaySimEventKind.CardSold, cardSold.InstanceId));
            else if (entry.TryCast<GameSimEventCardDisposed>() is { } cardDisposed)
                _events.Add(new(FullRunReplaySimEventKind.CardDisposed, cardDisposed.InstanceId));
            else if (entry.TryCast<GameSimEventCardEnchanted>() is { } cardEnchanted)
                _events.Add(new(FullRunReplaySimEventKind.CardEnchanted, cardEnchanted.InstanceId));
            else if (entry.TryCast<GameSimEventStateTransitioned>() is { } stateTransitioned)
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
                if (Alive(item))
                    _move = item;
                break;
            case FullRunReplayItemRole.Sale:
                _sale = item;
                break;
            case FullRunReplayItemRole.Purchase:
                _purchase = item;
                if (Alive(item))
                {
                    _clicked = item.IsPurchasedFromClick;
                    item.IsPurchasedFromClick = true;
                }
                break;
        }
        return Alive(item);
    }

    public void PlayPickup(FullRunReplayItemRole role)
    {
        var item = role switch
        {
            FullRunReplayItemRole.Move => _move,
            FullRunReplayItemRole.Sale => _sale,
            _ => _purchase,
        };
        if (Alive(item))
            ReplayMusicSession.TryPlay(() =>
                item.soundCardHandler?.SoundCardPickup(item.transform.position)
            );
    }

    public async Task PlaySaleAsync()
    {
        if (!Alive(_sale))
            return;
        await AnimateAsync(_sale, true);
        if (Alive(_sale) && _sale.CardData?.TryCast<ItemCard>() is { } sold)
            ReplayMusicSession.TryPlay(() => Events.CardSoldLocal?.Trigger(sold));
    }

    public void SubscribeUpgrades(Action<string, bool> onUpgradeObserved)
    {
        _observe = onUpgradeObserved;
        _upgradeListener =
            DelegateSupport.ConvertDelegate<Il2CppSystem.Action<GameSimEventCardUpgraded>>(
                new Action<GameSimEventCardUpgraded>(ObserveUpgrade)
            );
        Events.CardUpgradedSimEvent.AddListener(_upgradeListener, null);
    }

    // Direct GameSim dispatch otherwise changes to Choice and removes the NPC before
    // the upgrade. Mirror PedestalState's observed drop and consume its upgrade once.
    public async Task<IReadOnlyList<FullRunReplaySimEvent>?> TryPlayPedestalAsync(string target)
    {
        var state = AppState.CurrentState?.TryCast<PedestalState>();
        var board = BoardManager.Instance;
        var item = Item(target);
        if (
            state is not { WasCollected: false }
            || !Alive(board)
            || board.BoardStatePresentation is not { WasCollected: false }
            || !board.BoardStatePresentation.HasFeature(
                BoardStatePresentationFeature.PedestalCollection
            )
            || !Alive(item)
            || _transition is not { } transition
        )
            return null;

        if (!Alive(Data.CurrentEncounterController))
            await Il2CppTasks.AwaitAsync(
                board.EnsureCurrentEncounterPortraitAsync(),
                "Restore pedestal portrait"
            );
        if (state.WasCollected || !Alive(item) || !Alive(board))
            return null;
        state.CanHandleCurrentUpgradeMessage = true;
        try
        {
            await FullRunReplayActionCoordinator.DropAsync(
                () => !state.WasCollected && Alive(item),
                () =>
                {
                    item.ShowCard(true);
                    Events.PedestalRequirementMet.Trigger();
                },
                () => Events.ItemDroppedOnPedestal.Trigger(item),
                () => AndroidMainThread.Host.FramesAsync(1),
                () =>
                {
                    if (
                        !(
                            state.HandleCardUpgradedEvent(sim)
                            | state.HandleCardEnchantmentEvent(sim)
                        )
                    )
                        return false;
                    sim.Data.Events.Add(transition.Cast<IGameSimEvent>());
                    return true;
                },
                () =>
                    AndroidReplayGameServices.WaitUntilAsync(
                        () => state.WasCollected || state._animationCompleted,
                        TimeSpan.FromSeconds(4)
                    )
            );
        }
        finally
        {
            if (!state.WasCollected)
                state.CanHandleCurrentUpgradeMessage = false;
            if (Alive(item))
                item.EnableMovement(true);
            // Native pedestal handlers can consume events before the normal dispatch.
            ReadEvents();
        }
        return _events;
    }

    // GameSim sets NewTier immediately before this event and disposes shop cards
    // later in the same message. Only here does CanFuse see both the right tier and duplicate.
    private void ObserveUpgrade(GameSimEventCardUpgraded upgrade) =>
        _observe?.Invoke(upgrade.InstanceId, ShouldDeferUpgrade(upgrade));

    internal static bool ShouldDeferUpgrade(GameSimEventCardUpgraded upgrade)
    {
        var card = AndroidFullRunReplayHost.FindCard(upgrade.InstanceId);
        return card != null
            && (
                Il2CppTheBazaar.CardExtensions.CanFuse(card)
                || AppState.CurrentState?.TryCast<PedestalState>()?.CanHandleCurrentUpgradeMessage
                    == true
            );
    }

    private static ItemController? Item(string id) =>
        AndroidFullRunReplayHighlightAdapter
            .TryResolveCardController(id)
            ?.TryCast<ItemController>();

    public Task AnimateMoveAsync() =>
        Alive(_move) ? AnimateAsync(_move, false) : Task.CompletedTask;

    public Task WaitForAnimationsAsync()
    {
        var board = BoardManager.Instance;
        return AndroidReplayGameServices.WaitUntilAsync(
            () =>
                (!Alive(_purchase) || _purchase.IsCardIdle())
                && (
                    !Alive(board)
                    || !board.IsPlayingUpgradeOrFuseAnimation
                        && !(board._enchantManager is { WasCollected: false, IsEnchanting: true })
                ),
            TimeSpan.FromSeconds(4)
        );
    }

    public void Land(FullRunReplayItemRole landRole)
    {
        var landed =
            landRole == FullRunReplayItemRole.Move ? _move
            : landRole == FullRunReplayItemRole.Purchase ? _purchase
            : null;
        if (Alive(landed) && landed.CardData != null)
            ReplayMusicSession.TryPlay(() =>
                landed.soundCardHandler?.SoundCardLand(landed.boardSection, landed.gameObject)
            );
    }

    public async Task UpgradeAsync(string id)
    {
        var card = AndroidFullRunReplayHost.FindCard(id);
        if (card == null)
            return;
        var controller = Data.CardAndSkillLookup is { WasCollected: false } lookup
            ? lookup.GetCardController(card)
            : null;
        if (!Alive(controller))
            return;
        controller.VFXController?.PlayCardUpgradeVFX();
        if (controller.TryCast<ItemController>() is { } item)
            await Il2CppTasks.AwaitAsync(item.UpdateCard(null, false), "Upgrade item");
        else if (controller.TryCast<SkillController>() is { } skill)
            await Il2CppTasks.AwaitAsync(skill.UpdateCard(card, false), "Upgrade skill");
    }

    public void Restore()
    {
        if (_upgradeListener != null)
            Events.CardUpgradedSimEvent.RemoveListener(_upgradeListener);
        if (Alive(_purchase))
            _purchase.IsPurchasedFromClick = _clicked;
        if (Alive(_sale) && Alive(_sale.Rig))
            _sale.ResetRig();
    }

    private static async Task AnimateAsync(ItemController item, bool selling)
    {
        if (!Alive(item))
            return;
        var rig = item.Rig;
        if (!Alive(rig))
            return;
        var start = rig.localPosition;
        var scale = rig.localScale;
        var startTime = Time.unscaledTime;
        while (
            Alive(rig) && Alive(item) && Alive(item.gameObject) && item.gameObject.activeInHierarchy
        )
        {
            var t = Mathf.Clamp01((Time.unscaledTime - startTime) / (selling ? .2f : .3f));
            var (lift, size) = FullRunReplayActionCoordinator.Motion(t, selling);
            rig.localPosition = start + (selling ? Vector3.forward : Vector3.up) * lift;
            rig.localScale = scale * size;
            if (t >= 1)
                break;
            await AndroidMainThread.Host.FramesAsync(1);
        }
    }

    public void PlayButton(FullRunReplayStepKind kind) =>
        ReplayMusicSession.TryPlay(() => PlayNativeButton(kind));

    private static void PlayNativeButton(FullRunReplayStepKind kind)
    {
        var board = BoardManager.Instance;
        if (!Alive(board) || board.soundBoardHandler == null)
            return;
        if (kind == Reroll)
            board.soundBoardHandler.SoundReroll(
                AndroidFullRunReplayHighlightAdapter.Instance.ResolveReroll()?.gameObject
                    ?? board.gameObject
            );
        else if (kind == ExitState)
            board.soundBoardHandler.SoundExit(board.gameObject);
    }

    public static void KillCardTweens()
    {
        if (
            Data.CardAndSkillLookup is not { WasCollected: false } lookup
            || lookup._cardControllerDictionary is not { WasCollected: false } controllers
        )
            return;
        foreach (var card in controllers.Values)
        {
            if (!Alive(card))
                continue;
            card.KillMoveSequence(false);
            foreach (var number in card.GetComponentsInChildren<GameNumber>(true))
            {
                if (!Alive(number))
                    continue;
                if (number.FadeInSequence is { WasCollected: false })
                    TweenExtensions.Kill(number.FadeInSequence, false);
                if (number.FadeOutSequence is { WasCollected: false })
                    TweenExtensions.Kill(number.FadeOutSequence, false);
            }
            foreach (var child in card.GetComponentsInChildren<Transform>(true))
                if (Alive(child))
                    DOTween.Kill(child, false);
            foreach (var graphic in card.GetComponentsInChildren<Graphic>(true))
                if (Alive(graphic))
                    DOTween.Kill(graphic, false);
            foreach (var group in card.GetComponentsInChildren<CanvasGroup>(true))
                if (Alive(group))
                    DOTween.Kill(group, false);
        }
    }
}
