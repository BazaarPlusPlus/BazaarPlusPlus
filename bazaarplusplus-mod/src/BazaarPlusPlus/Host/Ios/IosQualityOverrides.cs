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
    int AsyncUploadBufferSize { get; set; }
}

internal interface ISsaoFeatureSurface
{
    int InstanceId { get; }
    bool IsAlive { get; }
    bool? IsActive { get; }
    void SetActive(bool active);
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
    IReadOnlyList<ISsaoFeatureSurface> SsaoFeatures { get; }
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

    public int AsyncUploadBufferSize
    {
        get => QualitySettings.asyncUploadBufferSize;
        set => QualitySettings.asyncUploadBufferSize = value;
    }
}

internal sealed class ReflectedSsaoFeature : ISsaoFeatureSurface
{
    internal const string SsaoTypeName =
        "UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusion";

    private static readonly Dictionary<Type, FieldInfo?> RendererDataListFields = new();
    private static readonly Dictionary<Type, FieldInfo?> RendererFeaturesFields = new();
    private static readonly Dictionary<Type, FeatureMembers?> FeatureMembersByType = new();

    private readonly object _feature;
    private readonly Func<bool> _isAlive;
    private readonly Func<bool> _isActive;
    private readonly MethodInfo _setActive;

    private ReflectedSsaoFeature(
        object feature,
        int instanceId,
        Func<bool> isAlive,
        PropertyInfo isActive,
        MethodInfo setActive
    )
    {
        _feature = feature;
        InstanceId = instanceId;
        _isAlive = isAlive;
        _isActive =
            (Func<bool>)isActive.GetGetMethod()!.CreateDelegate(typeof(Func<bool>), feature);
        _setActive = setActive;
    }

    public int InstanceId { get; }
    public bool IsAlive => _isAlive();

    public bool? IsActive
    {
        get
        {
            if (!IsAlive)
                return null;
            try
            {
                return _isActive();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    public void SetActive(bool active)
    {
        if (!IsAlive)
            return;
        try
        {
            _setActive.Invoke(_feature, [active]);
        }
        catch (Exception) { }
    }

    internal static IReadOnlyList<ISsaoFeatureSurface> Discover(
        object? asset,
        Func<object, int>? getInstanceId = null,
        Func<object, bool>? isFeatureAlive = null,
        Func<Type, bool>? isSsaoType = null
    )
    {
        if (asset == null || (asset is UnityEngine.Object unityAsset && unityAsset == null))
            return [];

        try
        {
            var rendererDataListField = GetRendererDataListField(asset.GetType());
            if (
                rendererDataListField?.GetValue(asset)
                is not System.Collections.IEnumerable renderers
            )
                return [];

            var matchType = isSsaoType ?? (static t => t.FullName == SsaoTypeName);
            List<ISsaoFeatureSurface>? discovered = null;
            HashSet<int>? seen = null;

            foreach (var rendererData in renderers)
            {
                if (
                    rendererData == null
                    || (rendererData is UnityEngine.Object unityRenderer && unityRenderer == null)
                )
                    continue;
                var featuresField = GetRendererFeaturesField(rendererData.GetType());
                if (
                    featuresField?.GetValue(rendererData) is not System.Collections.IEnumerable list
                )
                    continue;

                foreach (var item in list)
                {
                    if (item == null || (item is UnityEngine.Object unityItem && unityItem == null))
                        continue;

                    var featureType = item.GetType();
                    if (!matchType(featureType))
                        continue;

                    var members = GetFeatureMembers(featureType);
                    if (members == null)
                        continue;

                    int id;
                    Func<bool> alive;
                    if (getInstanceId != null)
                    {
                        id = getInstanceId(item);
                        alive =
                            isFeatureAlive != null ? () => isFeatureAlive(item) : static () => true;
                    }
                    else if (item is UnityEngine.Object unityObject)
                    {
                        id = unityObject.GetInstanceID();
                        alive = () => unityObject != null;
                    }
                    else
                    {
                        continue;
                    }

                    seen ??= [];
                    if (!seen.Add(id))
                        continue;

                    discovered ??= [];
                    discovered.Add(
                        new ReflectedSsaoFeature(
                            item,
                            id,
                            alive,
                            members.Value.IsActive,
                            members.Value.SetActive
                        )
                    );
                }
            }

            return discovered ?? (IReadOnlyList<ISsaoFeatureSurface>)[];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static FieldInfo? GetRendererDataListField(Type assetType)
    {
        if (RendererDataListFields.TryGetValue(assetType, out var field))
            return field;
        field = assetType.GetField(
            "m_RendererDataList",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        );
        RendererDataListFields[assetType] = field;
        return field;
    }

    private static FieldInfo? GetRendererFeaturesField(Type rendererDataType)
    {
        if (RendererFeaturesFields.TryGetValue(rendererDataType, out var field))
            return field;
        field = rendererDataType.GetField(
            "m_RendererFeatures",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        );
        RendererFeaturesFields[rendererDataType] = field;
        return field;
    }

    private static FeatureMembers? GetFeatureMembers(Type featureType)
    {
        if (FeatureMembersByType.TryGetValue(featureType, out var cached))
            return cached;
        var isActiveProp = featureType.GetProperty(
            "isActive",
            BindingFlags.Public | BindingFlags.Instance
        );
        var setActiveMethod = featureType.GetMethod(
            "SetActive",
            BindingFlags.Public | BindingFlags.Instance,
            null,
            [typeof(bool)],
            null
        );
        FeatureMembers? resolved =
            isActiveProp is { CanRead: true }
            && isActiveProp.PropertyType == typeof(bool)
            && setActiveMethod != null
                ? new FeatureMembers(isActiveProp, setActiveMethod)
                : null;
        FeatureMembersByType[featureType] = resolved;
        return resolved;
    }

    private readonly record struct FeatureMembers(PropertyInfo IsActive, MethodInfo SetActive);
}

/// <summary>
/// Safe reflection wrapper for the subset of <c>UniversalRenderPipelineAsset</c> quality properties
/// and renderer features that iOS overrides. Intentionally omits <c>supportsCameraOpaqueTexture</c>
/// and <c>supportsCameraDepthTexture</c> so VFX and card shaders stay visually intact.
/// </summary>
internal sealed class ReflectedUrpQualitySurface : IUrpQualitySurface
{
    private const string UniversalPipelineAssetTypeName =
        "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset";

    private readonly object _asset;
    private readonly Func<bool> _isAlive;
    private readonly Func<int>? _getMsaaSampleCount;
    private readonly PropertyInfo? _msaaSampleCount;
    private readonly Func<int>? _getShadowCascadeCount;
    private readonly PropertyInfo? _shadowCascadeCount;
    private readonly Func<float>? _getShadowDistance;
    private readonly PropertyInfo? _shadowDistance;
    private readonly Func<int>? _getMainLightShadowmapResolution;
    private readonly PropertyInfo? _mainLightShadowmapResolution;
    private readonly Func<bool>? _getSupportsSoftShadows;
    private readonly MethodInfo? _setSupportsSoftShadows;
    private readonly FieldInfo? _supportsSoftShadowsField;
    private readonly IReadOnlyList<ISsaoFeatureSurface> _ssaoFeatures;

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
        FieldInfo? supportsSoftShadowsField,
        IReadOnlyList<ISsaoFeatureSurface> ssaoFeatures
    )
    {
        _asset = asset;
        InstanceId = instanceId;
        _isAlive = isAlive;
        _msaaSampleCount = msaaSampleCount;
        _getMsaaSampleCount = (Func<int>?)
            msaaSampleCount?.GetGetMethod(true)?.CreateDelegate(typeof(Func<int>), asset);
        _shadowCascadeCount = shadowCascadeCount;
        _getShadowCascadeCount = (Func<int>?)
            shadowCascadeCount?.GetGetMethod(true)?.CreateDelegate(typeof(Func<int>), asset);
        _shadowDistance = shadowDistance;
        _getShadowDistance = (Func<float>?)
            shadowDistance?.GetGetMethod(true)?.CreateDelegate(typeof(Func<float>), asset);
        _mainLightShadowmapResolution = mainLightShadowmapResolution;
        _getMainLightShadowmapResolution = (Func<int>?)
            mainLightShadowmapResolution
                ?.GetGetMethod(true)
                ?.CreateDelegate(typeof(Func<int>), asset);
        _getSupportsSoftShadows = (Func<bool>?)
            supportsSoftShadows?.GetGetMethod(true)?.CreateDelegate(typeof(Func<bool>), asset);
        _setSupportsSoftShadows = setSupportsSoftShadows;
        _supportsSoftShadowsField = supportsSoftShadowsField;
        _ssaoFeatures = ssaoFeatures;
    }

    public int InstanceId { get; }
    public bool IsAlive => _isAlive();
    public IReadOnlyList<ISsaoFeatureSurface> SsaoFeatures => _ssaoFeatures;

    public int? MsaaSampleCount
    {
        get => Read(_getMsaaSampleCount);
        set => Write(_msaaSampleCount, value);
    }

    public int? ShadowCascadeCount
    {
        get => Read(_getShadowCascadeCount);
        set => Write(_shadowCascadeCount, value);
    }

    public float? ShadowDistance
    {
        get => Read(_getShadowDistance);
        set => Write(_shadowDistance, value);
    }

    public int? MainLightShadowmapResolution
    {
        get => Read(_getMainLightShadowmapResolution);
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
        Func<bool> isAlive,
        Func<object, int>? getFeatureId = null,
        Func<object, bool>? isFeatureAlive = null,
        Func<Type, bool>? isSsaoType = null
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
        var ssaoFeatures = ReflectedSsaoFeature.Discover(
            asset,
            getFeatureId,
            isFeatureAlive,
            isSsaoType
        );
        if (
            msaa == null
            && cascades == null
            && distance == null
            && shadowmap == null
            && !hasSoftShadows
            && ssaoFeatures.Count == 0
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
            softShadowsField,
            ssaoFeatures
        );
    }

    private bool? ReadSoftShadows()
    {
        if (!IsAlive)
            return null;
        try
        {
            if (_getSupportsSoftShadows != null)
                return _getSupportsSoftShadows();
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

    private T? Read<T>(Func<T>? property)
        where T : struct
    {
        if (property == null || !IsAlive)
            return null;
        try
        {
            return property();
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
    internal const int MaxQualityMsaa = 0;
    internal const int MaxUrpMsaa = 1;
    internal const int MaxShadowCascades = 1;
    internal const float MaxShadowDistance = 0f;
    internal const int MaxMainLightShadowmapResolution = 256;
    internal const int MinTextureMipmapLimit = 1;
    internal const int MaxAsyncUploadBufferSize = 8;

    private readonly IQualitySettingsSurface _quality;
    private readonly Dictionary<int, QualitySnapshot> _originalQualityByLevel = new();
    private readonly Dictionary<int, TrackedSsaoFeature> _modifiedSsao = new();
    private readonly HashSet<int> _currentSsaoIds = new();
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

    private object? _cachedPipelineAsset;
    private ReflectedUrpQualitySurface? _cachedSurface;

    internal void Apply(RenderPipelineAsset? asset) =>
        Apply(ResolveSurface(asset == null ? null : asset, ReflectedUrpQualitySurface.TryCreate));

    internal ReflectedUrpQualitySurface? ResolveSurface<T>(
        T? asset,
        Func<T, ReflectedUrpQualitySurface?> create
    )
        where T : class
    {
        if (!ReferenceEquals(_cachedPipelineAsset, asset))
        {
            _cachedSurface = asset == null ? null : create(asset);
            _cachedPipelineAsset = asset;
        }
        return _cachedSurface;
    }

    internal void Apply(IUrpQualitySurface? currentUrp)
    {
        ApplyQualitySettings();
        ApplyUrpAsset(currentUrp);
    }

    public void Dispose()
    {
        _cachedPipelineAsset = null;
        _cachedSurface = null;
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
                _quality.AsyncUploadBufferSize = original.AsyncUploadBufferSize;
            }
        }
        catch (Exception) { }
        _originalQualityByLevel.Clear();
    }

    private void ApplyQualitySettings()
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
                    _quality.GlobalTextureMipmapLimit,
                    _quality.AsyncUploadBufferSize
                );
                _originalQualityByLevel[level] = original;
            }

            var desiredAa = Math.Min(original.AntiAliasing, MaxQualityMsaa);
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

            var desiredAsyncUploadBuffer = Math.Min(
                original.AsyncUploadBufferSize,
                MaxAsyncUploadBufferSize
            );
            if (_quality.AsyncUploadBufferSize > desiredAsyncUploadBuffer)
                _quality.AsyncUploadBufferSize = desiredAsyncUploadBuffer;
        }
        catch (Exception) { }
    }

    private void ApplyUrpAsset(IUrpQualitySurface? currentUrp)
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
            RestoreUrpProperties();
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

        ApplySsaoFeatures(currentUrp.SsaoFeatures);

        if (_originalUrp.MsaaSampleCount is { } originalMsaa)
        {
            var desiredMsaa = Math.Min(originalMsaa, MaxUrpMsaa);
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

    private void ApplySsaoFeatures(IReadOnlyList<ISsaoFeatureSurface> features)
    {
        _currentSsaoIds.Clear();
        for (var i = 0; i < features.Count; i++)
            _currentSsaoIds.Add(features[i].InstanceId);
        RestoreSsaoFeatures(_currentSsaoIds);

        for (var i = 0; i < features.Count; i++)
        {
            var feature = features[i];
            if (!feature.IsAlive)
                continue;
            var currentActive = feature.IsActive;
            if (currentActive is not { } isActive)
                continue;
            if (
                !_modifiedSsao.TryGetValue(feature.InstanceId, out var existing)
                || !existing.Feature.IsAlive
            )
            {
                _modifiedSsao[feature.InstanceId] = new TrackedSsaoFeature(feature, isActive);
            }
            if (isActive)
                feature.SetActive(false);
        }
    }

    private void RestoreSsaoFeatures(HashSet<int>? keepIds)
    {
        if (_modifiedSsao.Count == 0)
            return;

        List<int>? toRemove = null;
        foreach (var (id, tracked) in _modifiedSsao)
        {
            if (keepIds != null && keepIds.Contains(id) && tracked.Feature.IsAlive)
                continue;
            if (tracked.Feature.IsAlive && tracked.Feature.IsActive is { } active)
            {
                if (active != tracked.OriginalActive)
                    tracked.Feature.SetActive(tracked.OriginalActive);
            }
            toRemove ??= [];
            toRemove.Add(id);
        }

        if (toRemove != null)
        {
            for (var i = 0; i < toRemove.Count; i++)
                _modifiedSsao.Remove(toRemove[i]);
        }
    }

    private void RestoreUrpProperties()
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

    private void RestoreUrpAsset()
    {
        RestoreUrpProperties();
        RestoreSsaoFeatures(keepIds: null);
    }

    private readonly record struct TrackedSsaoFeature(
        ISsaoFeatureSurface Feature,
        bool OriginalActive
    );

    private readonly record struct QualitySnapshot(
        int AntiAliasing,
        ShadowQuality Shadows,
        int ShadowCascades,
        float ShadowDistance,
        int GlobalTextureMipmapLimit,
        int AsyncUploadBufferSize
    );

    private readonly record struct UrpSnapshot(
        int? MsaaSampleCount,
        int? ShadowCascadeCount,
        float? ShadowDistance,
        int? MainLightShadowmapResolution,
        bool? SupportsSoftShadows
    );
}
