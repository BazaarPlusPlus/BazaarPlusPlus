using BazaarPlusPlus.Game.CombatStatusBar;

namespace BazaarPlusPlus.Game.FullRunReplay;

// Screen pixels, bottom-left origin. The clock owns its placement, even during replay.
public readonly record struct FullRunDock(
    float Left,
    float Bottom,
    float Width,
    float Height,
    float Scale
)
{
    public const float ReplayWidth = 620;
    public const float ReplayHeight = 46;
    public const float Gap = 8;
    private const float MinimumRowWidth = 522; // Controls, 140-wide preview, dividers, padding and gaps.

    public static FullRunDock Place(
        CombatStatusBarBounds clock,
        float viewportRight,
        float viewportScale
    )
    {
        var left = clock.Right + Gap * viewportScale;
        var available = Math.Max(0, viewportRight - Gap * viewportScale - left);
        var scale = Math.Min(viewportScale, clock.Height / ReplayHeight);
        var width = Math.Min(ReplayWidth * scale, available);
        // Give up preview space first. Only shrink the controls if the row itself cannot fit.
        return new(
            left,
            clock.Bottom,
            width,
            clock.Height,
            Math.Min(scale, width / MinimumRowWidth)
        );
    }
}
