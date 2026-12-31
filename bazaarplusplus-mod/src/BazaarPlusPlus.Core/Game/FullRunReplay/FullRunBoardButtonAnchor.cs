namespace BazaarPlusPlus.Game.FullRunReplay;

public static class FullRunBoardButtonAnchor
{
    public readonly record struct Bounds(
        float MinX,
        float MaxX,
        float CenterY,
        float MinZ,
        float MaxZ
    )
    {
        public float Width => MaxX - MinX;

        public bool IsLocalizedIn(Bounds stall) => Width > 0 && Width < stall.Width * .55f;

        public (float X, float Y, float Z) Top => ((MinX + MaxX) / 2, CenterY, MaxZ);
    }

    public static (float X, float Y, float Z) Position(
        FullRunReplayStepKind kind,
        Bounds stall,
        Bounds? icon = null
    )
    {
        if (icon is { } local && local.IsLocalizedIn(stall))
            return local.Top;

        var depth = stall.MaxZ - stall.MinZ;
        if (stall.Width <= depth * 1.35f)
            return stall.Top;

        // The merchant panels mirror each other, with a price above the reroll icon.
        var reroll = kind == FullRunReplayStepKind.Reroll;
        return (
            stall.MinX + stall.Width * (reroll ? .89f : .11f),
            stall.CenterY,
            stall.MinZ + depth * (reroll ? .50f : .32f)
        );
    }
}
