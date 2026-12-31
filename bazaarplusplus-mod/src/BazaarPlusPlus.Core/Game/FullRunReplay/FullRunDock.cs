using BazaarPlusPlus.Core.Ui;

namespace BazaarPlusPlus.Game.FullRunReplay;

// Screen pixels, bottom-left origin. Content height is in 1920 x 1080 reference units.
public readonly record struct FullRunDock(
    float Left,
    float Bottom,
    float Width,
    float Height,
    float Scale
)
{
    // The socket colliders stop inside the wooden bezel. Include its rim and the card gap.
    public const float BoardRightOffsetRatio = 30f / 1134f;
    public const float BoardTopRimRatio = .08f;
    public const float CardWidth = 336f;

    public static FullRunDock Place(
        float x,
        float y,
        float width,
        float height,
        float contentHeight,
        bool collapsed = false,
        PlayerBoardBounds? board = null
    )
    {
        var scale = Math.Min(width / 1920f, height / 1080f);
        var anchor = y + height * .505f;
        var floor = y + 12 * scale;
        var ceiling = y + height - 120 * scale;
        var w = collapsed
            ? 44 * scale
            : Math.Min(CardWidth * scale, Math.Max(220 * scale, width - 24 * scale));
        var h = Math.Min((collapsed ? 112 : contentHeight) * scale, ceiling - floor);
        var left = x + width - (collapsed ? 0 : 16 * scale) - w;
        if (board is { IsValid: true } b)
        {
            anchor = collapsed ? (b.Bottom + b.Top) * .5f : b.Top + b.Height * BoardTopRimRatio;
            if (!collapsed)
                left = Math.Clamp(
                    b.Right + b.Width * BoardRightOffsetRatio,
                    x + 8 * scale,
                    x + width - 8 * scale - w
                );
        }
        var bottom = Math.Clamp(
            anchor - (collapsed ? h / 2 : h),
            floor,
            Math.Max(floor, ceiling - h)
        );
        return new(left, bottom, w, h, scale);
    }
}

public readonly record struct ReplayDayGrid(int Count)
{
    public const int Columns = 4;
    public int Rows => (Count + Columns - 1) / Columns;
    public int VisibleRows => Math.Min(4, Rows);

    public int FirstRow(int index) =>
        Math.Clamp(index / Columns - VisibleRows + 1, 0, Rows - VisibleRows);
}
