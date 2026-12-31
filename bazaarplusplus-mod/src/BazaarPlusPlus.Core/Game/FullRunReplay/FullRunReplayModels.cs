using System.Text.RegularExpressions;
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
    CombatSim,
}

public readonly record struct FullRunMessageMetadata(
    FullRunMessageKind MessageKind = FullRunMessageKind.Unknown,
    int? Day = null,
    int? Hour = null,
    string? StateName = null,
    bool HasStateTransition = false
)
{
    public string? EncounterId { get; init; }
    public string? UpgradeTargetId { get; init; }
}

public sealed record FullRunReplayMessageFrame(
    long Seq,
    byte[] Bytes,
    FullRunMessageMetadata Metadata
);

public sealed record FullRunPveSummary(int? Day, int? Hour, string? Winner, int FrameCount)
{
    // CombatSim advances 50 ms per frame (RunMessageStreamWriter).
    public double DurationSeconds => FrameCount / 20.0;
}

public sealed record FullRunPveBattleRef(
    string BattleId,
    int? Day,
    int? Hour,
    string? EncounterId,
    string? Winner,
    int FrameCount,
    byte[] SpawnMessageBytes,
    byte[] CombatMessageBytes,
    byte[] DespawnMessageBytes
);

public sealed record FullRunPvpBattleRef(
    string BattleId,
    int? Day,
    int? Hour,
    string? OpponentName,
    string? OpponentHero,
    string? Result,
    bool HasLocalPayload
);

public sealed record FullRunDaySegment(int Day, int StartStepIndex, string? PvpResult);

public sealed record FullRunReplayTimeline(
    FullRunReplayRecord Run,
    IReadOnlyList<FullRunReplayStep> Steps
)
{
    public IReadOnlyList<int> CombatStepIndices { get; } =
        Steps
            .Where(s => s.Kind is PvpCombat or PveCombat)
            .Select(s => s.Index)
            .ToList()
            .AsReadOnly();
    public IReadOnlyList<FullRunDaySegment> DaySegments { get; } =
        Steps
            .Where(s => s.Day.HasValue)
            .GroupBy(s => s.Day!.Value)
            .OrderBy(g => g.Key)
            .Select(g => new FullRunDaySegment(
                g.Key,
                g.First().Index,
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
    IReadOnlyList<FullRunReplayMessageFrame> Messages,
    bool HasStateTransition,
    FullRunPveSummary? PveSummary = null,
    FullRunPvpBattleRef? PvpBattle = null,
    FullRunPveBattleRef? PveBattle = null
)
{
    public string? StateBefore { get; init; }
    public bool IsLoot => Kind == SelectItem && (StateBefore ?? StateName) is "Loot" or "LevelUp";
    public int ActionCount { get; init; } = 1;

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

    private static bool ContainsHeroName(string name, string hero)
    {
        // Match a full name or annotation, not the "Mak" in "Maker".
        for (var start = 0; start < name.Length; )
        {
            var index = name.IndexOf(hero, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return false;
            start = index + hero.Length;
            if (
                (index == 0 || !char.IsLetterOrDigit(name[index - 1]))
                && (start == name.Length || !char.IsLetterOrDigit(name[start]))
            )
                return true;
        }
        return false;
    }

    private static readonly Regex TierSuffix = new(
        @"\s*[(（]\s*(?:Bronze|Silver|Gold|Diamond|Legendary|Legend|青铜|白银|黄金|钻石|传奇)\s*(?:[0-9]+|[IVXLCDM]+)?\s*[)）]\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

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
            var opponent = TierSuffix.Replace(pvp.OpponentName ?? "", "");
            if (opponent.Length == 0)
                opponent = isChinese ? "对手" : "Opponent";
            if (
                pvp.OpponentHero?.Trim() is { Length: > 0 } hero
                && !ContainsHeroName(opponent, hero)
            )
                opponent += $" ({hero})";
            var result = Result(pvp.Result);
            return Detail("PvP", (isChinese ? "对战 " : "vs ") + opponent)
                + (result.Length > 0 ? " · " + result : "");
        }
        return Kind switch
        {
            Setup => isChinese ? "开始冒险" : "Start run",
            SelectEncounter => Target(isChinese ? "选择遭遇" : "Choose encounter"),
            SelectItem when IsLoot => Target(isChinese ? "拾取" : "Loot"),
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
