namespace BazaarPlusPlus.Game.CombatReplay;

// Bottom-left screen coordinates. Keep the native socket depth and tier-frame aspect
// ratio. Lift only a frame that crosses the health bar, shrinking if headroom runs out.
public static class ReplayPortraitFit
{
    public static (float Scale, float Lift) AboveBar(
        float pivot,
        float bottom,
        float top,
        float barTop,
        float ceiling
    )
    {
        var height = top - bottom;
        var room = ceiling - barTop;
        if (!(height > 0 && room > 0 && barTop > bottom && barTop < top))
            return (1, 0);
        var scale = Math.Min(1, room / height);
        return (scale, barTop - (pivot + (bottom - pivot) * scale));
    }
}
