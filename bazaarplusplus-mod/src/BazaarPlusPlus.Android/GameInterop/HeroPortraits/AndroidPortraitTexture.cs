using System.Runtime.InteropServices;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Android.GameInterop.HeroPortraits;

internal static class AndroidPortraitTexture
{
    private static bool? _flip;

    // Check before any cached setup can hide the native sprite.
    internal static bool CanCapture(Sprite sprite)
    {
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
        if (SystemInfo.supportsAsyncGPUReadback)
            return true;
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.Android,
                "android.hero_portrait.readback_unsupported",
                storm: ["reason_code"]
            ),
            ("reason_code", "async_gpu_readback_unavailable")
        );
        return false;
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
        var released = false;
        void Release()
        {
            if (released)
                return;
            released = true;
            if (!PortraitObject.Alive(rt))
                return;
            rt.Release();
            Object.Destroy(rt);
        }
        using var cleanup = cancellation.Register(Release);
        try
        {
            if (!rt.Create())
                throw new InvalidOperationException("Cannot create the portrait readback texture.");
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(
                    texture,
                    rt,
                    new Vector2(rect.width / texture.width, rect.height / texture.height),
                    new Vector2(rect.x / texture.width, rect.y / texture.height)
                );
            }
            finally
            {
                RenderTexture.active = previous;
            }
            var request = AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32);
            await AndroidMainThread.Host.WhenAsync(
                () => request.done,
                TimeSpan.FromSeconds(10),
                cancellation
            );
            cancellation.ThrowIfCancellationRequested();
            var expectedBytes = checked(width * height * 4);
            if (request.hasError || request.layerDataSize != expectedBytes)
                throw new InvalidOperationException("Invalid portrait readback.");
            var ptr = request.GetDataRaw(0);
            if (ptr == IntPtr.Zero)
                throw new InvalidOperationException("No portrait readback pixels.");
            var bytes = new byte[expectedBytes];
            Marshal.Copy(ptr, bytes, 0, expectedBytes);
            return new PortraitImage(width, height, bytes);
        }
        finally
        {
            Release();
        }
    }
}
