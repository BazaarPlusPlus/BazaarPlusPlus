using BazaarPlusPlus.Core.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Ui;

internal sealed class TouchSettingsTargets
{
    private const string HitAreaObjectName = "BPP_HitArea";
    private OptionsGeometry? _nativeOptions;

    public static T? FirstActive<T>(params T?[] candidates)
        where T : Component
    {
        foreach (var candidate in candidates)
        {
            if (candidate != null && candidate.gameObject.activeInHierarchy)
                return candidate;
        }
        foreach (var candidate in candidates)
        {
            if (candidate != null)
                return candidate;
        }
        return null;
    }

    // Give each control half the gap on each side. Keep the native spacing when it is sufficient.
    public static bool FitSpacing(
        VerticalLayoutGroup? group,
        IEnumerable<RectTransform> rows,
        float scale,
        ref float? original
    )
    {
        if (group == null)
            return false;
        original ??= group.spacing;
        var shortest = float.MaxValue;
        foreach (var row in rows)
            if (row.gameObject.activeSelf)
                shortest = Math.Min(shortest, row.rect.height);
        var missing = TouchMetrics.MissingTargetPixels(
            (shortest + original.Value) * scale,
            TouchScreen.EffectiveDpi()
        );
        var spacing = original.Value + missing / scale;
        if (Math.Abs(spacing - group.spacing) <= 0.5f)
            return false;
        group.spacing = spacing;
        return true;
    }

    public static RectTransform EnsureHitArea(Selectable control, RectTransform rowRoot, float gap)
    {
        var existing = control.transform.Find(HitAreaObjectName)?.GetComponent<RectTransform>();
        RectTransform hit;
        if (existing != null)
            hit = existing;
        else
        {
            var area = new GameObject(HitAreaObjectName);
            hit = area.AddComponent<RectTransform>();
            hit.SetParent(control.transform, false);
            hit.SetAsFirstSibling();
            UiKit.HitArea(hit);
        }
        hit.anchorMin = new Vector2(0.5f, 0.5f);
        hit.anchorMax = new Vector2(0.5f, 0.5f);
        hit.pivot = new Vector2(0.5f, 0.5f);
        var rowRect = rowRoot.rect;
        var lossy = control.transform.lossyScale;
        var rowLossy = rowRoot.lossyScale;
        hit.sizeDelta = new Vector2(
            rowRect.width * SafeRatio(rowLossy.x, lossy.x),
            (rowRect.height + gap) * SafeRatio(rowLossy.y, lossy.y)
        );
        hit.position = rowRoot.TransformPoint(rowRect.center);
        return hit;
    }

    private static float SafeRatio(float numerator, float denominator) =>
        Math.Abs(denominator) < 1e-6f ? 1f : numerator / denominator;

    // TMP_Dropdown copies its template item for each option. Grow the content with the item to
    // preserve padding.
    public float FitOptions(TMP_Dropdown choice, float scale)
    {
        var template = choice?.template;
        var item = template
            ?.GetComponentInChildren<Toggle>(true)
            ?.transform.GetComponent<RectTransform>();
        var content = item?.parent?.GetComponent<RectTransform>();
        var viewport = template?.GetComponent<ScrollRect>()?.viewport;
        if (choice == null || template == null || item == null || content == null)
            return 0f;
        var native = _nativeOptions ??= new OptionsGeometry(
            template.sizeDelta,
            content.sizeDelta,
            content.anchoredPosition,
            item.sizeDelta,
            item.anchoredPosition
        );
        template.sizeDelta = native.TemplateSize;
        content.sizeDelta = native.ContentSize;
        content.anchoredPosition = native.ContentPosition;
        item.sizeDelta = native.ItemSize;
        item.anchoredPosition = native.ItemPosition;
        var height = item.rect.height;
        var missing =
            TouchMetrics.MissingTargetPixels(height * scale, TouchScreen.EffectiveDpi()) / scale;
        if (missing > 0.5f)
        {
            content.sizeDelta = new Vector2(content.sizeDelta.x, content.sizeDelta.y + missing);
            content.anchoredPosition = new Vector2(
                content.anchoredPosition.x,
                content.anchoredPosition.y - missing * (1f - content.pivot.y)
            );
            item.sizeDelta = new Vector2(item.sizeDelta.x, item.sizeDelta.y + missing);
            item.anchoredPosition = new Vector2(
                item.anchoredPosition.x,
                item.anchoredPosition.y + missing * (item.pivot.y - item.anchorMin.y)
            );
            height += missing;
        }
        // The list shrinks itself to its items when it opens, but never grows past the template.
        var padding = content.rect.height - height;
        var frame = template.rect.height - (viewport?.rect.height ?? template.rect.height);
        var needed = Math.Max(1, choice.options.Count) * height + padding + frame;
        if (needed > template.rect.height + 0.5f)
            template.sizeDelta = new Vector2(
                template.sizeDelta.x,
                template.sizeDelta.y + needed - template.rect.height
            );
        return height * scale;
    }

    private sealed record OptionsGeometry(
        Vector2 TemplateSize,
        Vector2 ContentSize,
        Vector2 ContentPosition,
        Vector2 ItemSize,
        Vector2 ItemPosition
    );
}
