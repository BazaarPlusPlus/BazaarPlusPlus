#nullable enable
using System.Text.RegularExpressions;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Game.PvpBattles.Persistence;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.ModApi.Bundle;
using BazaarPlusPlus.Storage.RunLog;
using BazaarPlusPlus.Storage.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.BundlePipeline;

public sealed class RunPayloadComposer
{
    private const string ItemCardType = "Item";
    private const string SkillCardType = "Skill";
    private static readonly Regex Identifier = new(
        "^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$",
        RegexOptions.CultureInvariant
    );
    private readonly RunLogBundleSource _runs;
    private readonly PvpBattleSqliteStore _battles;
    private readonly CombatReplayPayloadStore _replayStore;
    private readonly IPvpBattleEvidenceBinding _evidence;
    private readonly string? _bundlerVersion;
    private readonly string? _platform;

    public RunPayloadComposer(
        string databasePath,
        string replayRoot,
        IPvpBattleEvidenceBinding evidence,
        SqliteOpenOptions databaseOptions,
        string? bundlerVersion = null,
        string? platform = null
    )
    {
        _runs = new RunLogBundleSource(databasePath, databaseOptions);
        _battles = new PvpBattleSqliteStore(databasePath, databaseOptions);
        _replayStore = new CombatReplayPayloadStore(replayRoot);
        _evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        _bundlerVersion = Limit(bundlerVersion);
        _platform = Limit(platform);
    }

    public string ResolvePlayerAccountId(string runId, string? frozenAccountId)
    {
        var frozen = NormalizeIdentifier(frozenAccountId);
        if (frozen != null)
            return frozen;
        var candidates = _battles
            .ListByRunId(runId)
            .Select(battle => NormalizeIdentifier(battle.Participants.PlayerAccountId))
            .Where(value => value != null)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return candidates.Count switch
        {
            1 => candidates[0]!,
            0 => throw new BundleCompositionException("player_account_id_missing"),
            _ => throw new BundleCompositionException("player_account_id_conflict"),
        };
    }

    public RunPayloadComposition Compose(string runId, string playerAccountId)
    {
        var events = _runs.ReadEvents(runId);
        var stream = events
            .Where(stored => RunMessageStreamKinds.Contains(stored.Kind))
            .Select(MapStreamFrame)
            .ToList();
        var payload = new RunPayloadV6
        {
            RunId = runId,
            PlayerAccountId = playerAccountId,
            Run = ReadRunFacts(runId, events),
            Events = events
                .Where(stored => !RunMessageStreamKinds.Contains(stored.Kind))
                .Select(MapEvent)
                .ToList(),
            MessageStream = stream.Count == 0 ? null : stream,
        };
        var manifests = _battles
            .ListByRunId(runId)
            .OrderBy(battle => battle.RecordedAtUtc)
            .ThenBy(battle => battle.BattleId, StringComparer.Ordinal)
            .ToList();
        var finalBattleId =
            payload.Run.Status == "completed" ? manifests.LastOrDefault()?.BattleId : null;
        var replayFailures = new List<ReplayLoadFailure>();
        foreach (var manifest in manifests)
        {
            var battle = MapBattle(manifest, finalBattleId, replayFailures);
            payload.Battles.Add(battle);
            if (RunBundleV6Contract.IsReplayable(battle))
                payload.ReplayableBattleIds.Add(battle.BattleId);
            else
                payload.Degradation.ReplayOmittedBattleIds.Add(battle.BattleId);
        }

        var projections = BuildProjections(payload, playerAccountId);
        return new RunPayloadComposition(payload, projections, replayFailures);
    }

    // Encoding belongs to the payload-encode seal stage: a codec failure here is deterministic,
    // unlike a read failure while composing.
    public byte[] EncodeFinal(RunPayloadComposition composition, bool screenshotOmitted)
    {
        var encoded = ApplySizeBudget(composition.Payload, composition.Projections);
        if (composition.Payload.Degradation.ScreenshotOmitted == screenshotOmitted)
            return encoded;

        // Setting ScreenshotOmitted before budgeting can change which trims fit near the limit.
        composition.Payload.Degradation.ScreenshotOmitted = screenshotOmitted;
        return RunPayloadV6Codec.Encode(composition.Payload);
    }

    private RunFactsV6 ReadRunFacts(string runId, IReadOnlyList<RunLogStoredEvent> events)
    {
        var run =
            _runs.TryReadEndedRun(runId)
            ?? throw new BundleCompositionException("source_run_missing");
        var started = RunStartedEventBody(events);
        return new RunFactsV6
        {
            Hero = run.Hero,
            GameMode = run.GameMode,
            Seed = null,
            StartedAtMs = run.StartedAtMs,
            EndedAtMs = run.EndedAtMs,
            Status = run.Status,
            Day = NonNegative(run.Day),
            Hour = NonNegative(run.Hour),
            Victories = NonNegative(run.Victories),
            Losses = NonNegative(run.Losses),
            PlayerRank = Limit(run.PlayerRank),
            PlayerRating = NonNegative(run.PlayerRating),
            PlayerPeakRating = NonNegative(run.PlayerPeakRating),
            FinalPlayerRank = Limit(run.FinalPlayerRank),
            FinalPlayerRating = NonNegative(run.FinalPlayerRating),
            FinalPlayerPeakRating = NonNegative(run.FinalPlayerPeakRating),
            FinalPlayerRatingDelta = run.FinalPlayerRatingDelta,
            MaxHealth = NonNegative(run.MaxHealth),
            Prestige = NonNegative(run.Prestige),
            Level = NonNegative(run.Level),
            Income = NonNegative(run.Income),
            Gold = NonNegative(run.Gold),
            BuildChannel = Limit(run.BuildChannel),
            ModVersion = Limit(run.ModVersion) ?? string.Empty,
            ServerBuildId = Limit(started?.Value<string>("server_build_id")),
            GameDataEtag = Limit(started?.Value<string>("game_data_etag")),
            BundlerVersion = _bundlerVersion,
            Platform = _platform,
        };
    }

    // Use untrimmed events for the starting version. A resumed Run may have a different version.
    private static JObject? RunStartedEventBody(IReadOnlyList<RunLogStoredEvent> events)
    {
        var started = events.FirstOrDefault(stored => stored.Kind == "run_started");
        return started == null ? null : LoadEventJson(started.PayloadJson);
    }

    private static RunEventV6 MapEvent(RunLogStoredEvent stored) =>
        new()
        {
            Seq = stored.Seq,
            TimestampMs = stored.TimestampMs,
            Kind = stored.Kind,
            PayloadJson = EventPayloadBody(stored.PayloadJson),
        };

    private static RunMessageFrameV6 MapStreamFrame(RunLogStoredEvent stored)
    {
        var body = LoadEventJson(stored.PayloadJson);
        var message = body.Value<string>("message");
        return new RunMessageFrameV6
        {
            Seq = stored.Seq,
            TimestampMs = stored.TimestampMs,
            Message = message == null ? null : Convert.FromBase64String(message),
            RespondsToSeq = body.Value<long?>("responds_to_seq"),
            Command = body.Value<string>("command"),
            CommandArgsJson = body["command_args"]?.ToString(Formatting.None),
        };
    }

    private RunBattleV6 MapBattle(
        PvpBattleRecord manifest,
        string? finalBattleId,
        List<ReplayLoadFailure> replayFailures
    )
    {
        BattleReplayV6? replay = null;
        var loaded = _replayStore.LoadDetailed(manifest.BattleId);
        if (loaded.Status == FileBackedPayloadLoadStatus.Unreadable)
            replayFailures.Add(new(manifest.BattleId, Unreadable: true, loaded.Exception));
        else if (loaded.Status == FileBackedPayloadLoadStatus.Invalid)
            replayFailures.Add(new(manifest.BattleId, Unreadable: false, loaded.Exception));
        else if (loaded.Status == FileBackedPayloadLoadStatus.Loaded && loaded.Payload != null)
        {
            try
            {
                _evidence.VerifyReplay(loaded.Payload);
                replay = new BattleReplayV6
                {
                    Version = loaded.Payload.Version,
                    SpawnMessageBytes = loaded.Payload.SpawnMessageBytes.ToArray(),
                    CombatMessageBytes = loaded.Payload.CombatMessageBytes.ToArray(),
                    DespawnMessageBytes = loaded.Payload.DespawnMessageBytes.ToArray(),
                    PlayerAttributes = loaded.Payload.PlayerAttributes,
                    PlayerStash = loaded.Payload.PlayerStash?.Select(MapCard).ToList(),
                    PlayerUnlockedHandSockets = loaded.Payload.PlayerUnlockedHandSockets,
                    PlayerUnlockedStashSockets = loaded.Payload.PlayerUnlockedStashSockets,
                };
            }
            catch (Exception ex)
            {
                replayFailures.Add(new(manifest.BattleId, Unreadable: false, ex));
            }
        }

        var playerHand = ReadCardSet(manifest.Snapshots?.PlayerHand);
        var playerSkills = ReadCardSet(manifest.Snapshots?.PlayerSkills);
        var opponentHand = ReadCardSet(manifest.Snapshots?.OpponentHand);
        var opponentSkills = ReadCardSet(manifest.Snapshots?.OpponentSkills);
        return new RunBattleV6
        {
            BattleId = manifest.BattleId,
            Facts = new BattleFactsV6
            {
                RecordedAtMs = manifest.RecordedAtUtc.ToUnixTimeMilliseconds(),
                Day = NonNegative(manifest.Day),
                Hour = NonNegative(manifest.Hour),
                EncounterId = Limit(manifest.EncounterId),
                CombatKind = NormalizeIdentifier(manifest.CombatKind) ?? "pvp",
                Result = NormalizeResult(manifest.Outcome.Result),
                WinnerCombatantId = Limit(manifest.Outcome.WinnerCombatantId),
                LoserCombatantId = Limit(manifest.Outcome.LoserCombatantId),
                IsFinalBattle = string.Equals(
                    manifest.BattleId,
                    finalBattleId,
                    StringComparison.Ordinal
                ),
            },
            Participants = new BattleParticipantsV6
            {
                Player = MapParticipant(manifest.Participants, playerHand, playerSkills, true),
                Opponent = MapParticipant(
                    manifest.Participants,
                    opponentHand,
                    opponentSkills,
                    player: false
                ),
            },
            Snapshots = new BattleCardSnapshotsV6
            {
                CardSets =
                [
                    MapCardSet("player_hand", playerHand),
                    MapCardSet("player_skills", playerSkills),
                    MapCardSet("opponent_hand", opponentHand),
                    MapCardSet("opponent_skills", opponentSkills),
                ],
            },
            Replay = replay,
        };
    }

    private static PvpBattleCardSetDocument ReadCardSet(string? document) =>
        document == null
            ? new PvpBattleCardSetDocument()
            : PvpBattleCardSetDocument.Deserialize(document);

    private BattleParticipantV6 MapParticipant(
        PvpBattleParticipants participants,
        PvpBattleCardSetDocument hand,
        PvpBattleCardSetDocument skills,
        bool player
    ) =>
        new()
        {
            AccountId = player ? participants.PlayerAccountId : participants.OpponentAccountId,
            DisplayName = Limit(player ? participants.PlayerName : participants.OpponentName),
            HeroName = Limit(player ? participants.PlayerHero : participants.OpponentHero),
            Rank = Limit(player ? participants.PlayerRank : participants.OpponentRank),
            Rating = NonNegative(player ? participants.PlayerRating : participants.OpponentRating),
            Level = NonNegative(player ? participants.PlayerLevel : participants.OpponentLevel),
            Prestige = NonNegative(
                player ? participants.PlayerPrestige : participants.OpponentPrestige
            ),
            Victories = NonNegative(
                player ? participants.PlayerVictories : participants.OpponentVictories
            ),
            Income = NonNegative(player ? participants.PlayerIncome : null),
            Gold = NonNegative(player ? participants.PlayerGold : null),
            HandItemCount = CountCards(hand, ItemCardType),
            SkillCount = CountCards(skills, SkillCardType),
        };

    // Count from the captured set before budgeting can drop it. A missing capture has an unknown count.
    private int? CountCards(PvpBattleCardSetDocument source, string cardType)
    {
        if (source.Status == PvpBattleCaptureStatus.Missing)
            return null;
        var type = _evidence.CardEnumValue(PvpCardEnum.CardType, cardType);
        return source.Items.Count(card =>
            _evidence.CardEnumValue(PvpCardEnum.CardType, card.Type) == type
        );
    }

    private BattleCardSetV6 MapCardSet(string label, PvpBattleCardSetDocument source) =>
        new()
        {
            Label = label,
            Status = source.Status.ToString(),
            Source = source.Source.ToString(),
            Items = source.Items.Select(MapCard).ToList(),
        };

    private BattleCardV6 MapCard(PvpBattleCardDocument source) =>
        new()
        {
            InstanceId = source.InstanceId,
            TemplateId = source.TemplateId,
            Type = _evidence.CardEnumValue(PvpCardEnum.CardType, source.Type),
            Size = _evidence.CardEnumValue(PvpCardEnum.CardSize, source.Size),
            Section =
                source.Section != null
                    ? _evidence.CardEnumValue(PvpCardEnum.InventorySection, source.Section)
                    : null,
            Socket =
                source.Socket != null
                    ? _evidence.CardEnumValue(PvpCardEnum.ContainerSocket, source.Socket)
                    : null,
            Name = Limit(source.Name),
            Tier = Limit(source.Tier),
            Enchant = Limit(source.Enchant),
            Tags = source.Tags.Select(tag => Limit(tag) ?? string.Empty).ToList(),
            Attributes = new Dictionary<string, int>(source.Attributes),
            HiddenTags = source.HiddenTags?.Select(tag => Limit(tag) ?? string.Empty).ToList(),
        };

    private static List<BundleBattleProjectionV6> BuildProjections(
        RunPayloadV6 payload,
        string playerAccountId
    ) =>
        payload
            .Battles.Where(RunBundleV6Contract.IsReplayable)
            .Where(battle => IsValidProjectionCandidate(battle, playerAccountId))
            .OrderByDescending(battle => battle.Facts.RecordedAtMs)
            .ThenByDescending(battle => battle.BattleId, StringComparer.Ordinal)
            .Take(BundleLimitsV6.MaxBattlesPerBundle)
            .Select(battle => MapProjection(battle, playerAccountId))
            .OrderBy(projection => projection.RecordedAtMs)
            .ThenBy(projection => projection.BattleId, StringComparer.Ordinal)
            .ToList();

    private static bool IsValidProjectionCandidate(RunBattleV6 battle, string playerAccountId) =>
        Identifier.IsMatch(battle.BattleId)
        && battle.Facts.RecordedAtMs >= 0
        && battle.Facts.Day is >= 0
        && battle.Facts.Hour is >= 0
        && NormalizeIdentifier(battle.Participants.Player.AccountId) == playerAccountId
        && NormalizeIdentifier(battle.Participants.Opponent.AccountId) != null
        && NormalizeIdentifier(battle.Facts.WinnerCombatantId) != null
        && NormalizeIdentifier(battle.Facts.LoserCombatantId) != null;

    private static BundleBattleProjectionV6 MapProjection(
        RunBattleV6 battle,
        string playerAccountId
    ) =>
        new()
        {
            BattleId = battle.BattleId,
            RecordedAtMs = battle.Facts.RecordedAtMs,
            Day = battle.Facts.Day!.Value,
            Hour = battle.Facts.Hour!.Value,
            EncounterId = Limit(battle.Facts.EncounterId),
            CombatKind = NormalizeIdentifier(battle.Facts.CombatKind) ?? "pvp",
            Result = NormalizeIdentifier(battle.Facts.Result) ?? "unknown",
            WinnerCombatantId = NormalizeIdentifier(battle.Facts.WinnerCombatantId)!,
            LoserCombatantId = NormalizeIdentifier(battle.Facts.LoserCombatantId)!,
            IsFinalBattle = battle.Facts.IsFinalBattle,
            Player = MapCombatant(battle.Participants.Player, playerAccountId),
            Opponent = MapCombatant(
                battle.Participants.Opponent,
                NormalizeIdentifier(battle.Participants.Opponent.AccountId)!
            ),
        };

    private static BundleCombatantProjectionV6 MapCombatant(
        BattleParticipantV6 participant,
        string accountId
    ) =>
        new()
        {
            AccountId = accountId,
            DisplayName = Limit(participant.DisplayName) ?? string.Empty,
            HeroId = null,
            HeroName = Limit(participant.HeroName),
            Rank = Limit(participant.Rank),
            Rating = NonNegativeLong(participant.Rating),
            Level = NonNegativeLong(participant.Level),
            Prestige = NonNegativeLong(participant.Prestige),
            Victories = NonNegativeLong(participant.Victories),
        };

    // A partial Run Message Stream cannot be followed, so budget it as one unit.
    // The search assumes each additional trim cannot increase the gzip size.
    private static byte[] ApplySizeBudget(
        RunPayloadV6 payload,
        List<BundleBattleProjectionV6> projections
    )
    {
        var encoded = RunPayloadV6Codec.Encode(payload);
        if (encoded.Length <= BundleLimitsV6.MaxRunBytes)
            return encoded;
        var projected = projections
            .Select(value => value.BattleId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var battle in payload.Battles.Where(value => !projected.Contains(value.BattleId)))
        {
            battle.Snapshots = null;
            battle.Replay = null;
            payload.ReplayableBattleIds.Remove(battle.BattleId);
            AddDegradation(payload, "non_projection_replay_trimmed", battle.BattleId);
        }
        encoded = RunPayloadV6Codec.Encode(payload);
        if (encoded.Length <= BundleLimitsV6.MaxRunBytes)
            return encoded;

        if (payload.MessageStream != null)
        {
            payload.MessageStream = null;
            payload.Degradation.Categories.Add("message_stream_omitted");
            encoded = RunPayloadV6Codec.Encode(payload);
            if (encoded.Length <= BundleLimitsV6.MaxRunBytes)
                return encoded;
        }

        if (projections.Count > 0)
        {
            var trim = new ProjectionTrim(payload, projections);
            var (count, trimmedBytes) = FewestFittingTrims(projections.Count, trim.Measure);
            trim.Apply(count);
            projections.RemoveRange(0, count);
            encoded = trimmedBytes;
        }
        var snapshotsDropped = false;
        foreach (
            var battle in payload.Battles.Where(value =>
                value.Snapshots != null && value.Replay == null
            )
        )
        {
            battle.Snapshots = null;
            snapshotsDropped = true;
        }
        if (snapshotsDropped)
            encoded = RunPayloadV6Codec.Encode(payload);
        if (encoded.Length <= BundleLimitsV6.MaxRunBytes)
            return encoded;

        var eventTrim = new EventTrim(payload);
        if (eventTrim.Trimmable > 0)
        {
            var (count, trimmedBytes) = FewestFittingTrims(eventTrim.Trimmable, eventTrim.Measure);
            eventTrim.Apply(count);
            encoded = trimmedBytes;
        }
        return encoded;
    }

    // measure(k) leaves the payload in its k-trim state. The caller restores the chosen count because it may differ from the final probe.
    private static (int Count, byte[] Bytes) FewestFittingTrims(
        int count,
        Func<int, byte[]> measure
    )
    {
        var over = 0;
        for (var probe = 1; ; probe = Math.Min(probe * 2, count))
        {
            var bytes = measure(probe);
            if (bytes.Length <= BundleLimitsV6.MaxRunBytes)
                return Bisect(over, probe, bytes, measure);
            if (probe == count)
                return (count, bytes);
            over = probe;
        }
    }

    private static (int Count, byte[] Bytes) Bisect(
        int over,
        int fits,
        byte[] fitsBytes,
        Func<int, byte[]> measure
    )
    {
        while (fits - over > 1)
        {
            var middle = over + (fits - over) / 2;
            var bytes = measure(middle);
            if (bytes.Length <= BundleLimitsV6.MaxRunBytes)
            {
                fits = middle;
                fitsBytes = bytes;
            }
            else
                over = middle;
        }
        return (fits, fitsBytes);
    }

    private sealed class ProjectionTrim
    {
        private readonly RunPayloadV6 _payload;
        private readonly RunBattleV6[] _battles;
        private readonly BattleCardSnapshotsV6?[] _snapshots;
        private readonly BattleReplayV6?[] _replays;
        private readonly List<string> _replayable;
        private readonly List<string> _categories;
        private readonly List<string> _omitted;

        internal ProjectionTrim(RunPayloadV6 payload, List<BundleBattleProjectionV6> projections)
        {
            _payload = payload;
            _battles = projections
                .Select(projection =>
                    payload.Battles.First(value => value.BattleId == projection.BattleId)
                )
                .ToArray();
            _snapshots = _battles.Select(battle => battle.Snapshots).ToArray();
            _replays = _battles.Select(battle => battle.Replay).ToArray();
            _replayable = [.. payload.ReplayableBattleIds];
            _categories = [.. payload.Degradation.Categories];
            _omitted = [.. payload.Degradation.ReplayOmittedBattleIds];
        }

        internal byte[] Measure(int count)
        {
            Apply(count);
            return RunPayloadV6Codec.Encode(_payload);
        }

        internal void Apply(int count)
        {
            for (var index = 0; index < _battles.Length; index++)
            {
                _battles[index].Snapshots = _snapshots[index];
                _battles[index].Replay = _replays[index];
            }
            Restore(_payload.ReplayableBattleIds, _replayable);
            Restore(_payload.Degradation.Categories, _categories);
            Restore(_payload.Degradation.ReplayOmittedBattleIds, _omitted);
            for (var index = 0; index < count; index++)
            {
                var battle = _battles[index];
                battle.Snapshots = null;
                battle.Replay = null;
                _payload.ReplayableBattleIds.Remove(battle.BattleId);
                AddDegradation(_payload, "projection_battle_trimmed", battle.BattleId);
            }
        }
    }

    private sealed class EventTrim
    {
        private readonly RunPayloadV6 _payload;
        private readonly List<RunEventV6> _events;
        private readonly List<string> _categories;
        private readonly int _omitted;

        internal EventTrim(RunPayloadV6 payload)
        {
            _payload = payload;
            _events = [.. payload.Events];
            _categories = [.. payload.Degradation.Categories];
            _omitted = payload.Degradation.EventsOmitted;
            Trimmable = _events.Count(value => !IsProtectedEvent(value.Kind));
        }

        internal int Trimmable { get; }

        internal byte[] Measure(int count)
        {
            Apply(count);
            return RunPayloadV6Codec.Encode(_payload);
        }

        internal void Apply(int count)
        {
            _payload.Events.Clear();
            var dropped = 0;
            foreach (var value in _events)
            {
                if (dropped < count && !IsProtectedEvent(value.Kind))
                {
                    dropped++;
                    continue;
                }
                _payload.Events.Add(value);
            }
            _payload.Degradation.EventsOmitted = _omitted + count;
            Restore(_payload.Degradation.Categories, _categories);
            if (count > 0 && !_payload.Degradation.Categories.Contains("events_trimmed"))
                _payload.Degradation.Categories.Add("events_trimmed");
        }
    }

    private static void Restore(List<string> target, List<string> original)
    {
        target.Clear();
        target.AddRange(original);
    }

    private static void AddDegradation(RunPayloadV6 payload, string category, string battleId)
    {
        if (!payload.Degradation.Categories.Contains(category))
            payload.Degradation.Categories.Add(category);
        if (!payload.Degradation.ReplayOmittedBattleIds.Contains(battleId))
            payload.Degradation.ReplayOmittedBattleIds.Add(battleId);
    }

    // Protect run lifecycle and resume version-anchor events from size-budget trimming.
    private static bool IsProtectedEvent(string kind) =>
        kind is "run_started" or "run_resumed" or "run_completed" or "run_abandoned";

    // Stored payload_json repeats the RunEventV6 envelope fields. Keep those fields solely in the wire envelope.
    private static readonly string[] EventEnvelopeKeys = ["run_id", "seq", "ts", "kind"];

    internal static string EventPayloadBody(string payloadJson)
    {
        var body = LoadEventJson(payloadJson);
        foreach (var key in EventEnvelopeKeys)
            body.Remove(key);
        return body.ToString(Formatting.None);
    }

    // Keep stored values as written so date and float parsing cannot reinterpret them.
    private static JObject LoadEventJson(string payloadJson)
    {
        using var reader = new JsonTextReader(new StringReader(payloadJson))
        {
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Decimal,
        };
        return JObject.Load(reader);
    }

    private static int? NonNegative(int? value) => value is >= 0 ? value : null;

    private static long? NonNegativeLong(int? value) => value is >= 0 ? value.Value : null;

    private static string? Limit(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var normalized = value.Trim();
        return normalized.Length <= 256 ? normalized : normalized[..256];
    }

    private static string? NormalizeIdentifier(string? value)
    {
        var normalized = value?.Trim();
        return normalized != null && Identifier.IsMatch(normalized) ? normalized : null;
    }

    private static string NormalizeResult(string? result) =>
        NormalizeIdentifier(result?.ToLowerInvariant()) ?? "unknown";
}
