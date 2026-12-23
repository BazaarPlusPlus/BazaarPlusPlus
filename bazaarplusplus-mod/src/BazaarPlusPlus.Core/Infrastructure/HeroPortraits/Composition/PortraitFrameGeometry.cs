#nullable enable

namespace BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;

public readonly record struct PortraitPoint(float X, float Y);

public readonly record struct PortraitComposition(float Scale, float X, float Y);

// Coordinates are reference-image pixels divided by image height, with a bottom-left origin.
// This is the same 24-segment arch used by the native portrait mask.
public readonly record struct PortraitFrameGeometry(
    float Left,
    float Bottom,
    float Right,
    float Top
)
{
    // The background mesh extends under the inner lip of the frame. Keep the
    // camera on its original bounds and inset only the two complementary masks.
    public const float DefaultSideLimit = 0.4f;
    public const float TopLimit = 0.65f;
    public const float SideInset = 0.012f;
    public const float BottomInset = 0.012f;

    public const int ArchSegments = 24;
    public float Width => Right - Left;
    public float Height => Top - Bottom;
    public float Bevel => Math.Min(Width, Height) * 0.007f;

    public float Roof(float x)
    {
        var segment = Math.Max(0f, Math.Min(ArchSegments, (x - Left) / Width * ArchSegments));
        var index = Math.Min(ArchSegments - 1, (int)segment);
        var a = index * 2f / ArchSegments - 1f;
        var b = (index + 1) * 2f / ArchSegments - 1f;
        var t = segment - index;
        return Top - Height * 0.15f * (a * a * (1 - t) + b * b * t);
    }

    public bool Contains(float x, float y) =>
        x >= Left
        && x <= Right
        && y >= Bottom
        && y <= Roof(x)
        && x - Left + y - Bottom >= Bevel
        && Right - x + y - Bottom >= Bevel;
}
