using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

namespace BazaarPlusPlus.Game.FullRunReplay;

public enum FullRunReplayActionTag
{
    Buy,
    Loot,
    Sell,
    Move,
    Upgrade,
    Pick,
    Skill,
    Pvp,
    Pve,
    Reroll,
    Leave,
}

public readonly record struct FullRunReplayActionBadge(FullRunReplayActionTag Tag, string Label);

public readonly record struct FullRunReplayTargetHint(
    FullRunReplayStepKind Kind,
    string? InstanceId,
    string Label
)
{
    public FullRunReplayActionTag Tag { get; init; } =
        Kind switch
        {
            SelectItem => FullRunReplayActionTag.Buy,
            SelectSkill => FullRunReplayActionTag.Skill,
            SellCard => FullRunReplayActionTag.Sell,
            MoveItem => FullRunReplayActionTag.Move,
            CommitToPedestal => FullRunReplayActionTag.Upgrade,
            ExitState => FullRunReplayActionTag.Leave,
            Reroll => FullRunReplayActionTag.Reroll,
            _ => FullRunReplayActionTag.Pick,
        };
    public FullRunReplayActionBadge Badge => new(Tag, Label);

    public static FullRunReplayTargetHint? From(FullRunReplayStep? step, bool chinese)
    {
        if (step == null)
            return null;
        var id = step.TargetInstanceId;
        if (step.Kind == Reroll)
            return new(Reroll, null, chinese ? "刷新" : "REROLL");
        if (step.Kind == ExitState)
            return new(ExitState, null, chinese ? "离开" : "LEAVE");
        if (string.IsNullOrEmpty(id))
            return null;
        return step.Kind switch
        {
            SelectItem when step.IsLoot => new(SelectItem, id, chinese ? "拾取" : "LOOT")
            {
                Tag = FullRunReplayActionTag.Loot,
            },
            SelectItem => new(SelectItem, id, chinese ? "买" : "BUY"),
            SellCard => new(SellCard, id, chinese ? "卖" : "SELL"),
            MoveItem => new(MoveItem, id, chinese ? "移动" : "MOVE"),
            CommitToPedestal => new(CommitToPedestal, id, chinese ? "强化" : "UPGRADE"),
            SelectSkill => new(SelectSkill, id, chinese ? "技能" : "SKILL"),
            SelectEncounter or PveCombat or PvpCombat => new(
                step.Kind,
                id,
                chinese ? "选" : "PICK"
            ),
            _ => null,
        };
    }
}
