#nullable enable
using BazaarPlusPlus.GameInterop.HeroPortraits;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.SkillAnimations;

// Bake MainTex.a once. BasicMasked reads the smaller of the illustration and
// mask alpha, so the opaque source art keeps its RGB and receives the mask.
internal sealed class SkillDistortionComposer : IDisposable
{
    private Material? _mask;
    private Task<bool>? _probe;
    private bool _disposed;

    internal async Task<Texture> ComposeAsync(Texture source, SkillMotion motion)
    {
        _probe ??= ProbeAsync();
        if (await _probe && !_disposed && _mask && source)
        {
            try
            {
                return Bake(source, motion.Distortion!.Plane, motion.Side);
            }
            catch (Exception ex)
            {
                _probe = Task.FromResult(false);
                ReportFallback(ex.Message);
            }
        }

        // Older game builds or graphics backends may lack the transparent
        // variant. Keep the one-time CPU path in that case.
        if (_disposed || !source)
            throw new OperationCanceledException();
        int w = source.width,
            h = source.height;
        var image = await NativePortraitTexture.CaptureAsync(
            source,
            new Rect(0, 0, w, h),
            Math.Max(w, h)
        );
        await Task.Run(() => motion.SetDistortionAlpha(image.Rgba, image.Width, image.Height));
        return PremiumSkillMaterial.Upload(
            image.Width,
            image.Height,
            TextureFormat.RGBA32,
            image.Rgba,
            false
        );
    }

    private async Task<bool> ProbeAsync()
    {
        Texture2D? art = null;
        RenderTexture? result = null;
        try
        {
            var shader = Shader.Find("Shader Graphs/BasicMasked_MSG");
            if (!shader || !shader.isSupported)
                throw new NotSupportedException("BasicMasked unavailable");
            _mask = new Material(shader) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            _mask.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _mask.SetFloat("_Cull", (float)CullMode.Off);
            _mask.SetFloat("_ZTest", (float)CompareFunction.Always);
            _mask.SetFloat("_AlphaClip", 0);
            _mask.SetVector("_BillboardAxis", Vector4.zero);
            // Check orientation, sRGB, alpha writes and non-premultiplied RGB.
            // Only this tiny synthetic image needs a readback on the GPU path.
            byte[] rgb = [32, 128, 240, 255, 240, 96, 16, 255, 80, 64, 32, 255, 16, 160, 96, 255];
            byte[] alpha = [0, 64, 192, 255];
            art = PremiumSkillMaterial.Upload(2, 2, TextureFormat.RGBA32, rgb, false);
            result = Bake(art, alpha, 2);
            var captured = await NativePortraitTexture.CaptureAsync(
                result,
                new Rect(0, 0, 2, 2),
                2
            );
            if (_disposed)
                return false;
            if (!SkillMotion.MatchesDistortionProbe(captured.Rgba, rgb, alpha))
                throw new InvalidOperationException("BasicMasked output mismatch");
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.skill_animation.gpu_mask_ready"),
                ("shader", shader.name)
            );
            return true;
        }
        catch (Exception ex)
        {
            if (!_disposed)
                ReportFallback(ex.Message);
            return false;
        }
        finally
        {
            PremiumSkillMaterial.DestroyTexture(result);
            if (art)
                Object.Destroy(art);
        }
    }

    private static void ReportFallback(string reason) =>
        BppLog.WarnEvent(
            new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.skill_animation.gpu_mask_fallback"),
            ("reason", reason)
        );

    private RenderTexture Bake(Texture art, byte[] plane, int side)
    {
        var rgba = new byte[plane.Length * 4];
        for (int i = 0; i < plane.Length; i++)
            rgba[4 * i + 3] = plane[i];
        var mask = PremiumSkillMaterial.Upload(side, side, TextureFormat.RGBA32, rgba, true);
        var previous = RenderTexture.active;
        var target = new RenderTexture(
            art.width,
            art.height,
            0,
            RenderTextureFormat.ARGB32,
            RenderTextureReadWrite.sRGB
        )
        {
            hideFlags = HideFlags.DontUnloadUnusedAsset,
            name = "BPP_masked_" + art.name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        try
        {
            if (!target.Create())
                throw new InvalidOperationException("Cannot allocate masked skill art");
            _mask!.SetTexture("_MaskTexture", mask);
            Graphics.Blit(art, target, _mask, 0);
            return target;
        }
        catch
        {
            PremiumSkillMaterial.DestroyTexture(target);
            throw;
        }
        finally
        {
            RenderTexture.active = previous;
            _mask!.SetTexture("_MaskTexture", null);
            _mask.SetTexture("_MainTex", null);
            Object.Destroy(mask);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        if (_mask)
            Object.Destroy(_mask);
    }
}
