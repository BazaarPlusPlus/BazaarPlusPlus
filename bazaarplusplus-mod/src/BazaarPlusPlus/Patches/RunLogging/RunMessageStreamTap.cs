#nullable enable
#pragma warning disable CS0436
using System.Runtime.CompilerServices;
using BazaarGameShared;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Game.RunLogging;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using MessagePack;

namespace BazaarPlusPlus.Patches.RunLogging;

// Serialize on the main thread before dispatch because game handlers mutate some messages.
internal static class RunMessageStreamTap
{
    private const string MonsterCombatState = "Combat";

    private sealed record PendingPveOpening(string? EncounterId, int? Day, int? Hour);

    private static readonly ConditionalWeakTable<INetMessage, object> Recorded = new();
    private static readonly ConditionalWeakTable<INetMessage, object> ResponseCommands = new();
    private static readonly object Seen = new();
    private static PendingPveOpening? _pendingPveOpening;
    private static int _lastCommandNumber;
    private static int _lastRerollCommandNumber;

    // The aggregate already contains its child messages, so recording their dispatch duplicates them.
    internal static void OnReceived(INetMessage message)
    {
        if (BppPatchHost.FullRunReplayActive || Recorded.TryGetValue(message, out _))
            return;
        int? respondsTo = ResponseCommands.TryGetValue(message, out var number)
            ? (int)number
            : null;
        Record(message, respondsTo);
    }

    internal static int? OnCommand(string method, string argsJson)
    {
        if (BppPatchHost.FullRunReplayActive)
            return null;
        if (method == "SendInitializeRun")
        {
            _pendingPveOpening = null;
            Volatile.Write(ref _lastRerollCommandNumber, 0);
        }
        var number = Interlocked.Increment(ref _lastCommandNumber);
        if (method == "SendReRollSelection")
            Volatile.Write(ref _lastRerollCommandNumber, number);
        BppPatchHost.Services.EventBus.Publish(
            new RunMessageStreamFrameObserved
            {
                CommandNumber = number,
                Command = method,
                CommandArgsJson = argsJson,
                StartsRun = method == "SendInitializeRun",
            }
        );
        return number;
    }

    // Record here when the response bypasses the dispatch seam.
    internal static void OnResponse(int number, INetMessage response, bool reachesSeam)
    {
        if (BppPatchHost.FullRunReplayActive)
            return;
        if (reachesSeam)
        {
            ResponseCommands.Remove(response);
            ResponseCommands.Add(response, number);
            return;
        }
        Record(response, number);
    }

    private static void ObserveRunSkillImpact(INetMessage message, bool isReroll)
    {
        try
        {
            BppPatchHost.Features.RunSkillImpact.ObserveReceivedMessage(message, isReroll);
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.RunSkillImpact,
                    "run_skill_impact.feed.observe_failed",
                    storm: ["reason_code"]
                ),
                ex,
                ("reason_code", "observation_exception")
            );
        }
    }

    private static void Record(INetMessage message, int? respondsTo)
    {
        Recorded.Remove(message);
        Recorded.Add(message, Seen);
        if (message is NetMessageAggregate aggregate)
        {
            foreach (var child in aggregate.Messages)
                if (child != null)
                    Record(child, respondsTo);
            return;
        }
        ObserveRunSkillImpact(
            message,
            respondsTo is > 0 && respondsTo == Volatile.Read(ref _lastRerollCommandNumber)
        );
        if (message is NetMessageCombatSim combatSim)
        {
            // Consume the one-use PvE opening so stale state can never be attributed to another fight.
            var opening = _pendingPveOpening;
            _pendingPveOpening = null;
            if (opening != null && combatSim.Data != null)
            {
                BppPatchHost.Services.EventBus.Publish(
                    new RunMessageStreamFrameObserved
                    {
                        PveCombat = ExtractPveSummary(
                            opening.EncounterId,
                            opening.Day,
                            opening.Hour,
                            combatSim.Data
                        ),
                    }
                );
            }
            return;
        }
        if (message is NetMessageGameSim gameSim)
        {
            _pendingPveOpening = string.Equals(
                gameSim.Data?.CurrentState?.StateName.ToString(),
                MonsterCombatState,
                StringComparison.Ordinal
            )
                ? new PendingPveOpening(
                    gameSim.Data?.CurrentState?.CurrentEncounterId,
                    gameSim.Data?.Run is { } dayRun ? unchecked((int)dayRun.Day) : null,
                    gameSim.Data?.Run is { } hourRun ? unchecked((int)hourRun.Hour) : null
                )
                : null;
        }
        else if (message is NetMessageRunInitialized or NetMessageGameStateSync)
        {
            _pendingPveOpening = null;
        }
        else if (message is not NetMessageError)
        {
            return;
        }
        BppPatchHost.Services.EventBus.Publish(
            new RunMessageStreamFrameObserved
            {
                Message = MessagePackSerializer.Serialize(message, MessagePackConfig.Options),
                RespondsToCommand = respondsTo,
            }
        );
    }

    internal static PveCombatSummary ExtractPveSummary(
        string? encounterId,
        int? day,
        int? hour,
        CombatSim combat
    )
    {
        var frames = combat.Frames;
        var builder = new PveCombatSummaryBuilder(
            encounterId,
            day,
            hour,
            EnumNames.Get(combat.Winner),
            EnumNames.Get(combat.Loser),
            frames?.Count ?? 0
        );

        if (combat.OpponentHealthThresholdsForGold is { Count: > 0 } goldThresholds)
        {
            for (var i = 0; i < goldThresholds.Count; i++)
                builder.AddGoldThreshold(goldThresholds[i]);
        }

        if (combat.OpponentHealthThresholdsForXp is { Count: > 0 } xpThresholds)
        {
            for (var i = 0; i < xpThresholds.Count; i++)
                builder.AddXpThreshold(xpThresholds[i]);
        }

        if (combat.CardStats is { Count: > 0 } rawStats)
        {
            foreach (var entry in rawStats)
            {
                if (entry.Value is not { Count: > 0 })
                    continue;
                foreach (var stat in entry.Value)
                    builder.SetCardStat(entry.Key, EnumNames.Get(stat.Key), stat.Value);
            }
        }

        if (frames != null)
        {
            for (var f = 0; f < frames.Count; f++)
            {
                var frame = frames[f];
                if (frame == null)
                    continue;

                // Match CombatSimHandler frame order: CardUpdates -> Player/Opponent -> Events.
                FeedCardUpdates(builder, frame.CardUpdates);
                FeedPlayerUpdate(builder, f, isPlayer: true, frame.PlayerUpdates);
                FeedPlayerUpdate(builder, f, isPlayer: false, frame.OpponentUpdates);

                var events = frame.Events;
                if (events != null)
                {
                    for (var e = 0; e < events.Count; e++)
                    {
                        switch (events[e])
                        {
                            case CombatSimEventMonsterGoldReceived:
                                builder.RecordMonsterGoldReceived();
                                break;
                            case CombatSimEventMonsterXpReceived:
                                builder.RecordMonsterXpReceived();
                                break;
                            case CombatSimEventCardQuestUpdated questUpdated:
                                builder.RecordCardQuestUpdated(
                                    questUpdated.InstanceId,
                                    questUpdated.QuestGroupIndex,
                                    questUpdated.QuestEntryIndex,
                                    questUpdated.NewProgress
                                );
                                break;
                            case CombatSimEventCardQuestCompleted questCompleted:
                                builder.RecordCardQuestCompleted(
                                    questCompleted.InstanceId,
                                    questCompleted.QuestGroupIndex,
                                    questCompleted.QuestEntryIndex
                                );
                                break;
                            case CombatSimEventCardAttributeDeleted attributeDeleted:
                                builder.RecordCardAttributeDeleted(
                                    attributeDeleted.InstanceId.Value,
                                    PveCombatSummaryBuilder.CardAttribute(
                                        attributeDeleted.AttributeType
                                    )
                                );
                                break;
                        }
                    }
                }
            }
        }

        return builder.Build();
    }

    private static void FeedPlayerUpdate(
        PveCombatSummaryBuilder builder,
        int frameIndex,
        bool isPlayer,
        CombatSimPlayerUpdate? update
    )
    {
        if (update == null)
            return;

        var adjustments = update.HealthAdjustments;
        if (adjustments != null)
        {
            for (var i = 0; i < adjustments.Count; i++)
            {
                var adjustment = adjustments[i];
                if (adjustment == null)
                    continue;
                builder.RecordHealthAdjustment(
                    frameIndex,
                    isPlayer,
                    EnumNames.Get(adjustment.DamageType),
                    EnumNames.Get(adjustment.AttributeChanged),
                    adjustment.Amount
                );
            }
        }

        var attributes = update.Attributes;
        if (attributes != null)
        {
            foreach (var entry in attributes)
            {
                var attribute = entry.Value;
                if (
                    attribute == null
                    || PveCombatSummaryBuilder.PlayerAttribute(attribute.AttributeType, isPlayer)
                        is not { } name
                )
                    continue;
                builder.RecordPlayerAttributeUpdate(
                    frameIndex,
                    isPlayer,
                    name,
                    attribute.PreviousValue,
                    attribute.CurrentValue
                );
            }
        }
    }

    private static void FeedCardUpdates(
        PveCombatSummaryBuilder builder,
        Dictionary<InstanceId, CombatSimCardUpdate>? cardUpdates
    )
    {
        if (cardUpdates == null)
            return;

        foreach (var entry in cardUpdates)
        {
            var cardUpdate = entry.Value;
            var attributes = cardUpdate?.Attributes;
            if (attributes == null)
                continue;

            var instanceId = string.IsNullOrEmpty(cardUpdate!.CardInstanceId.Value)
                ? entry.Key.Value
                : cardUpdate.CardInstanceId.Value;
            if (string.IsNullOrEmpty(instanceId))
                continue;

            foreach (var attrEntry in attributes)
            {
                var attribute = attrEntry.Value;
                if (
                    attribute == null
                    || PveCombatSummaryBuilder.CardAttribute(attribute.AttributeType)
                        is not { } name
                )
                    continue;
                builder.RecordCardAttributeUpdate(instanceId, name, attribute.CurrentValue);
            }
        }
    }
}
