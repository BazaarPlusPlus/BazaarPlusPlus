#nullable enable
namespace BazaarPlusPlus.Game.CombatStatusBar;

public readonly record struct CombatStatusBarBounds(
    float CenterX,
    float Bottom,
    float Width,
    float Height
)
{
    public float Right => CenterX + Width / 2;
}

public static class CombatStatusBarLayout
{
    // Screen coordinates have their origin at the bottom-left.
    public static bool TryPlace(
        float left,
        float right,
        float portraitBottom,
        float viewportLeft,
        float viewportRight,
        float viewportBottom,
        float viewportTop,
        float uiScale,
        out CombatStatusBarBounds bar
    )
    {
        var height = portraitBottom - 3f * uiScale - viewportBottom;
        var width = right - left;
        bar = new(left + width / 2, viewportBottom, width, height);
        return float.IsFinite(left)
            && float.IsFinite(right)
            && float.IsFinite(height)
            && float.IsFinite(uiScale)
            && uiScale > 0f
            && right - left >= 120f * uiScale
            && left >= viewportLeft
            && right <= viewportRight
            && portraitBottom <= viewportTop
            && height >= 24f * uiScale;
    }
}
