#nullable enable
using UnityEngine;
using UnityEngine.Rendering;

namespace BazaarPlusPlus.GameInterop.GraphicsUpscaling;

internal sealed class UrpUpscalingAdapter : IDisposable
{
    private UrpAssetSurface? _modifiedAsset;
    private AssetSnapshot _original;
    private RenderPipelineAsset? _surfaceSource;
    private UrpAssetSurface? _surface;

    internal UrpUpscalingState Apply(bool enabled, float renderScale, float fsrSharpness)
    {
        var currentAsset = ResolveSurface(GraphicsSettings.currentRenderPipeline);
        if (currentAsset == null)
        {
            Restore();
            return Unavailable(fsrSharpness);
        }

        if (!enabled)
        {
            Restore();
            return Observe(currentAsset);
        }

        if (
            _modifiedAsset == null
            || !_modifiedAsset.IsAlive
            || _modifiedAsset.InstanceId != currentAsset.InstanceId
        )
        {
            Restore();
            _modifiedAsset = currentAsset;
            _original = AssetSnapshot.Capture(currentAsset);
        }

        var targetScale = Mathf.Clamp(renderScale, 0.1f, 1f);
        if (currentAsset.RenderScale != targetScale)
            currentAsset.RenderScale = targetScale;
        if (currentAsset.Filter != UrpUpscalingFilter.Fsr)
            currentAsset.SetFsrFilter();
        if (!currentAsset.FsrOverrideSharpness)
            currentAsset.FsrOverrideSharpness = true;
        var targetSharpness = Mathf.Clamp01(fsrSharpness);
        if (currentAsset.FsrSharpness != targetSharpness)
            currentAsset.FsrSharpness = targetSharpness;

        // Keep dynamic-resolution scaling neutral so future quality presets cannot scale a
        // second time on top of the explicit URP scale.
        if (
            !Mathf.Approximately(ScalableBufferManager.widthScaleFactor, 1f)
            || !Mathf.Approximately(ScalableBufferManager.heightScaleFactor, 1f)
        )
        {
            ScalableBufferManager.ResizeBuffers(1f, 1f);
        }

        return Observe(currentAsset);
    }

    private UrpAssetSurface? ResolveSurface(RenderPipelineAsset? asset)
    {
        if (asset != null && ReferenceEquals(asset, _surfaceSource))
            return _surface;

        _surfaceSource = asset;
        _surface = UrpAssetSurface.TryCreate(asset);
        return _surface;
    }

    public void Dispose() => Restore();

    private void Restore()
    {
        if (_modifiedAsset == null)
            return;

        if (_modifiedAsset.IsAlive)
            _original.Restore(_modifiedAsset);
        ScalableBufferManager.ResizeBuffers(
            _original.DynamicWidthScale,
            _original.DynamicHeightScale
        );
        _modifiedAsset = null;
        _original = default;
    }

    private static UrpUpscalingState Observe(UrpAssetSurface asset)
    {
        var outputWidth = Screen.width;
        var outputHeight = Screen.height;
        var scale = asset.RenderScale;
        return new UrpUpscalingState(
            true,
            asset.Filter,
            scale,
            asset.FsrSharpness,
            outputWidth,
            outputHeight,
            Mathf.CeilToInt(outputWidth * scale),
            Mathf.CeilToInt(outputHeight * scale),
            ScalableBufferManager.widthScaleFactor,
            ScalableBufferManager.heightScaleFactor
        );
    }

    private static UrpUpscalingState Unavailable(float fsrSharpness) =>
        new(
            false,
            UrpUpscalingFilter.Auto,
            1f,
            Mathf.Clamp01(fsrSharpness),
            Screen.width,
            Screen.height,
            Screen.width,
            Screen.height,
            ScalableBufferManager.widthScaleFactor,
            ScalableBufferManager.heightScaleFactor
        );

    private readonly record struct AssetSnapshot(
        float RenderScale,
        UrpUpscalingFilter Filter,
        bool FsrOverrideSharpness,
        float FsrSharpness,
        float DynamicWidthScale,
        float DynamicHeightScale
    )
    {
        internal static AssetSnapshot Capture(UrpAssetSurface asset) =>
            new(
                asset.RenderScale,
                asset.Filter,
                asset.FsrOverrideSharpness,
                asset.FsrSharpness,
                ScalableBufferManager.widthScaleFactor,
                ScalableBufferManager.heightScaleFactor
            );

        internal void Restore(UrpAssetSurface asset)
        {
            asset.RenderScale = RenderScale;
            asset.Filter = Filter;
            asset.FsrOverrideSharpness = FsrOverrideSharpness;
            asset.FsrSharpness = FsrSharpness;
        }
    }
}
