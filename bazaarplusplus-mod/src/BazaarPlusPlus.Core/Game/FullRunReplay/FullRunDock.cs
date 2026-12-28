namespace BazaarPlusPlus.Game.FullRunReplay;

// Pixel coordinates, bottom-left origin. Both camera canvases use this geometry
// even though their CanvasScaler modes differ on ultrawide monitors.
public readonly record struct FullRunDock(float ReplayX, float ClockX, float Bottom, float Scale)
{
    public const float ReplayWidth = 620;
    public const float ClockWidth = 200;
    public const float Height = 46;
    public const float Gap = 6;

    public static FullRunDock Place(
        float left,
        float bottom,
        float width,
        float height,
        float availableHeight,
        bool clock
    )
    {
        var scale = Math.Min(Math.Min(width / 1920, height / 1080), availableHeight / Height);
        var center = left + width / 2;
        return new(
            center - (clock ? (ClockWidth + Gap) * scale / 2 : 0),
            center + (ReplayWidth + Gap) * scale / 2,
            bottom,
            scale
        );
    }
}
