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
    private const float MinimumRowWidth = 522; // Controls, 140-wide progress track, dividers, padding and gaps.

    public const float DrawerGap = 6;
    public const float ActionHeight = 30;
    public const float DrawerHeight = 40;

    public FullRunDock Upper(bool expanded) =>
        this with
        {
            Bottom = Bottom + Height + DrawerGap * Scale,
            Height = (expanded ? DrawerHeight : ActionHeight) * Scale,
        };

    public static FullRunDock Place(
        CombatStatusBarBounds? clock,
        float center,
        float bottom,
        float right,
        float scale
    ) =>
        Place(
            clock ?? new CombatStatusBarBounds(center, bottom, 220 * scale, ReplayHeight * scale),
            right,
            scale
        );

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
        // Give up track space first. Only shrink the controls if the row itself cannot fit.
        return new(
            left,
            clock.Bottom,
            width,
            clock.Height,
            Math.Min(scale, width / MinimumRowWidth)
        );
    }
}
