using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;
using static BazaarPlusPlus.Game.FullRunReplay.StudyCardOrigin;

namespace BazaarPlusPlus.Game.FullRunReplay;

public enum StudyCardOrigin
{
    None,
    ShopOrLootItem,
    OwnedHandItem,
    OwnedStashItem,
    ClickTarget,
}

public sealed record StudyPointerTarget(
    StudyCardOrigin Origin,
    FullRunReplayStudyGuess Guess,
    string? BoardState,
    bool IsLoot = false
);

public readonly record struct StudyDragZoneProbe(
    bool OverPedestal = false,
    bool OverSellZone = false,
    bool OverStorage = false
);

public readonly record struct StudyDragVisual(float X, float Y, string Label, bool ReadyToDrop);

public readonly record struct StudyPointerOutcome(
    FullRunReplayStudyGuess? Guess,
    bool IsDragCommit,
    StudyDragVisual? Drag
);

public sealed class FullRunReplayStudyDragTracker
{
    private StudyPointerTarget? active;
    private float startX,
        startY;
    public bool HasTarget => active != null;
    public bool IsDragging { get; private set; }

    public void Cancel()
    {
        active = null;
        IsDragging = false;
    }

    public StudyPointerOutcome Update(
        bool pressedThisFrame,
        bool held,
        bool releasedThisFrame,
        float x,
        float y,
        float screenHeight,
        float? playerBoardTopY,
        bool zh,
        Func<StudyPointerTarget?> readPressTarget,
        Func<StudyDragZoneProbe> probeDropZone
    )
    {
        if (pressedThisFrame)
        {
            Cancel();
            active = readPressTarget();
            startX = x;
            startY = y;
        }
        if (active is not { } target)
            return default;
        var dx = x - startX;
        var dy = y - startY;
        var moved = MathF.Sqrt(dx * dx + dy * dy) >= MathF.Max(16f, screenHeight * .02f);
        if (target.Origin == ClickTarget && moved)
        {
            Cancel();
            return default;
        }
        if (held && moved && target.Origin != None)
            IsDragging = true;
        var release = releasedThisFrame || !held;
        var dragging = IsDragging;
        if (release)
            Cancel();
        if (!dragging)
            return release && target.Origin == ClickTarget
                ? new(target.Guess, false, null)
                : default;

        var kind = EvaluateDrop(target, startY, y, screenHeight, playerBoardTopY, probeDropZone());
        if (release)
            return kind is { } drop ? new(target.Guess with { Kind = drop }, true, null) : default;
        return new(null, false, new(x, y, FormatDragLabel(target, kind, zh), kind != null));
    }

    public static FullRunReplayStepKind? EvaluateDrop(
        StudyPointerTarget target,
        float startY,
        float y,
        float screenHeight,
        float? playerBoardTopY,
        StudyDragZoneProbe probe
    )
    {
        var divider = playerBoardTopY ?? screenHeight * .5f;
        var minDelta = MathF.Max(36f, screenHeight * .05f);
        if (target.Origin == ShopOrLootItem)
            return startY - y >= minDelta && (y <= divider || probe.OverStorage)
                ? SelectItem
                : null;
        if (target.Origin is not (OwnedHandItem or OwnedStashItem) || y - startY < minDelta)
            return null;
        var stash = target.Origin == OwnedStashItem;
        var threshold = stash ? MathF.Max(startY + minDelta, screenHeight * .72f) : divider;
        var pedestal = target.BoardState == "Pedestal";
        if (pedestal && probe.OverPedestal)
            return CommitToPedestal;
        if (probe.OverSellZone || (pedestal && !stash && y >= screenHeight * .78f))
            return SellCard;
        if (y < threshold)
            return null;
        return pedestal ? CommitToPedestal : SellCard;
    }

    private static string FormatDragLabel(
        StudyPointerTarget target,
        FullRunReplayStepKind? kind,
        bool zh
    )
    {
        var name = target.Guess.TargetName;
        var suffix = string.IsNullOrWhiteSpace(name) ? "" : $" · {name}";
        var action = kind switch
        {
            SelectItem when target.IsLoot => zh ? "▼ 松手拾取" : "▼ Release to loot",
            SelectItem => zh ? "▼ 松手购买" : "▼ Release to buy",
            SellCard => zh ? "▲ 松手出售" : "▲ Release to sell",
            CommitToPedestal => zh ? "▲ 松手强化" : "▲ Release to upgrade",
            _ when target.Origin == ShopOrLootItem && target.IsLoot => zh
                ? "▼ 拖到下方拾取"
                : "▼ Drag down to loot",
            _ when target.Origin == ShopOrLootItem => zh ? "▼ 拖到下方购买" : "▼ Drag down to buy",
            _ when target.BoardState == "Pedestal" => zh
                ? "▲ 拖到附魔台或上方出售"
                : "▲ Drag to pedestal or sell",
            _ => zh ? "▲ 拖到上方出售" : "▲ Drag up to sell",
        };
        return action + suffix;
    }
}
