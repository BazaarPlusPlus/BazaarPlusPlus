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
    bool Soft
)
{
    public AndroidPipelineQuality Limit(int percent, bool constrained) =>
        new(
            percent >= 100 ? Scale : Math.Min(Scale, Math.Max(10, percent) / 100f),
            Math.Min(Samples, constrained ? 1 : 2),
            Math.Min(Cascades, 1),
            Math.Min(Distance, 20f),
            Math.Min(Resolution, 1024),
            Soft && !constrained
        );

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
            Soft == last.Soft ? original.Soft : Soft
        );
}

internal sealed class AndroidRenderScale(Func<int> percent, Func<bool> constrained) : IDisposable
{
    public const int NativePercent = 100;
    private UniversalRenderPipelineAsset? _asset;
    private AndroidPipelineQuality _original;
    private AndroidPipelineQuality _last;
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

        var quality = Read(current);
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
                ("render_scale", quality.Scale),
                ("supports_camera_opaque_texture", current.supportsCameraOpaqueTexture),
                ("supports_camera_depth_texture", current.supportsCameraDepthTexture),
                ("quality_level", QualitySettings.GetQualityLevel()),
                ("v_sync_count", QualitySettings.vSyncCount)
            );
        }
        _original = _asset is null ? quality : quality.Rebase(_last, _original);
        _asset = current;
        _last = _original.Limit(percent(), constrained());
        Apply(current, quality, _last);
    }

    private static AndroidPipelineQuality Read(UniversalRenderPipelineAsset asset) =>
        new(
            asset.renderScale,
            asset.msaaSampleCount,
            asset.shadowCascadeCount,
            asset.shadowDistance,
            asset.mainLightShadowmapResolution,
            asset.supportsSoftShadows
        );

    private static void Apply(
        UniversalRenderPipelineAsset asset,
        AndroidPipelineQuality current,
        AndroidPipelineQuality target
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
    }

    public void Dispose() => Restore();

    private void Restore()
    {
        if (_asset != null)
        {
            var current = Read(_asset);
            Apply(_asset, current, current.Rebase(_last, _original));
        }
        _asset = null;
    }
}
