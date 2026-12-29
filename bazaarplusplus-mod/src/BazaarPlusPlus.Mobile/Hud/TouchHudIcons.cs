using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.Hud;

// Source the icon PNGs from the desktop kit under the same resource names.
internal sealed class TouchHudIcons : IDisposable
{
    internal const float KitBorderPixels = 30f;
    internal const float KitCornerDp = 10f;

    private readonly List<UnityEngine.Object> _owned = new();

    public Sprite Collection { get; }

    public Sprite TenWins { get; }

    public Sprite History { get; }

    public Sprite SignalHalo { get; }

    public Sprite SignalTrack { get; }

    public Sprite SignalLit1 { get; }

    public Sprite SignalLit2 { get; }

    public Sprite SignalLit3 { get; }

    public Sprite PopoverGround { get; }

    public Sprite PopoverEdge { get; }

    public Sprite? SignalLitFor(int bars) =>
        bars switch
        {
            1 => SignalLit1,
            2 => SignalLit2,
            >= 3 => SignalLit3,
            _ => null,
        };

    public TouchHudIcons()
    {
        try
        {
            Collection = Load("DockButtons.collection-panel-icon.png");
            TenWins = Load("DockButtons.ten-win-builds-icon.png");
            History = Load("HistoryPanel.history-menu.png");
            SignalHalo = Load("NetworkLatency.signal-halo.png");
            SignalTrack = Load("NetworkLatency.signal-track.png");
            SignalLit1 = Load("NetworkLatency.signal-lit-1.png");
            SignalLit2 = Load("NetworkLatency.signal-lit-2.png");
            SignalLit3 = Load("NetworkLatency.signal-lit-3.png");
            PopoverGround = Load("DesktopKit.ground.png", KitBorderPixels);
            PopoverEdge = Load("DesktopKit.edge.png", KitBorderPixels);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private Sprite Load(string resource, float borderPixels = 0f)
    {
        using var stream =
            typeof(TouchHudIcons).Assembly.GetManifestResourceStream(
                "BazaarPlusPlus.Resources." + resource
            ) ?? throw new InvalidOperationException("Missing control artwork: " + resource);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        Own(_owned, texture);
        if (!ImageConversion.LoadImage(texture, buffer.ToArray()))
            throw new InvalidOperationException("Cannot decode control artwork: " + resource);
        return GpuOnlySprite(_owned, texture, borderPixels);
    }

    // Cut the sprite before discarding the CPU pixels because sprite meshing reads them.
    internal static Sprite GpuOnlySprite(
        List<UnityEngine.Object> owned,
        Texture2D texture,
        float borderPixels = 0f
    )
    {
        texture.filterMode = FilterMode.Bilinear;
        texture.wrapMode = TextureWrapMode.Clamp;
        var sprite =
            borderPixels > 0f
                ? Sprite.Create(
                    texture,
                    new Rect(0, 0, texture.width, texture.height),
                    new Vector2(.5f, .5f),
                    100f,
                    0,
                    SpriteMeshType.FullRect,
                    Vector4.one * borderPixels
                )
                : Sprite.Create(
                    texture,
                    new Rect(0, 0, texture.width, texture.height),
                    new Vector2(.5f, .5f)
                );
        Own(owned, sprite);
        texture.Apply(false, true);
        return sprite;
    }

    internal static void Own(List<UnityEngine.Object> owned, UnityEngine.Object asset)
    {
        asset.hideFlags = HideFlags.DontUnloadUnusedAsset;
        owned.Add(asset);
    }

    internal static void DestroyAll(List<UnityEngine.Object> owned)
    {
        foreach (var asset in owned)
            if (asset != null)
                UnityEngine.Object.Destroy(asset);
        owned.Clear();
    }

    public void Dispose() => DestroyAll(_owned);
}

// Rasterize into a stock Image sprite because IL2CPP cannot inject a custom Graphic.
internal sealed class TouchPlaybackIcons : IDisposable
{
    private readonly List<UnityEngine.Object> _owned = new();

    public Sprite Play { get; }

    public Sprite Pause { get; }

    public TouchPlaybackIcons()
    {
        try
        {
            Play = Glyph(true);
            Pause = Glyph(false);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private Sprite Glyph(bool play)
    {
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        TouchHudIcons.Own(_owned, texture);
        var pixels = new Color[size * size];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var inside = play
                ? x >= 8 && x <= 56 - Math.Abs(y - 32) * 1.5f
                : y >= 8 && y < 56 && (x >= 10 && x < 24 || x >= 40 && x < 54);
            pixels[y * size + x] = inside ? UiKit.TextColor : Color.clear;
        }
        texture.SetPixels(pixels);
        return TouchHudIcons.GpuOnlySprite(_owned, texture);
    }

    public void Dispose() => TouchHudIcons.DestroyAll(_owned);
}

// Rasterize a crisp anti-aliased X icon with a dark outline so mobile Exit never depends on font glyphs.
internal sealed class TouchCloseIcon : IDisposable
{
    private readonly List<UnityEngine.Object> _owned = new();

    public Sprite Sprite { get; }

    public TouchCloseIcon()
    {
        try
        {
            Sprite = Render();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private Sprite Render()
    {
        const int size = 64;
        const float margin = 15f;
        const float halfStroke = 4.6f;
        const float outlineWidth = 2.4f;
        const float feather = 1.4f;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        TouchHudIcons.Own(_owned, texture);
        var pixels = new Color[size * size];
        var fill = InGameTheme.InkBright;
        var outline = InGameTheme.Outline;
        var a1 = new Vector2(margin, margin);
        var b1 = new Vector2(size - 1 - margin, size - 1 - margin);
        var a2 = new Vector2(margin, size - 1 - margin);
        var b2 = new Vector2(size - 1 - margin, margin);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            var dist = MathF.Min(SegmentDistance(p, a1, b1), SegmentDistance(p, a2, b2));
            var outerAlpha = SmoothCoverage(dist, halfStroke + outlineWidth, feather);
            if (outerAlpha <= 0.001f)
            {
                pixels[y * size + x] = Color.clear;
                continue;
            }
            var innerMix = SmoothCoverage(dist, halfStroke, feather);
            var rgb = Color.Lerp(outline, fill, innerMix);
            pixels[y * size + x] = InGameTheme.WithAlpha(rgb, outerAlpha);
        }
        texture.SetPixels(pixels);
        return TouchHudIcons.GpuOnlySprite(_owned, texture);
    }

    private static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var lenSq = Vector2.Dot(ab, ab);
        var t = lenSq > 0.0001f ? Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f) : 0f;
        return Vector2.Distance(p, a + ab * t);
    }

    private static float SmoothCoverage(float dist, float radius, float feather)
    {
        var t = Math.Clamp((radius + feather * 0.5f - dist) / feather, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public void Dispose() => TouchHudIcons.DestroyAll(_owned);
}
