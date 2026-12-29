#nullable enable
using System.Globalization;
using System.Reflection;
using UnityEngine.Rendering;

namespace BazaarPlusPlus.GameInterop.GraphicsUpscaling;

internal sealed class UrpAssetSurface
{
    private const string UniversalPipelineAssetTypeName =
        "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset";
    private readonly UnityEngine.Object _asset;
    private readonly PropertyInfo _filter;
    private readonly object _fsrFilterValue;
    private readonly Func<float> _getRenderScale;
    private readonly Action<float> _setRenderScale;
    private readonly Func<bool> _getFsrOverrideSharpness;
    private readonly Action<bool> _setFsrOverrideSharpness;
    private readonly Func<float> _getFsrSharpness;
    private readonly Action<float> _setFsrSharpness;

    private UrpAssetSurface(
        UnityEngine.Object asset,
        PropertyInfo renderScale,
        PropertyInfo filter,
        PropertyInfo fsrOverrideSharpness,
        PropertyInfo fsrSharpness
    )
    {
        _asset = asset;
        _filter = filter;
        _fsrFilterValue = Enum.ToObject(filter.PropertyType, (int)UrpUpscalingFilter.Fsr);
        _getRenderScale = Getter<float>(asset, renderScale);
        _setRenderScale = Setter<float>(asset, renderScale);
        _getFsrOverrideSharpness = Getter<bool>(asset, fsrOverrideSharpness);
        _setFsrOverrideSharpness = Setter<bool>(asset, fsrOverrideSharpness);
        _getFsrSharpness = Getter<float>(asset, fsrSharpness);
        _setFsrSharpness = Setter<float>(asset, fsrSharpness);
    }

    internal int InstanceId => _asset.GetInstanceID();
    internal bool IsAlive => _asset != null;

    internal float RenderScale
    {
        get => _getRenderScale();
        set => _setRenderScale(value);
    }

    internal UrpUpscalingFilter Filter
    {
        get =>
            (UrpUpscalingFilter)
                Convert.ToInt32(_filter.GetValue(_asset), CultureInfo.InvariantCulture);
        set => _filter.SetValue(_asset, Enum.ToObject(_filter.PropertyType, (int)value));
    }

    internal bool FsrOverrideSharpness
    {
        get => _getFsrOverrideSharpness();
        set => _setFsrOverrideSharpness(value);
    }

    internal float FsrSharpness
    {
        get => _getFsrSharpness();
        set => _setFsrSharpness(value);
    }

    internal void SetFsrFilter() => _filter.SetValue(_asset, _fsrFilterValue);

    internal static UrpAssetSurface? TryCreate(RenderPipelineAsset? asset)
    {
        if (asset == null || asset.GetType().FullName != UniversalPipelineAssetTypeName)
            return null;

        var type = asset.GetType();
        var renderScale = WritableProperty(type, "renderScale", typeof(float));
        var filter = WritableProperty(type, "upscalingFilter", null);
        var fsrOverrideSharpness = WritableProperty(type, "fsrOverrideSharpness", typeof(bool));
        var fsrSharpness = WritableProperty(type, "fsrSharpness", typeof(float));
        return
            renderScale == null
            || filter is not { PropertyType.IsEnum: true }
            || fsrOverrideSharpness == null
            || fsrSharpness == null
            ? null
            : new UrpAssetSurface(asset, renderScale, filter, fsrOverrideSharpness, fsrSharpness);
    }

    private static PropertyInfo? WritableProperty(Type type, string name, Type? propertyType)
    {
        var property = type.GetProperty(name);
        return
            property is { CanRead: true, CanWrite: true }
            && (propertyType == null || property.PropertyType == propertyType)
            ? property
            : null;
    }

    private static Func<T> Getter<T>(object asset, PropertyInfo property) =>
        (Func<T>)Delegate.CreateDelegate(typeof(Func<T>), asset, property.GetGetMethod(true)!);

    private static Action<T> Setter<T>(object asset, PropertyInfo property) =>
        (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), asset, property.GetSetMethod(true)!);
}

internal sealed class UrpAssetScaleSession(UrpAssetSurface asset) : IDisposable
{
    private readonly float _scale = asset.RenderScale;
    private readonly UrpUpscalingFilter _filter = asset.Filter;
    private bool _filterChanged;

    internal UrpAssetSurface Asset => asset;

    internal void SetFilter(UrpUpscalingFilter? filter)
    {
        if (filter is { } desired)
        {
            if (asset.Filter == desired)
                return;
            asset.Filter = desired;
            _filterChanged = true;
        }
        else if (_filterChanged)
        {
            asset.Filter = _filter;
            _filterChanged = false;
        }
    }

    public void Dispose()
    {
        if (!asset.IsAlive)
            return;
        asset.RenderScale = _scale;
        SetFilter(null);
    }
}
