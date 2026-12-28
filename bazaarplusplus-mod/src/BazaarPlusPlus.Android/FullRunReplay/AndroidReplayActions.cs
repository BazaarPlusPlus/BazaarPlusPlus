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

internal sealed class AndroidReplayActions
{
    private ItemController? _purchase;
    private ItemController? _move;
    private ItemController? _sale;
    private bool _clicked;
    private bool _fusion;
    private Il2CppSystem.Action<GameSimEventCardUpgraded>? _upgradeListener;
    private readonly List<string> _skippedUpgrades = new();

    public static async Task<AndroidReplayActions?> BeforeAsync(NetMessageGameSim sim, byte[] bytes)
    {
        if (FullRunReplayGuard.LiveStep is not { } step)
            return null;
        var action = new AndroidReplayActions();
        var first = step.Messages.FirstOrDefault(f =>
            f.Metadata.MessageKind == FullRunMessageKind.GameSim
        );
        if (ReferenceEquals(first?.Bytes, bytes))
            ReplayMusicSession.TryPlay(() => PlayButton(step.Kind));
        if (step.Kind == CommitToPedestal && step.TargetInstanceId is { } target)
            await PlayPedestalAsync(sim, target);
        var hasUpgrades = false;
        foreach (var entry in sim.Data.Events)
        {
            if (entry == null)
                continue;
            if (entry.TryCast<GameSimEventCardFused>() is { })
                action._fusion = true;
            else if (entry.TryCast<GameSimEventCardUpgraded>() is { })
                hasUpgrades = true;
            else if (
                step.Kind == SelectItem
                && entry.TryCast<GameSimEventCardPurchased>() is { } purchase
            )
                action._purchase = Item(purchase.InstanceId);
            else if (step.Kind == MoveItem && entry.TryCast<GameSimEventCardMoved>() is { } move)
            {
                // A swap can list the displaced item before the dragged item.
                if (action._move == null || move.InstanceId == step.TargetInstanceId)
                    action._move = Item(move.InstanceId) ?? action._move;
            }
            else if (step.Kind == SellCard && entry.TryCast<GameSimEventCardSold>() is { } sale)
                action._sale = Item(sale.InstanceId);
            else if (
                step.Kind == SellCard
                && entry.TryCast<GameSimEventCardDisposed>() is { } removal
                && action._sale == null
                && removal.InstanceId == step.TargetInstanceId
            )
                action._sale = Item(removal.InstanceId);
        }
        if (action._purchase != null)
        {
            action._clicked = action._purchase.IsPurchasedFromClick;
            action._purchase.IsPurchasedFromClick = true;
        }
        var item = action._sale ?? action._move ?? action._purchase;
        if (item != null)
            ReplayMusicSession.TryPlay(() =>
                item.soundCardHandler?.SoundCardPickup(item.transform.position)
            );
        if (action._sale != null)
        {
            await AnimateAsync(action._sale, true);
            if (action._sale.CardData?.TryCast<ItemCard>() is { } sold)
                ReplayMusicSession.TryPlay(() => Events.CardSoldLocal?.Trigger(sold));
        }
        if (hasUpgrades)
        {
            action._upgradeListener =
                DelegateSupport.ConvertDelegate<Il2CppSystem.Action<GameSimEventCardUpgraded>>(
                    new Action<GameSimEventCardUpgraded>(action.ObserveUpgrade)
                );
            Events.CardUpgradedSimEvent.AddListener(action._upgradeListener, null);
        }
        return action;
    }

    // Direct GameSim dispatch otherwise changes to Choice and removes the NPC before
    // the upgrade. Mirror PedestalState's observed drop and consume its upgrade once.
    private static async Task PlayPedestalAsync(NetMessageGameSim sim, string target)
    {
        var state = AppState.CurrentState?.TryCast<PedestalState>();
        var board = BoardManager.Instance;
        var item = Item(target);
        if (
            state == null
            || board == null
            || board.BoardStatePresentation == null
            || !board.BoardStatePresentation.HasFeature(
                BoardStatePresentationFeature.PedestalCollection
            )
            || item == null
            || !sim.Data.Cards.ContainsKey(target)
        )
            return;

        GameSimEventStateTransitioned? transition = null;
        var appliesToTarget = false;
        foreach (var entry in sim.Data.Events)
        {
            if (
                entry?.TryCast<GameSimEventCardUpgraded>()?.InstanceId == target
                || entry?.TryCast<GameSimEventCardEnchanted>()?.InstanceId == target
            )
                appliesToTarget = true;
            if ((entry?.TryCast<GameSimEventStateTransitioned>()) is { } change)
                transition = change;
        }
        if (transition == null || !appliesToTarget)
            return;

        if (Data.CurrentEncounterController == null)
            await Il2CppTasks.AwaitAsync(
                board.EnsureCurrentEncounterPortraitAsync(),
                "Restore pedestal portrait"
            );
        state.CanHandleCurrentUpgradeMessage = true;
        try
        {
            item.ShowCard(true);
            Events.PedestalRequirementMet.Trigger();
            await AndroidMainThread.Host.FramesAsync(1);
            Events.ItemDroppedOnPedestal.Trigger(item);
            await AndroidMainThread.Host.FramesAsync(1);
            if (state.HandleCardUpgradedEvent(sim) | state.HandleCardEnchantmentEvent(sim))
            {
                // The native helpers remove the transition. Dispatch it once after the effect.
                sim.Data.Events.Add(transition.Cast<IGameSimEvent>());
                try
                {
                    await AndroidReplayGameServices.WaitUntilAsync(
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
        }
    }

    // GameSim sets NewTier immediately before this event and disposes shop cards
    // later in the same message. Only here does CanFuse see both the right tier and duplicate.
    private void ObserveUpgrade(GameSimEventCardUpgraded upgrade)
    {
        var card = AndroidFullRunReplayHost.FindCard(upgrade.InstanceId);
        if (
            card != null
            && (
                Il2CppTheBazaar.CardExtensions.CanFuse(card)
                || AppState.CurrentState?.TryCast<PedestalState>()?.CanHandleCurrentUpgradeMessage
                    == true
            )
        )
            _skippedUpgrades.Add(upgrade.InstanceId);
    }

    private static ItemController? Item(string id) =>
        AndroidFullRunReplayHighlightAdapter
            .TryResolveCardController(id)
            ?.TryCast<ItemController>();

    public async Task FinishAsync()
    {
        if (_move != null)
            await AnimateAsync(_move, false);
        if (_purchase != null || _fusion || _upgradeListener != null)
        {
            var board = BoardManager.Instance;
            try
            {
                await AndroidReplayGameServices.WaitUntilAsync(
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
        var landed = _move ?? _purchase;
        if (landed != null && landed.CardData != null)
            ReplayMusicSession.TryPlay(() =>
                landed.soundCardHandler?.SoundCardLand(landed.boardSection, landed.gameObject)
            );
        foreach (var id in _skippedUpgrades)
        {
            var card = AndroidFullRunReplayHost.FindCard(id);
            if (card == null)
                continue;
            var controller = Data.CardAndSkillLookup?.GetCardController(card);
            if (controller == null)
                continue;
            controller.VFXController?.PlayCardUpgradeVFX();
            if (controller.TryCast<ItemController>() is { } item)
                await Il2CppTasks.AwaitAsync(item.UpdateCard(null, false), "Upgrade item");
            else if (controller.TryCast<SkillController>() is { } skill)
                await Il2CppTasks.AwaitAsync(skill.UpdateCard(card, false), "Upgrade skill");
        }
    }

    public void Restore()
    {
        if (_upgradeListener != null)
            Events.CardUpgradedSimEvent.RemoveListener(_upgradeListener);
        if (_purchase is { WasCollected: false } && _purchase != null)
            _purchase.IsPurchasedFromClick = _clicked;
        if (_sale is { WasCollected: false } && _sale != null && _sale.Rig != null)
            _sale.ResetRig();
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
            await AndroidMainThread.Host.FramesAsync(1);
        }
    }

    private static void PlayButton(FullRunReplayStepKind kind)
    {
        var board = BoardManager.Instance;
        if (board == null || board.soundBoardHandler == null)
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
        if (Data.CardAndSkillLookup == null)
            return;
        foreach (var card in Data.CardAndSkillLookup._cardControllerDictionary.Values)
        {
            if (card == null)
                continue;
            card.KillMoveSequence(false);
            foreach (var number in card.GetComponentsInChildren<GameNumber>(true))
            {
                if (number.FadeInSequence != null)
                    TweenExtensions.Kill(number.FadeInSequence, false);
                if (number.FadeOutSequence != null)
                    TweenExtensions.Kill(number.FadeOutSequence, false);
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
