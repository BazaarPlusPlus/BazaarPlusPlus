using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Android.GameInterop.HeroPortraits;

internal static class AndroidPortraitTexture
{
    private static bool? _flip;

    // Check before any cached setup can hide the native sprite.
    internal static bool CanCapture(Sprite sprite)
    {
        if (!PortraitObject.Alive(sprite) || !PortraitObject.Alive(sprite.texture))
            return false;
        if (sprite.packed)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Android,
                    "android.hero_portrait.sprite_packed",
                    storm: ["sprite", "reason_code"]
                ),
                ("sprite", sprite.name),
                ("reason_code", "packed_sprite")
            );
            return false;
        }
        return true;
    }

    internal static async Task<PortraitImage> CaptureAsync(
        Texture texture,
        Rect rect,
        int maxDimension,
        CancellationToken cancellation
    )
    {
        var flip = _flip ??= await CalibrateAsync(cancellation);
        var image = await CaptureRawAsync(texture, rect, maxDimension, cancellation);
        if (flip)
            PortraitReadbackPixels.FlipRows(image);
        return image;
    }

    private static async Task<bool> CalibrateAsync(CancellationToken cancellation)
    {
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true)
        {
            name = "BPP_PortraitReadbackCalibration",
            filterMode = FilterMode.Point,
        };
        // The host drops queued continuations on shutdown. Slot cancellation is
        // synchronous on the Unity thread and must release live resources then too.
        var destroyed = false;
        void Destroy()
        {
            if (destroyed)
                return;
            destroyed = true;
            PortraitObject.Destroy(texture);
        }
        using var cleanup = cancellation.Register(Destroy);
        try
        {
            var pixels = new Il2CppStructArray<Color32>(4L);
            pixels[0] = pixels[1] = new Color32(255, 0, 0, 255);
            pixels[2] = pixels[3] = new Color32(0, 0, 255, 255);
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            var image = await CaptureRawAsync(texture, new Rect(0, 0, 2, 2), 2, cancellation);
            return PortraitReadbackPixels.NeedsRowFlip(image);
        }
        finally
        {
            Destroy();
        }
    }

    // Android IL2CPP strips AsyncGPUReadback.Request(Texture) and SystemInfo.supportsAsyncGPUReadback;
    // blit into a small RenderTexture and read back with unstripped Texture2D.ReadPixels instead.
    private static async Task<PortraitImage> CaptureRawAsync(
        Texture texture,
        Rect rect,
        int maxDimension,
        CancellationToken cancellation
    )
    {
        cancellation.ThrowIfCancellationRequested();
        if (!PortraitObject.Alive(texture))
            throw new OperationCanceledException();
        var factor = Math.Min(1f, maxDimension / Math.Max(rect.width, rect.height));
        var width = Math.Max(2, (int)MathF.Round(rect.width * factor));
        var height = Math.Max(2, (int)MathF.Round(rect.height * factor));
        var rt = new RenderTexture(
            width,
            height,
            0,
            RenderTextureFormat.ARGB32,
            RenderTextureReadWrite.sRGB
        )
        {
            name = "BPP_PortraitCompositionReadback",
            useMipMap = false,
            autoGenerateMips = false,
        };
        Texture2D? readback = null;
        var released = false;
        void Release()
        {
            if (released)
                return;
            released = true;
            PortraitObject.Destroy(readback);
            if (!PortraitObject.Alive(rt))
                return;
            rt.Release();
            Object.Destroy(rt);
        }
        using var cleanup = cancellation.Register(Release);
        byte[] bytes;
        try
        {
            if (!rt.Create())
                throw new InvalidOperationException("Cannot create the portrait readback texture.");
            readback = new Texture2D(width, height, TextureFormat.RGBA32, false, false)
            {
                name = "BPP_PortraitReadbackPixels",
            };
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(
                    texture,
                    rt,
                    new Vector2(rect.width / texture.width, rect.height / texture.height),
                    new Vector2(rect.x / texture.width, rect.y / texture.height)
                );
                RenderTexture.active = rt;
                readback.ReadPixels(new Rect(0f, 0f, width, height), 0, 0, false);
            }
            finally
            {
                RenderTexture.active = previous;
            }
            var pixels = readback.GetPixels32();
            var expectedPixels = checked(width * height);
            if (pixels == null || pixels.Length != expectedPixels)
                throw new InvalidOperationException("Invalid portrait readback.");
            bytes = new byte[checked(expectedPixels * 4)];
            for (var i = 0; i < expectedPixels; i++)
            {
                var color = pixels[i];
                var offset = i * 4;
                bytes[offset] = color.r;
                bytes[offset + 1] = color.g;
                bytes[offset + 2] = color.b;
                bytes[offset + 3] = color.a;
            }
        }
        finally
        {
            Release();
        }
        await AndroidMainThread.Host.FramesAsync(1, cancellation);
        return new PortraitImage(width, height, bytes);
    }
}
