using System.Globalization;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Storage.RunLog;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

namespace BazaarPlusPlus.Game.FullRunReplay;

public static class FullRunReplayTimelineBuilder
{
    private sealed class Group(FullRunStreamEventRecord? command)
    {
        public FullRunStreamEventRecord? Command { get; } = command;
        public List<FullRunReplayMessageFrame> Frames { get; } = new();
    }

    public static FullRunReplayTimeline Build(
        FullRunReplayRecord run,
        Func<byte[], FullRunMessageMetadata>? inspectMessage = null
    ) => BuildAsync(run, inspectMessage, null, default).GetAwaiter().GetResult();

    internal static async Task<FullRunReplayTimeline> BuildAsync(
        FullRunReplayRecord run,
        Func<byte[], FullRunMessageMetadata>? inspectMessage,
        Func<CancellationToken, Task>? yieldFrame,
        CancellationToken ct
    )
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        async Task YieldAsync()
        {
            await yieldFrame!(ct);
            ct.ThrowIfCancellationRequested();
            timer.Restart();
        }
        var pveCombatFrames = new List<(long Seq, byte[] Bytes)>();
        var groups = await GroupFrames(
            run.Events,
            inspectMessage,
            pveCombatFrames,
            ct,
            () => yieldFrame != null && timer.ElapsedMilliseconds >= 10,
            YieldAsync
        );
        var steps = new List<FullRunReplayStep>();
        int? day = null,
            hour = null;
        string? state = null;
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (yieldFrame != null && timer.ElapsedMilliseconds >= 10)
                await YieldAsync();
            var before = state;
            var command = group.Command;
            var args = ParseObject(command?.CommandArgsJson);
            var transition = false;
            var kind = steps.Count == 0 ? Setup : CommandKind(command?.Command);
            foreach (var frame in group.Frames)
            {
                var meta = frame.Metadata;
                day = meta.Day ?? day;
                hour = meta.Hour ?? hour;
                var changed =
                    meta.HasStateTransition || (meta.StateName != null && meta.StateName != state);
                transition |= changed;
                state = meta.StateName ?? state;
                if (changed && steps.Count > 0)
                    kind = state switch
                    {
                        "Combat" => PveCombat,
                        "PVPCombat" => PvpCombat,
                        "EndRunVictory" or "EndRunDefeat" => EndRun,
                        _ => kind,
                    };
            }
            var step = new FullRunReplayStep(
                steps.Count,
                day,
                hour,
                state,
                kind,
                command?.Command,
                command?.CommandArgsJson,
                Scalar(args, "id") ?? Scalar(args, "instanceId") ?? Scalar(args, "cardId"),
                Scalar(args, "targetSection"),
                group.Frames.AsReadOnly(),
                transition
            )
            {
                StateBefore = before,
            };
            if (
                step.Kind == MoveItem
                && !transition
                && steps.LastOrDefault() is { Kind: MoveItem, HasStateTransition: false } previous
                && (previous.Day, previous.Hour, previous.StateName) == (day, hour, state)
            )
            {
                steps[previous.Index] = previous with
                {
                    ActionCount = previous.ActionCount + 1,
                    Messages = previous
                        .Messages.Concat(step.Messages)
                        .OrderBy(m => m.Seq)
                        .ToList()
                        .AsReadOnly(),
                };
            }
            else
                steps.Add(step);
        }
        AttachPve(steps, run.Events, pveCombatFrames, run.RunId);
        AttachPvp(steps, run.Battles);
        return new(run, steps.AsReadOnly());
    }

    private static async Task<List<Group>> GroupFrames(
        IReadOnlyList<FullRunStreamEventRecord> events,
        Func<byte[], FullRunMessageMetadata>? inspect,
        List<(long Seq, byte[] Bytes)> pveCombatFrames,
        CancellationToken ct,
        Func<bool> due,
        Func<Task> yieldFrame
    )
    {
        var setup = new Group(null);
        var groups = new List<Group> { setup };
        var commands = new Dictionary<long, Group>();
        Group? current = setup;
        foreach (var row in events)
        {
            ct.ThrowIfCancellationRequested();
            if (due())
                await yieldFrame();
            if (row.Kind == RunMessageStreamKinds.Command)
            {
                current = new Group(row);
                if (
                    row.Command is "SendInitializeRun" or "ReestablishSession"
                    && groups.Count == 1
                    && setup.Frames.Count == 0
                )
                    groups[0] = setup = current;
                else
                    groups.Add(current);
                commands[row.CommandNumber ?? row.Seq] = current;
            }
            else if (
                row.Kind == RunMessageStreamKinds.Message
                && row.MessageBytes is { Length: > 0 } bytes
            )
            {
                var metadata = inspect?.Invoke(bytes) ?? default;
                if (metadata.MessageKind == FullRunMessageKind.CombatSim)
                {
                    pveCombatFrames.Add((row.Seq, bytes));
                    current = null;
                    continue;
                }
                var owner = current;
                if (row.RespondsToCommand is long number)
                    commands.TryGetValue(number, out owner);
                if (owner == null)
                {
                    owner = new Group(null);
                    groups.Add(owner);
                }
                owner.Frames.Add(new(row.Seq, bytes, metadata));
                // An aggregate can tag both opening and closing sims with the same reply.
                // Stop at the opening so the host can hand off combat before applying the close.
                if (
                    (owner == setup && metadata.MessageKind == FullRunMessageKind.GameSim)
                    || metadata.StateName is "Combat" or "PVPCombat"
                )
                {
                    if (owner.Command is { } command)
                        commands.Remove(command.CommandNumber ?? command.Seq);
                    if (current == owner)
                        current = null;
                }
            }
            else if (row.Kind == "pve_combat_recorded")
                current = null;
        }
        if (groups.Count > 1 && setup.Command == null && setup.Frames.Count == 0)
            groups.RemoveAt(0);
        return groups;
    }

    private static void AttachPve(
        List<FullRunReplayStep> steps,
        IReadOnlyList<FullRunStreamEventRecord> events,
        List<(long Seq, byte[] Bytes)> pveCombatFrames,
        string runId
    )
    {
        var encounters = new Dictionary<int, string?>();
        foreach (var row in events)
        {
            if (row.Kind != "pve_combat_recorded" || ParseObject(row.PayloadJson) is not { } body)
                continue;
            var summary = new FullRunPveSummary(
                Number(body, "day"),
                Number(body, "hour"),
                Scalar(body, "winner"),
                Number(body, "frame_count") ?? 0
            );
            var candidates = steps.Where(s =>
                s.Kind == PveCombat && s.PveSummary == null && s.Messages.Any(m => m.Seq < row.Seq)
            );
            var target =
                candidates.LastOrDefault(s => s.Day == summary.Day && s.Hour == summary.Hour)
                ?? candidates.LastOrDefault();
            if (target != null)
            {
                steps[target.Index] = target with { PveSummary = summary };
                encounters[target.Index] = Scalar(body, "encounter_id");
            }
        }

        if (pveCombatFrames.Count == 0)
            return;
        var pveIndex = 0;
        for (var i = 0; i + 1 < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Kind != PveCombat)
                continue;
            pveIndex++;
            var opening = step.Messages;
            var next = i + 1;
            while (
                next < steps.Count
                && steps[next]
                    .Messages.All(m =>
                        m.Metadata.MessageKind
                            is FullRunMessageKind.Error
                                or FullRunMessageKind.Unknown
                    )
            )
                next++;
            if (next == steps.Count || steps[next].Kind is PveCombat or PvpCombat)
                continue;
            var closing = steps[next].Messages;
            if (
                opening.LastOrDefault(m => m.Metadata.MessageKind == FullRunMessageKind.GameSim)
                    is not { } spawn
                || closing.FirstOrDefault(m => m.Metadata.MessageKind == FullRunMessageKind.GameSim)
                    is not { } despawn
            )
                continue;
            var combat = pveCombatFrames.Find(f =>
                opening[^1].Seq < f.Seq && f.Seq < closing[0].Seq
            );
            if (combat.Bytes == null)
                continue;
            steps[i] = step with
            {
                PveBattle = new(
                    $"{runId}-pve{pveIndex:D2}",
                    step.Day,
                    step.Hour,
                    spawn.Metadata.EncounterId ?? encounters.GetValueOrDefault(i),
                    step.PveSummary?.Winner,
                    step.PveSummary?.FrameCount ?? 0,
                    spawn.Bytes,
                    combat.Bytes,
                    despawn.Bytes
                ),
            };
        }
    }

    private static void AttachPvp(
        List<FullRunReplayStep> steps,
        IReadOnlyList<FullRunPvpBattleRecord> battles
    )
    {
        var remaining = battles.ToList();
        // Reserve exact slots first, then same-day battles. Only unknown days permit
        // sequential fallback so an incomplete archive cannot shift all later fights.
        Match((s, b) => s.Day == b.Day && s.Hour == b.Hour);
        Match((s, b) => s.Day.HasValue && s.Day == b.Day);
        Match((s, b) => !s.Day.HasValue || !b.Day.HasValue);

        void Match(Func<FullRunReplayStep, FullRunPvpBattleRecord, bool> matches)
        {
            for (int i = 0; i < steps.Count && remaining.Count > 0; i++)
            {
                var step = steps[i];
                if (step.Kind != PvpCombat || step.PvpBattle != null)
                    continue;
                var index = remaining.FindIndex(b => matches(step, b));
                if (index < 0)
                    continue;
                var battle = remaining[index];
                remaining.RemoveAt(index);
                steps[i] = step with
                {
                    PvpBattle = new(
                        battle.BattleId,
                        battle.Day,
                        battle.Hour,
                        battle.OpponentName,
                        battle.OpponentHero,
                        battle.Result,
                        battle.LocalPayloadState == "ready"
                    ),
                };
            }
        }
    }

    private static JObject? ParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JObject.Parse(json!);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Scalar(JObject? obj, string key) =>
        obj?[key] is JValue { Value: not null } value
            ? value.ToString(CultureInfo.InvariantCulture)
            : null;

    private static int? Number(JObject obj, string key) =>
        int.TryParse(
            Scalar(obj, key),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : null;

    private static FullRunReplayStepKind CommandKind(string? command) =>
        command switch
        {
            "SendSelectEncounter" => SelectEncounter,
            "SendSelectItem" => SelectItem,
            "SendSelectSkill" => SelectSkill,
            "SendMoveItem" => MoveItem,
            "SendSellCard" => SellCard,
            "SendReRollSelection" => Reroll,
            "SendCommitToPedestal" => CommitToPedestal,
            "SendExitCurrentState" => ExitState,
            "SendAbandonRun" => AbandonRun,
            _ => ServerUpdate,
        };
}
