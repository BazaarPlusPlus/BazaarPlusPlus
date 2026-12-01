#nullable enable
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Storage.RunLog;

public sealed class RunLogEvent
{
    public string RunId { get; set; } = string.Empty;

    public long Seq { get; set; }

    public DateTimeOffset Ts { get; set; }

    public string Kind { get; set; } = string.Empty;

    public int? Day { get; set; }

    public int? Hour { get; set; }

    public string? Hero { get; set; }

    public string? GameMode { get; set; }

    public int? Victories { get; set; }

    public int? Losses { get; set; }

    public string? State { get; set; }

    public string? EncounterId { get; set; }

    public string? CombatKind { get; set; }

    public string? BattleId { get; set; }

    public string? OpponentName { get; set; }

    // Present on run_started and run_resumed. This build ID comes from the game server.
    public string? ServerBuildId { get; set; }

    // Present on run_started and run_resumed. The ETag identifies the loaded GameData.db.
    public string? GameDataEtag { get; set; }

    // Present on stream_message. The game's raw MessagePack is stored in base64.
    public string? Message { get; set; }

    // Present on stream_message when it came from a recorded stream_command response.
    public long? RespondsToSeq { get; set; }

    // Present on stream_command.
    public string? Command { get; set; }

    // Present on stream_command. Arguments are keyed by parameter name.
    public JObject? CommandArgs { get; set; }

    // Present on pve_combat_recorded.
    public string? Winner { get; set; }

    public string? Loser { get; set; }

    public int? FrameCount { get; set; }

    public int? DurationMs { get; set; }

    public List<float>? OpponentHealthThresholdsForGold { get; set; }

    public List<float>? OpponentHealthThresholdsForXp { get; set; }

    public int? GoldThresholdsHit { get; set; }

    public int? XpThresholdsHit { get; set; }

    public Dictionary<string, Dictionary<string, int>>? CardStats { get; set; }

    public int? PlayerHealthStart { get; set; }

    public int? PlayerHealthEnd { get; set; }

    public int? PlayerHealthMin { get; set; }

    public int? OpponentHealthStart { get; set; }

    public int? OpponentHealthEnd { get; set; }

    public int? OpponentHealthMin { get; set; }

    // SnakeCaseNamingStrategy omits the underscore before digits, so pin the contract key explicitly.
    [JsonProperty("player_damage_taken_after_30s")]
    public int? PlayerDamageTakenAfter30s { get; set; }

    [JsonProperty("opponent_damage_taken_after_30s")]
    public int? OpponentDamageTakenAfter30s { get; set; }

    public Dictionary<string, int>? PlayerAttributeChanges { get; set; }

    public List<RunLogCardQuestChange>? CardQuestChanges { get; set; }

    public Dictionary<string, Dictionary<string, int>>? CardAttributeChanges { get; set; }
}

public sealed class RunLogCardQuestChange
{
    public string InstanceId { get; set; } = string.Empty;

    public int QuestGroupIndex { get; set; }

    public int QuestEntryIndex { get; set; }

    public int? Progress { get; set; }

    public bool Completed { get; set; }
}
