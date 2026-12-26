namespace BazaarPlusPlus.Game.HistoryPanel.Data;

public sealed record FullRunReplayRecord(
    string RunId,
    string Hero,
    string GameMode,
    int? FinalDay,
    int? Victories,
    int? Losses,
    string Status,
    IReadOnlyList<FullRunStreamEventRecord> Events,
    IReadOnlyList<FullRunPvpBattleRecord> Battles
);

public sealed record FullRunStreamEventRecord(
    long Seq,
    long TsAtMs,
    string Kind,
    string? Command = null,
    long? CommandNumber = null,
    string? CommandArgsJson = null,
    byte[]? MessageBytes = null,
    long? RespondsToCommand = null,
    string PayloadJson = "{}"
);

public sealed record FullRunPvpBattleRecord(
    string BattleId,
    int? Day,
    int? Hour,
    string? OpponentName,
    string? OpponentHero,
    string? Result,
    string? LocalPayloadState
);
