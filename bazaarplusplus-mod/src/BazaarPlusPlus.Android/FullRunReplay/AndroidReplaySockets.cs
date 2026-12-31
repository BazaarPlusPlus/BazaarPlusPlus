using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.PvpBattles;
using Il2Cpp;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
using Il2CppTheBazaar;
using Cards = Il2CppSystem.Collections.Generic.List<Il2CppBazaarGameClient.Domain.Models.Cards.Card>;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidReplaySockets
{
    private readonly List<Card> owned = [];

    public async Task RestoreAsync(
        GameSimHandler handler,
        PvpBattleManifest manifest,
        NetMessageGameSim spawn
    )
    {
        var events = new Il2CppSystem.Collections.Generic.List<GameSimEventCardSpawned>();
        var ids = new HashSet<string>();
        foreach (var entry in spawn.Data.Events)
        {
            if (
                entry?.TryCast<GameSimEventCardSpawned>()
                    is not { Type: ECardType.SocketEffect } socket
                || socket.CombatantId is not (ECombatantId.Player or ECombatantId.Opponent)
                || !ids.Add(socket.InstanceId)
            )
                continue;
            if (
                AndroidFullRunReplayHost.FindCard(socket.InstanceId) is { } existing
                && HasController(existing)
            )
                continue;
            events.Add(socket);
        }
        var cards = new List<Card>();
        if (events.Count > 0)
        {
            foreach (
                var card in handler.ProcessCardSpawnedEvents(
                    events.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardSpawned>>(),
                    spawn.Data.Cards,
                    false
                )
            )
                cards.Add(card);
        }
        foreach (
            var snapshot in manifest.Snapshots.PlayerHand.Items.Concat(
                manifest.Snapshots.OpponentHand.Items
            )
        )
        {
            if (
                string.IsNullOrWhiteSpace(snapshot.InstanceId)
                || snapshot.Type != BazaarPlusPlus.Core.Cards.CardType.SocketEffect
                || !ids.Add(snapshot.InstanceId)
                || AndroidFullRunReplayHost.FindCard(snapshot.InstanceId) is not { } card
                || HasController(card)
            )
                continue;
            card.TryAddToContainer(true);
            cards.Add(card);
        }
        foreach (var card in cards)
        {
            if (
                card is not { WasCollected: false, Type: ECardType.SocketEffect }
                || HasController(card)
            )
                continue;
            if (BoardManager.Instance is not { WasCollected: false } board || board == null)
                return;
            owned.Add(card);
            var view = await Il2CppTasks.AwaitAsync(
                board.SpawnCardInstantly(card),
                "Restore socket effect"
            );
            if (
                view is { WasCollected: false }
                && view != null
                && view.TryCast<SocketEffectController>() is { WasCollected: false } effect
                && effect != null
            )
            {
                effect.gameObject.SetActive(true);
                effect.ShowCard(true);
                effect.MoveToSocket();
                effect.CheckInitialSocketState();
            }
        }
    }

    private static bool HasController(Card card) =>
        Data.CardAndSkillLookup is { WasCollected: false } lookup
        && lookup.GetCardController(card) is { WasCollected: false } controller
        && controller != null;

    public void Clear()
    {
        foreach (var card in owned)
        {
            if (card is not { WasCollected: false })
                continue;
            try
            {
                if (BoardManager.Instance is { WasCollected: false } board && board != null)
                {
                    var cards = new Cards();
                    cards.Add(card);
                    board.RemoveCardsInstantly(cards);
                }
                var removals =
                    new Il2CppSystem.Collections.Generic.List<GameSimEventCardDisposed>();
                removals.Add(
                    new GameSimEventCardDisposed(
                        card.InstanceId.Value,
                        ECardDisposalReason.Consumed
                    )
                );
                AppState._gameSimHandler.ProcessCardDisposedEvents(
                    removals.Cast<Il2CppSystem.Collections.Generic.IEnumerable<GameSimEventCardDisposed>>(),
                    false,
                    false
                );
            }
            catch (Exception)
            { /* The scene can already be unloaded. */
            }
        }
        owned.Clear();
    }
}
