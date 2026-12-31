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
    public const float CardWidth = 336f;

    public static FullRunDock Place(
        float x,
        float y,
        float width,
        float height,
        float contentHeight,
        bool collapsed = false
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
        var bottom = Math.Clamp(anchor - (collapsed ? h / 2 : h), floor, ceiling - h);
        return new(x + width - (collapsed ? 0 : 16 * scale) - w, bottom, w, h, scale);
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
