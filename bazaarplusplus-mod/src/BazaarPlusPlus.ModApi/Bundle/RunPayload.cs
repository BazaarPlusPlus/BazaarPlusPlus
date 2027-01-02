#nullable enable
using MessagePack;

namespace BazaarPlusPlus.ModApi.Bundle;

[MessagePackObject]
public sealed class RunPayload
{
    [Key(0)]
    public int PayloadFormatVersion { get; set; } = BundleLimits.RunFormatVersion;

    [Key(1)]
    public string RunId { get; set; } = string.Empty;

    [Key(2)]
    public string PlayerAccountId { get; set; } = string.Empty;

    [Key(3)]
    public RunFacts Run { get; set; } = new();

    [Key(4)]
    public List<RunEvent> Events { get; set; } = new();

    [Key(5)]
    public List<RunBattle> Battles { get; set; } = new();

    [Key(6)]
    public List<string> ReplayableBattleIds { get; set; } = new();

    [Key(7)]
    public PayloadDegradation Degradation { get; set; } = new();

    [Key(8)]
    public List<RunMessageFrame>? MessageStream { get; set; }
}

[MessagePackObject]
public sealed class RunFacts
{
    [Key(0)]
    public string Hero { get; set; } = string.Empty;

    [Key(1)]
    public string GameMode { get; set; } = string.Empty;

    [Key(2)]
    public int? Seed { get; set; }

    [Key(3)]
    public long StartedAtMs { get; set; }

    [Key(4)]
    public long? EndedAtMs { get; set; }

    [Key(5)]
    public string Status { get; set; } = string.Empty;

    [Key(6)]
    public int? Day { get; set; }

    [Key(7)]
    public int? Hour { get; set; }

    [Key(8)]
    public int? Victories { get; set; }

    [Key(9)]
    public int? Losses { get; set; }

    [Key(10)]
    public string? PlayerRank { get; set; }

    [Key(11)]
    public int? PlayerRating { get; set; }

    [Key(12)]
    public string? FinalPlayerRank { get; set; }

    [Key(13)]
    public int? FinalPlayerRating { get; set; }

    [Key(14)]
    public int? FinalPlayerRatingDelta { get; set; }

    [Key(15)]
    public int? MaxHealth { get; set; }

    [Key(16)]
    public int? Prestige { get; set; }

    [Key(17)]
    public int? Level { get; set; }

    [Key(18)]
    public int? Income { get; set; }

    [Key(19)]
    public int? Gold { get; set; }

    [Key(20)]
    public string? BuildChannel { get; set; }

    [Key(21)]
    public string ModVersion { get; set; } = string.Empty;

    [Key(22)]
    public string? ServerBuildId { get; set; }

    [Key(23)]
    public string? GameDataEtag { get; set; }

    [Key(24)]
    public string? BundlerVersion { get; set; }

    [Key(25)]
    public string? Platform { get; set; }

    [Key(26)]
    public int? PlayerPeakRating { get; set; }

    [Key(27)]
    public int? FinalPlayerPeakRating { get; set; }
}

[MessagePackObject]
public sealed class RunEvent
{
    [Key(0)]
    public long Seq { get; set; }

    [Key(1)]
    public long TimestampMs { get; set; }

    [Key(2)]
    public string Kind { get; set; } = string.Empty;

    [Key(3)]
    public string PayloadJson { get; set; } = string.Empty;
}

/// <summary>Exactly one of <see cref="Message"/> and <see cref="Command"/> is set.</summary>
[MessagePackObject]
public sealed class RunMessageFrame
{
    [Key(0)]
    public long Seq { get; set; }

    [Key(1)]
    public long TimestampMs { get; set; }

    [Key(2)]
    public byte[]? Message { get; set; }

    [Key(3)]
    public long? RespondsToSeq { get; set; }

    [Key(4)]
    public string? Command { get; set; }

    [Key(5)]
    public string? CommandArgsJson { get; set; }
}

[MessagePackObject]
public sealed class RunBattle
{
    [Key(0)]
    public string BattleId { get; set; } = string.Empty;

    [Key(1)]
    public BattleFacts Facts { get; set; } = new();

    [Key(2)]
    public BattleParticipants Participants { get; set; } = new();

    [Key(3)]
    public BattleCardSnapshots? Snapshots { get; set; }

    [Key(4)]
    public BattleReplay? Replay { get; set; }
}

[MessagePackObject]
public sealed class BattleFacts
{
    [Key(0)]
    public long RecordedAtMs { get; set; }

    [Key(1)]
    public int? Day { get; set; }

    [Key(2)]
    public int? Hour { get; set; }

    [Key(3)]
    public string? EncounterId { get; set; }

    [Key(4)]
    public string CombatKind { get; set; } = string.Empty;

    [Key(5)]
    public string? Result { get; set; }

    [Key(6)]
    public string? WinnerCombatantId { get; set; }

    [Key(7)]
    public string? LoserCombatantId { get; set; }

    [Key(8)]
    public bool IsFinalBattle { get; set; }
}

[MessagePackObject]
public sealed class BattleParticipants
{
    [Key(0)]
    public BattleParticipant Player { get; set; } = new();

    [Key(1)]
    public BattleParticipant Opponent { get; set; } = new();
}

[MessagePackObject]
public sealed class BattleParticipant
{
    [Key(0)]
    public string? AccountId { get; set; }

    [Key(1)]
    public string? DisplayName { get; set; }

    [Key(2)]
    public string? HeroName { get; set; }

    [Key(3)]
    public string? Rank { get; set; }

    [Key(4)]
    public int? Rating { get; set; }

    [Key(5)]
    public int? Level { get; set; }

    [Key(6)]
    public int? Prestige { get; set; }

    [Key(7)]
    public int? Victories { get; set; }

    [Key(8)]
    public int? Income { get; set; }

    [Key(9)]
    public int? Gold { get; set; }

    [Key(10)]
    public int? HandItemCount { get; set; }

    [Key(11)]
    public int? SkillCount { get; set; }
}

[MessagePackObject]
public sealed class BattleCardSnapshots
{
    [Key(0)]
    public List<BattleCardSet> CardSets { get; set; } = new();
}

[MessagePackObject]
public sealed class BattleCardSet
{
    [Key(0)]
    public string Label { get; set; } = string.Empty;

    [Key(1)]
    public string? Status { get; set; }

    [Key(2)]
    public string? Source { get; set; }

    [Key(3)]
    public List<BattleCard> Items { get; set; } = new();
}

[MessagePackObject]
public sealed class BattleCard
{
    [Key(0)]
    public string InstanceId { get; set; } = string.Empty;

    [Key(1)]
    public string TemplateId { get; set; } = string.Empty;

    [Key(2)]
    public int Type { get; set; }

    [Key(3)]
    public int Size { get; set; }

    [Key(4)]
    public int? Section { get; set; }

    [Key(5)]
    public int? Socket { get; set; }

    [Key(6)]
    public string? Name { get; set; }

    [Key(7)]
    public string? Tier { get; set; }

    [Key(8)]
    public string? Enchant { get; set; }

    [Key(9)]
    public List<string> Tags { get; set; } = new();

    [Key(10)]
    public Dictionary<string, int> Attributes { get; set; } = new();

    [Key(11)]
    public List<string>? HiddenTags { get; set; }
}

[MessagePackObject]
public sealed class BattleReplay
{
    [Key(0)]
    public int Version { get; set; } = 1;

    [Key(1)]
    public byte[] SpawnMessageBytes { get; set; } = Array.Empty<byte>();

    [Key(2)]
    public byte[] CombatMessageBytes { get; set; } = Array.Empty<byte>();

    [Key(3)]
    public byte[] DespawnMessageBytes { get; set; } = Array.Empty<byte>();

    [Key(4)]
    public Dictionary<string, int>? PlayerAttributes { get; set; }

    [Key(5)]
    public List<BattleCard>? PlayerStash { get; set; }

    [Key(6)]
    public int? PlayerUnlockedHandSockets { get; set; }

    [Key(7)]
    public int? PlayerUnlockedStashSockets { get; set; }
}

[MessagePackObject]
public sealed class PayloadDegradation
{
    [Key(0)]
    public List<string> Categories { get; set; } = new();

    [Key(1)]
    public List<string> ReplayOmittedBattleIds { get; set; } = new();

    [Key(2)]
    public int EventsOmitted { get; set; }

    [Key(3)]
    public bool ScreenshotOmitted { get; set; }
}
