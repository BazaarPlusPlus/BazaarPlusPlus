using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

namespace BazaarPlusPlus.Game.FullRunReplay;

public readonly record struct FullRunReplayTargetHint(
    FullRunReplayStepKind Kind,
    string? InstanceId,
    string Label
)
{
    public static FullRunReplayTargetHint? From(FullRunReplayStep? step, bool chinese)
    {
        if (step == null)
            return null;
        var id = step.TargetInstanceId;
        if (step.Kind == Reroll)
            return new(Reroll, null, chinese ? "刷新" : "REROLL");
        if (string.IsNullOrEmpty(id))
            return null;
        return step.Kind switch
        {
            SelectItem => new(SelectItem, id, chinese ? "买" : "BUY"),
            SellCard => new(SellCard, id, chinese ? "卖" : "SELL"),
            MoveItem => new(MoveItem, id, chinese ? "移" : "MOVE"),
            CommitToPedestal => new(CommitToPedestal, id, chinese ? "强化" : "UPGRADE"),
            SelectEncounter or SelectSkill or PveCombat or PvpCombat => new(
                step.Kind,
                id,
                chinese ? "选" : "PICK"
            ),
            _ => null,
        };
    }
}
