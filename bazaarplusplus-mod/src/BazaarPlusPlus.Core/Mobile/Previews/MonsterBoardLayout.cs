namespace BazaarPlusPlus.Core.Mobile.Previews;

public static class MonsterBoardLayout
{
    private const float Gap = 12f;
    private const float Margin = 12f;

    // All edges are live screen pixels. When the two panels cannot fit, let the
    // column overlap the carpet before letting the rightmost skill leave the screen.
    public static float Offset(float width, float columnRight, float min, float max)
    {
        if (
            !(width > Margin && columnRight > 0 && columnRight < width && min < max)
            || !float.IsFinite(width)
            || !float.IsFinite(min)
            || !float.IsFinite(max)
        )
            return 0;
        return Math.Min(columnRight + Gap - min, width - Margin - max);
    }

    public static bool IsLeftColumn(float width, float min, float max) =>
        width > 0 && max > min && max > 2 && min >= 0 && min + max < width;

    // The host can temporarily unlink a column during a new show. A closed board,
    // on the other hand, must be restored before the next encounter reuses it.
    public static bool ShouldRestore(bool boardActive, float missingSeconds) =>
        !boardActive || missingSeconds > 0.6f;
}
