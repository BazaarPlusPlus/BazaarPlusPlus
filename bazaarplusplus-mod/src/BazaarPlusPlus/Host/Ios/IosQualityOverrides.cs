#nullable enable
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace BazaarPlusPlus.Host.Ios;

internal interface IQualitySettingsSurface
{
    int QualityLevel { get; }
    int AntiAliasing { get; set; }
    ShadowQuality Shadows { get; set; }
    int ShadowCascades { get; set; }
    float ShadowDistance { get; set; }
    int GlobalTextureMipmapLimit { get; set; }
}

internal interface IUrpQualitySurface
{
    int InstanceId { get; }
    bool IsAlive { get; }
    int? MsaaSampleCount { get; set; }
    int? ShadowCascadeCount { get; set; }
    float? ShadowDistance { get; set; }
    int? MainLightShadowmapResolution { get; set; }
    bool? SupportsSoftShadows { get; set; }
}

internal sealed class UnityQualitySettingsSurface : IQualitySettingsSurface
{
    internal static UnityQualitySettingsSurface Instance { get; } = new();

    public int QualityLevel => QualitySettings.GetQualityLevel();

    public int AntiAliasing
    {
        get => QualitySettings.antiAliasing;
        set => QualitySettings.antiAliasing = value;
    }

    public ShadowQuality Shadows
    {
        get => QualitySettings.shadows;
        set => QualitySettings.shadows = value;
    }

    public int ShadowCascades
    {
        get => QualitySettings.shadowCascades;
        set => QualitySettings.shadowCascades = value;
    }

    public float ShadowDistance
    {
        get => QualitySettings.shadowDistance;
        set => QualitySettings.shadowDistance = value;
    }

    public int GlobalTextureMipmapLimit
    {
        get => QualitySettings.globalTextureMipmapLimit;
        set => QualitySettings.globalTextureMipmapLimit = value;
    }
}

/// <summary>
/// Safe reflection wrapper for the subset of <c>UniversalRenderPipelineAsset</c> quality properties
/// that iOS overrides. Intentionally omits <c>supportsCameraOpaqueTexture</c> and
/// <c>supportsCameraDepthTexture</c> so VFX and card shaders stay visually intact.
/// </summary>
internal sealed class ReflectedUrpQualitySurface : IUrpQualitySurface
{
    private const string UniversalPipelineAssetTypeName =
        "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset";

    private readonly object _asset;
    private readonly Func<bool> _isAlive;
    private readonly PropertyInfo? _msaaSampleCount;
    private readonly PropertyInfo? _shadowCascadeCount;
    private readonly PropertyInfo? _shadowDistance;
    private readonly PropertyInfo? _mainLightShadowmapResolution;
    private readonly PropertyInfo? _supportsSoftShadows;
    private readonly MethodInfo? _setSupportsSoftShadows;
    private readonly FieldInfo? _supportsSoftShadowsField;

    private ReflectedUrpQualitySurface(
        object asset,
        int instanceId,
        Func<bool> isAlive,
        PropertyInfo? msaaSampleCount,
        PropertyInfo? shadowCascadeCount,
        PropertyInfo? shadowDistance,
        PropertyInfo? mainLightShadowmapResolution,
        PropertyInfo? supportsSoftShadows,
        MethodInfo? setSupportsSoftShadows,
        FieldInfo? supportsSoftShadowsField
    )
    {
        _asset = asset;
        InstanceId = instanceId;
        _isAlive = isAlive;
        _msaaSampleCount = msaaSampleCount;
        _shadowCascadeCount = shadowCascadeCount;
        _shadowDistance = shadowDistance;
        _mainLightShadowmapResolution = mainLightShadowmapResolution;
        _supportsSoftShadows = supportsSoftShadows;
        _setSupportsSoftShadows = setSupportsSoftShadows;
        _supportsSoftShadowsField = supportsSoftShadowsField;
    }

    public int InstanceId { get; }
    public bool IsAlive => _isAlive();

    public int? MsaaSampleCount
    {
        get => Read<int>(_msaaSampleCount);
        set => Write(_msaaSampleCount, value);
    }

    public int? ShadowCascadeCount
    {
        get => Read<int>(_shadowCascadeCount);
        set => Write(_shadowCascadeCount, value);
    }

    public float? ShadowDistance
    {
        get => Read<float>(_shadowDistance);
        set => Write(_shadowDistance, value);
    }

    public int? MainLightShadowmapResolution
    {
        get => Read<int>(_mainLightShadowmapResolution);
        set => Write(_mainLightShadowmapResolution, value);
    }

    public bool? SupportsSoftShadows
    {
        get => ReadSoftShadows();
        set => WriteSoftShadows(value);
    }

    internal static ReflectedUrpQualitySurface? TryCreate(RenderPipelineAsset? asset)
    {
        if (asset == null || asset.GetType().FullName != UniversalPipelineAssetTypeName)
            return null;

        return TryCreateUnchecked(asset, asset.GetInstanceID(), () => asset != null);
    }

    internal static ReflectedUrpQualitySurface? TryCreateUnchecked(
        object? asset,
        int instanceId,
        Func<bool> isAlive
    )
    {
        if (asset == null)
            return null;

        var type = asset.GetType();
        var msaa = WritableProperty(type, "msaaSampleCount", typeof(int));
        var cascades = WritableProperty(type, "shadowCascadeCount", typeof(int));
        var distance = WritableProperty(type, "shadowDistance", typeof(float));
        var shadowmap = WritableProperty(type, "mainLightShadowmapResolution", typeof(int));
        var softShadowsProp = ReadableProperty(type, "supportsSoftShadows", typeof(bool));
        var softShadowsSetter = softShadowsProp?.GetSetMethod(nonPublic: true);
        var softShadowsField = softShadowsSetter == null ? FindSoftShadowsField(type) : null;
        var hasSoftShadows = softShadowsSetter != null || softShadowsField != null;
        if (
            msaa == null
            && cascades == null
            && distance == null
            && shadowmap == null
            && !hasSoftShadows
        )
            return null;

        return new ReflectedUrpQualitySurface(
            asset,
            instanceId,
            isAlive,
            msaa,
            cascades,
            distance,
            shadowmap,
            hasSoftShadows ? softShadowsProp : null,
            softShadowsSetter,
            softShadowsField
        );
    }

    private bool? ReadSoftShadows()
    {
        if (!IsAlive)
            return null;
        try
        {
            if (_supportsSoftShadows != null)
                return _supportsSoftShadows.GetValue(_asset) is bool value ? value : null;
            if (_supportsSoftShadowsField != null)
                return _supportsSoftShadowsField.GetValue(_asset) is bool value ? value : null;
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void WriteSoftShadows(bool? value)
    {
        if (value is not { } actual || !IsAlive)
            return;
        try
        {
            if (_setSupportsSoftShadows != null)
                _setSupportsSoftShadows.Invoke(_asset, [actual]);
            else
                _supportsSoftShadowsField?.SetValue(_asset, actual);
        }
        catch (Exception) { }
    }

    private T? Read<T>(PropertyInfo? property)
        where T : struct
    {
        if (property == null || !IsAlive)
            return null;
        try
        {
            return property.GetValue(_asset) is T value ? value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Write<T>(PropertyInfo? property, T? value)
        where T : struct
    {
        if (property == null || value is not { } actual || !IsAlive)
            return;
        try
        {
            property.SetValue(_asset, actual);
        }
        catch (Exception) { }
    }

    private static PropertyInfo? WritableProperty(Type type, string name, Type propertyType)
    {
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        return
            property is { CanRead: true, CanWrite: true } && property.PropertyType == propertyType
            ? property
            : null;
    }

    private static PropertyInfo? ReadableProperty(Type type, string name, Type propertyType)
    {
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        return property is { CanRead: true } && property.PropertyType == propertyType
            ? property
            : null;
    }

    private static FieldInfo? FindSoftShadowsField(Type type)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var field =
            type.GetField("m_SoftShadowsSupported", flags)
            ?? type.GetField("m_SupportsSoftShadows", flags);
        return field is { FieldType: var fieldType } && fieldType == typeof(bool) ? field : null;
    }
}

/// <summary>
/// Applies safe, reversible iOS GPU-power overrides on top of Mac's default <c>PC High</c>
/// <see cref="QualitySettings"/> and active URP pipeline asset. Caps MSAA and shadow cost without
/// ever raising already-lower values or disabling URP opaque/depth textures.
/// </summary>
internal sealed class IosQualityOverrides : IDisposable
{
    internal const int NormalMaxQualityMsaa = 0;
    internal const int ReducedMaxQualityMsaa = 0;
    internal const int NormalMaxUrpMsaa = 1;
    internal const int ReducedMaxUrpMsaa = 1;
    internal const int MaxShadowCascades = 1;
    internal const float MaxShadowDistance = 0f;
    internal const int MaxMainLightShadowmapResolution = 256;
    internal const int MinTextureMipmapLimit = 1;

    private readonly IQualitySettingsSurface _quality;
    private readonly Dictionary<int, QualitySnapshot> _originalQualityByLevel = new();
    private IUrpQualitySurface? _modifiedUrp;
    private UrpSnapshot _originalUrp;

    internal IosQualityOverrides()
        : this(UnityQualitySettingsSurface.Instance) { }

    internal IosQualityOverrides(IQualitySettingsSurface quality)
    {
        _quality = quality ?? throw new ArgumentNullException(nameof(quality));
    }

    internal static RenderPipelineAsset? ResolveActiveRenderPipeline() =>
        GraphicsSettings.currentRenderPipeline ?? QualitySettings.renderPipeline;

    internal void Apply(bool lowPowerMode, int thermalTier, RenderPipelineAsset? asset) =>
        Apply(lowPowerMode, thermalTier, ReflectedUrpQualitySurface.TryCreate(asset));

    internal void Apply(bool lowPowerMode, int thermalTier, IUrpQualitySurface? currentUrp)
    {
        var reduceMsaa = lowPowerMode || thermalTier >= 2;
        ApplyQualitySettings(reduceMsaa);
        ApplyUrpAsset(reduceMsaa, currentUrp);
    }

    public void Dispose()
    {
        RestoreUrpAsset();
        try
        {
            var activeLevel = _quality.QualityLevel;
            if (_originalQualityByLevel.TryGetValue(activeLevel, out var original))
            {
                _quality.AntiAliasing = original.AntiAliasing;
                _quality.Shadows = original.Shadows;
                _quality.ShadowCascades = original.ShadowCascades;
                _quality.ShadowDistance = original.ShadowDistance;
                _quality.GlobalTextureMipmapLimit = original.GlobalTextureMipmapLimit;
            }
        }
        catch (Exception) { }
        _originalQualityByLevel.Clear();
    }

    private void ApplyQualitySettings(bool reduceMsaa)
    {
        try
        {
            var level = _quality.QualityLevel;
            if (!_originalQualityByLevel.TryGetValue(level, out var original))
            {
                original = new QualitySnapshot(
                    _quality.AntiAliasing,
                    _quality.Shadows,
                    _quality.ShadowCascades,
                    _quality.ShadowDistance,
                    _quality.GlobalTextureMipmapLimit
                );
                _originalQualityByLevel[level] = original;
            }

            var maxAa = reduceMsaa ? ReducedMaxQualityMsaa : NormalMaxQualityMsaa;
            var desiredAa = Math.Min(original.AntiAliasing, maxAa);
            if (_quality.AntiAliasing != desiredAa)
                _quality.AntiAliasing = desiredAa;

            var desiredShadows = ShadowQuality.Disable;
            if (_quality.Shadows > desiredShadows)
                _quality.Shadows = desiredShadows;

            var desiredCascades = Math.Min(original.ShadowCascades, MaxShadowCascades);
            if (_quality.ShadowCascades > desiredCascades)
                _quality.ShadowCascades = desiredCascades;

            var desiredDistance = Math.Min(original.ShadowDistance, MaxShadowDistance);
            if (_quality.ShadowDistance > desiredDistance + 0.001f)
                _quality.ShadowDistance = desiredDistance;

            var desiredMipmapLimit = Math.Max(
                original.GlobalTextureMipmapLimit,
                MinTextureMipmapLimit
            );
            if (_quality.GlobalTextureMipmapLimit < desiredMipmapLimit)
                _quality.GlobalTextureMipmapLimit = desiredMipmapLimit;
        }
        catch (Exception) { }
    }

    private void ApplyUrpAsset(bool reduceMsaa, IUrpQualitySurface? currentUrp)
    {
        if (currentUrp == null || !currentUrp.IsAlive)
        {
            RestoreUrpAsset();
            return;
        }

        if (
            _modifiedUrp != null
            && (!_modifiedUrp.IsAlive || _modifiedUrp.InstanceId != currentUrp.InstanceId)
        )
        {
            RestoreUrpAsset();
        }

        if (_modifiedUrp == null)
        {
            _originalUrp = new UrpSnapshot(
                currentUrp.MsaaSampleCount,
                currentUrp.ShadowCascadeCount,
                currentUrp.ShadowDistance,
                currentUrp.MainLightShadowmapResolution,
                currentUrp.SupportsSoftShadows
            );
            _modifiedUrp = currentUrp;
        }

        if (_originalUrp.MsaaSampleCount is { } originalMsaa)
        {
            var maxMsaa = reduceMsaa ? ReducedMaxUrpMsaa : NormalMaxUrpMsaa;
            var desiredMsaa = Math.Min(originalMsaa, maxMsaa);
            if (currentUrp.MsaaSampleCount != desiredMsaa)
                currentUrp.MsaaSampleCount = desiredMsaa;
        }

        if (_originalUrp.ShadowCascadeCount is { } originalCascades)
        {
            var desiredCascades = Math.Min(originalCascades, MaxShadowCascades);
            if (currentUrp.ShadowCascadeCount is { } curCascades && curCascades > desiredCascades)
                currentUrp.ShadowCascadeCount = desiredCascades;
        }

        if (_originalUrp.ShadowDistance is { } originalDistance)
        {
            var desiredDistance = Math.Min(originalDistance, MaxShadowDistance);
            if (
                currentUrp.ShadowDistance is { } curDistance
                && curDistance > desiredDistance + 0.001f
            )
                currentUrp.ShadowDistance = desiredDistance;
        }

        if (_originalUrp.MainLightShadowmapResolution is { } originalRes)
        {
            var desiredRes = Math.Min(originalRes, MaxMainLightShadowmapResolution);
            if (currentUrp.MainLightShadowmapResolution is { } curRes && curRes > desiredRes)
                currentUrp.MainLightShadowmapResolution = desiredRes;
        }

        if (_originalUrp.SupportsSoftShadows.HasValue && currentUrp.SupportsSoftShadows == true)
            currentUrp.SupportsSoftShadows = false;
    }

    private void RestoreUrpAsset()
    {
        if (_modifiedUrp == null)
            return;

        if (_modifiedUrp.IsAlive)
        {
            if (_originalUrp.MsaaSampleCount is { } msaa)
                _modifiedUrp.MsaaSampleCount = msaa;
            if (_originalUrp.ShadowCascadeCount is { } cascades)
                _modifiedUrp.ShadowCascadeCount = cascades;
            if (_originalUrp.ShadowDistance is { } distance)
                _modifiedUrp.ShadowDistance = distance;
            if (_originalUrp.MainLightShadowmapResolution is { } resolution)
                _modifiedUrp.MainLightShadowmapResolution = resolution;
            if (_originalUrp.SupportsSoftShadows is { } softShadows)
                _modifiedUrp.SupportsSoftShadows = softShadows;
        }

        _modifiedUrp = null;
        _originalUrp = default;
    }

    private readonly record struct QualitySnapshot(
        int AntiAliasing,
        ShadowQuality Shadows,
        int ShadowCascades,
        float ShadowDistance,
        int GlobalTextureMipmapLimit
    );

    private readonly record struct UrpSnapshot(
        int? MsaaSampleCount,
        int? ShadowCascadeCount,
        float? ShadowDistance,
        int? MainLightShadowmapResolution,
        bool? SupportsSoftShadows
    );
}
