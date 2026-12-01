#nullable enable
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Storage.RunLog;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.RunLogging;

// The caller serializes access. Buffer early frames because their command or reconnect message can arrive
// before the run start event they must follow.
internal sealed class RunMessageStreamWriter
{
    // Bound the pending buffer so a client that never starts a run cannot grow it indefinitely.
    private const int MaxHeldFrames = 4096;

    private readonly List<(RunMessageStreamFrameObserved Frame, DateTimeOffset At)> _held = new();
    private readonly Dictionary<int, long> _commandSeqs = new();
    private string? _runId;

    internal void Observe(
        RunMessageStreamFrameObserved frame,
        RunLogSessionManager sessions,
        DateTimeOffset now
    )
    {
        if (frame.StartsRun)
        {
            _held.Clear();
            _commandSeqs.Clear();
            _runId = null;
        }
        if (
            _runId != null
            && string.Equals(sessions.ActiveSession?.RunId, _runId, StringComparison.Ordinal)
        )
        {
            Append(frame, now, sessions);
            return;
        }
        if (_held.Count < MaxHeldFrames)
            _held.Add((frame, now));
    }

    internal void Attach(string runId, RunLogSessionManager sessions)
    {
        _runId = runId;
        foreach (var (frame, at) in _held)
            Append(frame, at, sessions);
        _held.Clear();
    }

    private void Append(
        RunMessageStreamFrameObserved frame,
        DateTimeOffset at,
        RunLogSessionManager sessions
    )
    {
        if (frame.Message != null)
        {
            sessions.AppendEvent(
                new RunLogEvent
                {
                    Kind = RunMessageStreamKinds.Message,
                    Ts = at,
                    Message = Convert.ToBase64String(frame.Message),
                    RespondsToSeq =
                        frame.RespondsToCommand is { } number
                        && _commandSeqs.TryGetValue(number, out var seq)
                            ? seq
                            : null,
                }
            );
            return;
        }
        if (frame.PveCombat is { } pve)
        {
            sessions.AppendEvent(
                new RunLogEvent
                {
                    Kind = "pve_combat_recorded",
                    Ts = at,
                    Day = pve.Day,
                    Hour = pve.Hour,
                    EncounterId = pve.EncounterId,
                    CombatKind = "Combat",
                    Winner = pve.Winner,
                    Loser = pve.Loser,
                    FrameCount = pve.FrameCount,
                    DurationMs = checked(pve.FrameCount * 50),
                    OpponentHealthThresholdsForGold = pve.OpponentHealthThresholdsForGold
                        is { Count: > 0 }
                        ? pve.OpponentHealthThresholdsForGold
                        : null,
                    OpponentHealthThresholdsForXp = pve.OpponentHealthThresholdsForXp
                        is { Count: > 0 }
                        ? pve.OpponentHealthThresholdsForXp
                        : null,
                    GoldThresholdsHit = pve.GoldThresholdsHit,
                    XpThresholdsHit = pve.XpThresholdsHit,
                    CardStats = pve.CardStats is { Count: > 0 } ? pve.CardStats : null,
                    PlayerHealthStart = pve.PlayerHealthStart,
                    PlayerHealthEnd = pve.PlayerHealthEnd,
                    PlayerHealthMin = pve.PlayerHealthMin,
                    OpponentHealthStart = pve.OpponentHealthStart,
                    OpponentHealthEnd = pve.OpponentHealthEnd,
                    OpponentHealthMin = pve.OpponentHealthMin,
                    PlayerDamageTakenAfter30s = pve.PlayerDamageTakenAfter30s,
                    OpponentDamageTakenAfter30s = pve.OpponentDamageTakenAfter30s,
                    PlayerAttributeChanges = pve.PlayerAttributeChanges is { Count: > 0 }
                        ? pve.PlayerAttributeChanges
                        : null,
                    CardQuestChanges = pve.CardQuestChanges is { Count: > 0 } questChanges
                        ? MapCardQuestChanges(questChanges)
                        : null,
                    CardAttributeChanges = pve.CardAttributeChanges is { Count: > 0 }
                        ? pve.CardAttributeChanges
                        : null,
                }
            );
            return;
        }
        if (frame.Command == null)
            return;
        var entry = sessions.AppendEvent(
            new RunLogEvent
            {
                Kind = RunMessageStreamKinds.Command,
                Ts = at,
                Command = frame.Command,
                CommandArgs = string.IsNullOrEmpty(frame.CommandArgsJson)
                    ? null
                    : JObject.Parse(frame.CommandArgsJson),
            }
        );
        if (frame.CommandNumber is { } commandNumber && entry != null)
            _commandSeqs[commandNumber] = entry.Seq;
    }

    private static List<RunLogCardQuestChange> MapCardQuestChanges(
        List<PveCardQuestChange> questChanges
    )
    {
        var mapped = new List<RunLogCardQuestChange>(questChanges.Count);
        foreach (var change in questChanges)
        {
            mapped.Add(
                new RunLogCardQuestChange
                {
                    InstanceId = change.InstanceId,
                    QuestGroupIndex = change.QuestGroupIndex,
                    QuestEntryIndex = change.QuestEntryIndex,
                    Progress = change.Progress,
                    Completed = change.Completed,
                }
            );
        }
        return mapped;
    }
}
