using BazaarPlusPlus.Game.HistoryPanel.Data;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

namespace BazaarPlusPlus.Game.FullRunReplay;

public enum FullRunReplayStepKind
{
    Setup,
    SelectEncounter,
    SelectItem,
    SelectSkill,
    MoveItem,
    SellCard,
    Reroll,
    CommitToPedestal,
    ExitState,
    AbandonRun,
    ServerUpdate,
    PveCombat,
    PvpCombat,
    EndRun,
}

public enum FullRunMessageKind
{
    Unknown,
    RunInitialized,
    GameStateSync,
    GameSim,
    Error,
}

public readonly record struct FullRunMessageMetadata(
    FullRunMessageKind MessageKind = FullRunMessageKind.Unknown,
    int? Day = null,
    int? Hour = null,
    string? StateName = null,
    string? EncounterId = null,
    bool HasStateTransition = false
);

public sealed record FullRunReplayMessageFrame(
    long Seq,
    byte[] Bytes,
    FullRunMessageMetadata Metadata
);

public sealed record FullRunPveSummary(
    string? EncounterId,
    int? Day,
    int? Hour,
    string? Winner,
    string? Loser,
    int FrameCount,
    int GoldHits,
    int XpHits
)
{
    // CombatSim advances 50 ms per frame (RunMessageStreamWriter).
    public double DurationSeconds => FrameCount / 20.0;
}

public sealed record FullRunPvpBattleRef(
    string BattleId,
    int? Day,
    int? Hour,
    string? OpponentName,
    string? OpponentHero,
    string? Result,
    bool HasLocalPayload
);

public sealed record FullRunReviewHint(
    int Day,
    int Hour,
    string Band,
    string Tag,
    string RecommendedName,
    double WinRateDelta
);

public sealed record FullRunDaySegment(
    int Day,
    int StartStepIndex,
    int EndStepIndex,
    string? PvpResult
);

public sealed record FullRunReplayTimeline(
    FullRunReplayRecord Run,
    IReadOnlyList<FullRunReplayStep> Steps
)
{
    public IReadOnlyList<FullRunDaySegment> DaySegments { get; } =
        Steps
            .Where(s => s.Day.HasValue)
            .GroupBy(s => s.Day!.Value)
            .OrderBy(g => g.Key)
            .Select(g => new FullRunDaySegment(
                g.Key,
                g.First().Index,
                g.Last().Index,
                g.Select(s => s.PvpBattle?.Result).FirstOrDefault(result => result != null)
            ))
            .ToList()
            .AsReadOnly();
}

public sealed record FullRunReplayStep(
    int Index,
    int? Day,
    int? Hour,
    string? StateName,
    FullRunReplayStepKind Kind,
    string? Command,
    string? CommandArgsJson,
    string? TargetInstanceId,
    string? TargetSection,
    string[] DesiredSockets,
    IReadOnlyList<FullRunReplayMessageFrame> Messages,
    bool HasStateTransition,
    FullRunPveSummary? PveSummary = null,
    FullRunPvpBattleRef? PvpBattle = null,
    FullRunReviewHint? ReviewHint = null
)
{
    public int ActionCount { get; init; } = 1;

    public bool IsDecisionStep =>
        HasStateTransition
        || Kind
            is Setup
                or SelectEncounter
                or SelectItem
                or SelectSkill
                or Reroll
                or CommitToPedestal
                or ExitState
                or PveCombat
                or PvpCombat
                or EndRun;

    public string FormatStateLabel(bool isChinese) =>
        StateName switch
        {
            "Choice" => isChinese ? "遭遇选择" : "Choose encounter",
            "Encounter" => isChinese ? "商店/事件" : "Shop/Event",
            "Pedestal" => isChinese ? "附魔/升级台" : "Enchant/Upgrade",
            "LevelUp" => isChinese ? "升级" : "Level up",
            "Combat" => isChinese ? "野怪战斗" : "PvE combat",
            "Loot" => isChinese ? "战利品" : "Loot",
            "PVPCombat" => isChinese ? "PvP 战斗" : "PvP combat",
            "EndRunVictory" => isChinese ? "胜利完结" : "Victory",
            "EndRunDefeat" => isChinese ? "战败完结" : "Defeat",
            _ => StateName ?? string.Empty,
        };

    public string FormatUpcomingAction(
        bool isChinese,
        Func<string, string?>? resolveCardName = null
    )
    {
        string Detail(string action, string? value) =>
            string.IsNullOrWhiteSpace(value) ? action : action + (isChinese ? "：" : ": ") + value;
        string Target(string action) =>
            Detail(
                action,
                TargetInstanceId == null ? null : resolveCardName?.Invoke(TargetInstanceId)
            );
        string Result(string? outcome) =>
            outcome?.ToLowerInvariant() switch
            {
                "player" or "win" => isChinese ? "胜" : "Win",
                "opponent" or "loss" => isChinese ? "负" : "Loss",
                "draw" => isChinese ? "平" : "Draw",
                _ => string.Empty,
            };
        if (Kind == PveCombat && PveSummary is { } pve)
        {
            var result = Result(pve.Winner);
            return Detail(
                isChinese ? "野怪战斗" : "PvE",
                (result.Length > 0 ? result + " · " : "")
                    + FormattableString.Invariant($"{pve.DurationSeconds:0.0}s")
            );
        }
        if (Kind == PvpCombat && PvpBattle is { } pvp)
        {
            var opponent = pvp.OpponentName ?? (isChinese ? "对手" : "Opponent");
            if (!string.IsNullOrEmpty(pvp.OpponentHero))
                opponent += $" ({pvp.OpponentHero})";
            var result = Result(pvp.Result);
            return Detail("PvP", "vs " + opponent) + (result.Length > 0 ? " · " + result : "");
        }
        return Kind switch
        {
            Setup => isChinese ? "开始冒险" : "Start run",
            SelectEncounter => Target(isChinese ? "选择遭遇" : "Choose encounter"),
            SelectItem => Target(isChinese ? "购买" : "Buy"),
            SelectSkill => Target(isChinese ? "选择技能" : "Choose skill"),
            MoveItem when ActionCount > 1 => isChinese
                ? $"调整摆盘 ({ActionCount}次)"
                : "Rearrange board",
            MoveItem when TargetSection is "Hand" or "Board" => isChinese
                ? "移至棋盘"
                : "Move to board",
            MoveItem when TargetSection is "Stash" or "Inventory" => isChinese
                ? "移至背包"
                : "Move to stash",
            MoveItem => Target(isChinese ? "移动" : "Move"),
            SellCard => Target(isChinese ? "出售" : "Sell"),
            Reroll => isChinese ? "刷新商店" : "Reroll shop",
            CommitToPedestal => Target(isChinese ? "附魔/升级" : "Enchant/Upgrade"),
            ExitState => isChinese ? "离开当前场景" : "Leave encounter",
            AbandonRun => isChinese ? "放弃冒险" : "Abandon run",
            PveCombat or PvpCombat or EndRun => FormatStateLabel(isChinese),
            _ => isChinese ? "状态更新" : "State update",
        };
    }
}
