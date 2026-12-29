using UnityEngine;

namespace BazaarPlusPlus.Mobile.Ui;

internal static class TouchEmbeddedArtwork
{
    internal static Sprite[] LoadAtlas(
        List<UnityEngine.Object> owned,
        string resource,
        int count = 1,
        float borderPixels = 0f,
        float pixelsPerUnit = 100f
    )
    {
        using var stream =
            typeof(TouchEmbeddedArtwork).Assembly.GetManifestResourceStream(
                "BazaarPlusPlus.Resources." + resource
            ) ?? throw new InvalidOperationException("Missing control artwork: " + resource);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
        {
            name = resource,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        owned.Add(texture);
        if (!ImageConversion.LoadImage(texture, bytes.ToArray()))
            throw new InvalidOperationException($"Cannot decode control artwork: {resource}");
        var width = texture.width / (float)count;
        var sprites = new Sprite[count];
        for (var index = 0; index < count; index++)
        {
            sprites[index] =
                borderPixels > 0f
                    ? Sprite.Create(
                        texture,
                        new Rect(index * width, 0, width, texture.height),
                        new Vector2(.5f, .5f),
                        pixelsPerUnit,
                        0,
                        SpriteMeshType.FullRect,
                        Vector4.one * borderPixels
                    )
                    : Sprite.Create(
                        texture,
                        new Rect(index * width, 0, width, texture.height),
                        new Vector2(.5f, .5f)
                    );
            sprites[index].hideFlags = HideFlags.DontUnloadUnusedAsset;
            owned.Add(sprites[index]);
        }
        texture.Apply(false, true);
        return sprites;
    }
}
