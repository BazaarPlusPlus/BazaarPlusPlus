using BazaarPlusPlus.Core.Performance;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BazaarPlusPlus.Android.Game;

internal readonly record struct AndroidPipelineQuality(
    float Scale,
    int Samples,
    int Cascades,
    float Distance,
    int Resolution,
    bool Soft,
    bool MainShadows = true,
    bool AdditionalShadows = true,
    bool LinearUpscaling = false
)
{
    public const int DefaultMaxRenderPixels = 1920 * 1080;
    public const float MinAutoRenderScale = 0.5f;
    public const int MaxShadowResolution = 256;

    public AndroidPipelineQuality Limit(
        int percent,
        bool batterySaver,
        float thermalScaleCap = 1f,
        int screenWidth = 0,
        int screenHeight = 0
    )
    {
        var baseScale = percent >= 100 ? Scale : Math.Min(Scale, Math.Max(10, percent) / 100f);
        if (screenWidth > 0 && screenHeight > 0)
        {
            var pixels = (double)screenWidth * screenHeight;
            if (pixels > DefaultMaxRenderPixels)
            {
                var budgetScale = Math.Max(
                    MinAutoRenderScale,
                    (float)Math.Round(Math.Sqrt(DefaultMaxRenderPixels / pixels), 2)
                );
                baseScale = Math.Min(baseScale, budgetScale);
            }
        }
        var sanitizedThermal = thermalScaleCap is > 0f and <= 1f ? thermalScaleCap : 1f;
        var scale =
            MobilePowerPolicy.ResolveRenderScale(baseScale, sanitizedThermal, batterySaver)
            ?? baseScale;
        return new(
            scale,
            Math.Min(Samples, 1),
            Math.Min(Cascades, 1),
            0f,
            Math.Min(Resolution, MaxShadowResolution),
            false,
            false,
            false,
            scale < 0.999f || LinearUpscaling
        );
    }

    // Preserve any further reductions made by the game after our last write.
    public AndroidPipelineQuality Rebase(
        AndroidPipelineQuality last,
        AndroidPipelineQuality original
    ) =>
        new(
            Scale == last.Scale ? original.Scale : Scale,
            Samples == last.Samples ? original.Samples : Samples,
            Cascades == last.Cascades ? original.Cascades : Cascades,
            Distance == last.Distance ? original.Distance : Distance,
            Resolution == last.Resolution ? original.Resolution : Resolution,
            Soft == last.Soft ? original.Soft : Soft,
            MainShadows == last.MainShadows ? original.MainShadows : MainShadows,
            AdditionalShadows == last.AdditionalShadows
                ? original.AdditionalShadows
                : AdditionalShadows,
            LinearUpscaling == last.LinearUpscaling ? original.LinearUpscaling : LinearUpscaling
        );
}

internal sealed class AndroidRenderScale(
    Func<int> percent,
    Func<bool> batterySaver,
    Func<float> thermalScaleCap
) : IDisposable
{
    public const int NativePercent = 100;
    private UniversalRenderPipelineAsset? _asset;
    private AndroidPipelineQuality _original;
    private AndroidPipelineQuality _last;
    private UpscalingFilterSelection _originalUpscaling;
    private UpscalingFilterSelection _lastUpscaling;
    private float _nextAt;
    private bool _logged;

    public void Tick(float now)
    {
        if (now < _nextAt)
            return;
        _nextAt = now + 1;
        var current =
            GraphicsSettings.currentRenderPipeline?.TryCast<UniversalRenderPipelineAsset>();
        if (_asset is not null && (current == null || current.Pointer != _asset.Pointer))
            Restore();
        if (current == null)
            return;

        var currentUpscaling = current.upscalingFilter;
        var quality = Read(current, currentUpscaling);
        if (!_logged)
        {
            _logged = true;
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.render_scale.quality_probe"),
                ("msaa_sample_count", quality.Samples),
                ("supports_hdr", current.supportsHDR),
                ("shadow_cascade_count", quality.Cascades),
                ("shadow_distance", quality.Distance),
                ("main_light_shadowmap_resolution", quality.Resolution),
                ("supports_soft_shadows", quality.Soft),
                ("supports_main_light_shadows", quality.MainShadows),
                ("supports_additional_light_shadows", quality.AdditionalShadows),
                ("upscaling_filter", currentUpscaling.ToString()),
                ("render_scale", quality.Scale),
                ("supports_camera_opaque_texture", current.supportsCameraOpaqueTexture),
                ("supports_camera_depth_texture", current.supportsCameraDepthTexture),
                ("quality_level", QualitySettings.GetQualityLevel()),
                ("v_sync_count", QualitySettings.vSyncCount),
                ("screen_w", Screen.width),
                ("screen_h", Screen.height)
            );
        }
        if (_asset is null)
        {
            _original = quality;
            _originalUpscaling = currentUpscaling;
        }
        else
        {
            _original = quality.Rebase(_last, _original);
            if (currentUpscaling != _lastUpscaling)
                _originalUpscaling = currentUpscaling;
        }
        _asset = current;
        _last = _original.Limit(
            percent(),
            batterySaver(),
            thermalScaleCap(),
            Screen.width,
            Screen.height
        );
        _lastUpscaling = _last.LinearUpscaling
            ? UpscalingFilterSelection.Linear
            : _originalUpscaling;
        Apply(current, quality, _last, currentUpscaling, _lastUpscaling);
    }

    private static AndroidPipelineQuality Read(
        UniversalRenderPipelineAsset asset,
        UpscalingFilterSelection upscaling
    ) =>
        new(
            asset.renderScale,
            asset.msaaSampleCount,
            asset.shadowCascadeCount,
            asset.shadowDistance,
            asset.mainLightShadowmapResolution,
            asset.supportsSoftShadows,
            asset.supportsMainLightShadows,
            asset.supportsAdditionalLightShadows,
            upscaling == UpscalingFilterSelection.Linear
        );

    private static void Apply(
        UniversalRenderPipelineAsset asset,
        AndroidPipelineQuality current,
        AndroidPipelineQuality target,
        UpscalingFilterSelection currentUpscaling,
        UpscalingFilterSelection targetUpscaling
    )
    {
        if (current.Scale != target.Scale)
            asset.renderScale = target.Scale;
        if (current.Samples != target.Samples)
            asset.msaaSampleCount = target.Samples;
        if (current.Cascades != target.Cascades)
            asset.shadowCascadeCount = target.Cascades;
        if (current.Distance != target.Distance)
            asset.shadowDistance = target.Distance;
        if (current.Resolution != target.Resolution)
            asset.mainLightShadowmapResolution = target.Resolution;
        if (current.Soft != target.Soft)
            asset.supportsSoftShadows = target.Soft;
        if (current.MainShadows != target.MainShadows)
            asset.supportsMainLightShadows = target.MainShadows;
        if (current.AdditionalShadows != target.AdditionalShadows)
            asset.supportsAdditionalLightShadows = target.AdditionalShadows;
        if (currentUpscaling != targetUpscaling)
            asset.upscalingFilter = targetUpscaling;
    }

    public void Dispose() => Restore();

    private void Restore()
    {
        if (_asset != null)
        {
            var currentUpscaling = _asset.upscalingFilter;
            var current = Read(_asset, currentUpscaling);
            var targetUpscaling =
                currentUpscaling == _lastUpscaling ? _originalUpscaling : currentUpscaling;
            Apply(
                _asset,
                current,
                current.Rebase(_last, _original),
                currentUpscaling,
                targetUpscaling
            );
        }
        _asset = null;
    }
}
