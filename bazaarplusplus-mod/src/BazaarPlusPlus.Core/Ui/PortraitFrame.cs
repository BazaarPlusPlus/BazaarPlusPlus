#nullable enable
namespace BazaarPlusPlus.Core.Ui;

// Size and position of the full sprite relative to the centre of its viewport, Y up.
public readonly record struct PortraitFrame(float Width, float Height, float OffsetX, float OffsetY)
{
    public static PortraitFrame Fit(
        (float Width, float Height) source,
        (float MinX, float MinY, float MaxX, float MaxY) visible,
        (float Width, float Height) frame,
        PortraitFocus? focus
    )
    {
        if (source.Width <= 0f || source.Height <= 0f || frame.Width <= 0f || frame.Height <= 0f)
            return default;

        var (minX, minY, maxX, maxY) = visible;
        if (maxX <= minX || maxY <= minY)
            (minX, minY, maxX, maxY) = (0f, 0f, source.Width, source.Height);

        if (focus is { Size: > 0f } chosen)
        {
            var (x, y, side) = chosen.Square(minX, minY, maxX, maxY);
            // Fit the entire square on the shorter axis. The rectangular mask needs
            // none of the rounded desktop medallion's extra margin or vertical drop.
            var scale = Math.Min(frame.Width, frame.Height) / side;
            // Move the sprite centre by the opposite of the face's scaled displacement.
            return new(
                source.Width * scale,
                source.Height * scale,
                (source.Width / 2f - x) * scale,
                (source.Height / 2f - y) * scale
            );
        }

        // Encounter art: zoom in on the bust and leave 4% headroom above the visible top.
        var zoom = Math.Min(frame.Width / (maxX - minX), frame.Height / (maxY - minY)) * 1.4f;
        return new(
            source.Width * zoom,
            source.Height * zoom,
            (source.Width / 2f - (minX + maxX) / 2f) * zoom,
            frame.Height * .46f - (maxY - source.Height / 2f) * zoom
        );
    }
}
