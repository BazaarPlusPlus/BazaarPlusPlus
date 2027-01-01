#nullable enable
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.Cards;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using TheBazaar.Tooltips;
using TheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Patches.Tooltips;

[HarmonyPatch(typeof(CardTooltipTypeHandler), "RenderCardUI")]
internal static class AtlasStampTooltipPatch
{
    [HarmonyPostfix]
    private static void Postfix(CardTooltipController controller, CardTooltipData tooltipData)
    {
        if (BppPatchHost.Services.Config.EnableAtlasStampsConfig?.Value != true)
            return;
        try
        {
            var header = controller.headerText;
            if (header == null)
                return;
            var card = tooltipData.CardTemplate;
            var badge = header.GetComponent<AtlasStampBadge>();
            if (
                card == null
                || !DesktopCardFacets.Type.TryToFacet(card.Type, out var type)
                || AtlasStampCategories.For(type) == null
            )
            {
                badge?.Hide();
                return;
            }
            (badge ?? header.gameObject.AddComponent<AtlasStampBadge>()).Show(header, card.Id);
        }
        catch (Exception error)
        {
            BppLog.DebugEvent(
                new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.atlas_stamps.tooltip_failed"),
                error,
                () => [("stage", "render")]
            );
        }
    }
}

[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.ResetValues))]
internal static class AtlasStampResetPatch
{
    [HarmonyPrefix]
    private static void Prefix(CardTooltipController __instance) =>
        __instance.headerText?.GetComponent<AtlasStampBadge>()?.Hide();
}

// The title is pooled. Follow the actual last visible glyph after TMP has wrapped or scaled it.
internal sealed class AtlasStampBadge : MonoBehaviour
{
    private TMP_Text _title = null!;
    private Image? _image;
    private Image _earned = null!;
    private Guid _card;
    private float _reserved;

    internal void Show(TMP_Text title, Guid id)
    {
        _title = title;
        _card = id;
        enabled = true;
        Refresh();
    }

    internal void Hide()
    {
        enabled = false;
        if (_image != null)
            _image.gameObject.SetActive(false);
        if (_reserved > 0 && _title != null)
        {
            var margin = _title.margin;
            margin.z -= _reserved;
            _title.margin = margin;
        }
        _reserved = 0;
    }

    private void LateUpdate() => Refresh();

    private void Refresh()
    {
        var icon = AtlasStampTracker.Icon(_card, out var earned);
        if (icon == null)
        {
            if (_reserved > 0)
                Hide();
            return;
        }
        if (_image == null)
        {
            var child = new GameObject(
                "BppAtlasStamp",
                typeof(RectTransform),
                typeof(LayoutElement),
                typeof(Image)
            );
            child.GetComponent<LayoutElement>().ignoreLayout = true;
            child.transform.SetParent(_title.transform, false);
            _image = child.GetComponent<Image>();
            _image.raycastTarget = false;
            _image.preserveAspect = true;

            // AtlasStampTrayView keeps the empty stamp underneath a full-size earned image.
            _earned = new GameObject(
                "Stamp_Achieved",
                typeof(RectTransform),
                typeof(Image)
            ).GetComponent<Image>();
            _earned.raycastTarget = false;
            _earned.preserveAspect = true;
            var overlay = _earned.rectTransform;
            overlay.SetParent(child.transform, false);
            overlay.anchorMin = Vector2.zero;
            overlay.anchorMax = Vector2.one;
            overlay.offsetMin = overlay.offsetMax = Vector2.zero;
        }
        if (_reserved == 0)
        {
            _reserved = _title.fontSize * 1.2f;
            var margin = _title.margin;
            margin.z += _reserved;
            _title.margin = margin;
        }
        if (_image.sprite != icon)
            _image.sprite = icon;
        if (_earned.sprite != earned)
            _earned.sprite = earned;
        _earned.enabled = earned != null;
        Position(_title.textInfo);
    }

    private void Position(TMP_TextInfo info)
    {
        if (!enabled || _image == null || _reserved <= 0)
            return;
        for (int i = info.characterCount - 1; i >= 0; i--)
        {
            var glyph = info.characterInfo[i];
            if (!glyph.isVisible)
                continue;
            var size = Mathf.Min(_reserved / 1.2f, glyph.pointSize);
            var rect = _image.rectTransform;
            var pivot = _title.rectTransform.pivot;
            if (rect.anchorMin != pivot || rect.anchorMax != pivot)
                rect.anchorMin = rect.anchorMax = pivot;
            var dimensions = new Vector2(size, size);
            if (rect.sizeDelta != dimensions)
                rect.sizeDelta = dimensions;
            // TMP ascenders include font-wide leading. Exclude SDF padding from the line bounds.
            float top = float.NegativeInfinity;
            float bottom = float.PositiveInfinity;
            for (int j = i; j >= 0 && info.characterInfo[j].lineNumber == glyph.lineNumber; j--)
            {
                var c = info.characterInfo[j];
                if (!c.isVisible)
                    continue;
                var center = (c.topRight.y + c.bottomLeft.y) * .5f;
                var half = c.textElement?.glyph is { } shape
                    ? shape.metrics.height * c.scale * .5f
                    : (c.topRight.y - c.bottomLeft.y) * .5f;
                top = Mathf.Max(top, center + half);
                bottom = Mathf.Min(bottom, center - half);
            }
            var position = new Vector2(glyph.topRight.x + size * .67f, (top + bottom) * .5f);
            if (rect.anchoredPosition != position)
                rect.anchoredPosition = position;
            if (!_image.gameObject.activeSelf)
                _image.gameObject.SetActive(true);
            return;
        }
        _image.gameObject.SetActive(false);
    }
}
