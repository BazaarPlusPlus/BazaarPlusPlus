using BazaarPlusPlus.Core.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.Ui;

internal readonly record struct TouchScreenSnapshot(string Key, TouchMetrics Metrics);

internal static class TouchScreen
{
    private static int _keyWidth;
    private static int _keyHeight;
    private static float _keyDpi;
    private static float _keySafeX;
    private static float _keySafeY;
    private static float _keySafeWidth;
    private static float _keySafeHeight;
    private static string? _key;
    private static TouchMetrics _metrics;
    private static bool _hasMetrics;

    public static float EffectiveDpi() =>
        EffectiveDpi(Screen.dpi, MobilePlatform.BackbufferScaleRatio);

    internal static float EffectiveDpi(float rawDpi, float backbufferScaleRatio)
    {
        var ratio =
            backbufferScaleRatio > 0f
            && backbufferScaleRatio <= 1f
            && !float.IsNaN(backbufferScaleRatio)
            && !float.IsInfinity(backbufferScaleRatio)
                ? backbufferScaleRatio
                : 1f;
        return TouchMetrics.EffectiveDpi(rawDpi) * ratio;
    }

    // Checked every frame, so read Screen.* once and reuse both key and metrics when unchanged.
    public static TouchScreenSnapshot ReadSnapshot()
    {
        var width = Screen.width;
        var height = Screen.height;
        var dpi = EffectiveDpi();
        var safe = Screen.safeArea;
        if (
            _key != null
            && _hasMetrics
            && width == _keyWidth
            && height == _keyHeight
            && dpi == _keyDpi
            && safe.x == _keySafeX
            && safe.y == _keySafeY
            && safe.width == _keySafeWidth
            && safe.height == _keySafeHeight
        )
            return new TouchScreenSnapshot(_key, _metrics);
        _keyWidth = width;
        _keyHeight = height;
        _keyDpi = dpi;
        _keySafeX = safe.x;
        _keySafeY = safe.y;
        _keySafeWidth = safe.width;
        _keySafeHeight = safe.height;
        _key = $"{width}x{height}@{dpi:0.#}|{safe.x:0},{safe.y:0},{safe.width:0},{safe.height:0}";
        _metrics = TouchMetrics.From(
            Math.Max(1, width),
            Math.Max(1, height),
            dpi,
            UiKit.ReferenceResolution.y,
            safe.x,
            safe.y,
            safe.width,
            safe.height
        );
        _hasMetrics = true;
        return new TouchScreenSnapshot(_key, _metrics);
    }

    public static string Key() => ReadSnapshot().Key;

    public static TouchMetrics Read() => ReadSnapshot().Metrics;

    // The rect uses top-down coordinates from the parent's top-left corner.
    public static RectTransform Place(RectTransform rect, TouchRect area)
    {
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(area.Left, -area.Top);
        rect.sizeDelta = new Vector2(area.Width, area.Height);
        return rect;
    }

    public static RectTransform Child(string name, Transform parent, TouchRect area) =>
        Place(
            UiKit.Rect(name, parent, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero),
            area
        );
}
