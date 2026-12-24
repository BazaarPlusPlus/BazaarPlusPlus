using System.Diagnostics.CodeAnalysis;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.BilingualItemNames;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Game;

internal static class AndroidBilingualItemNames
{
    private const string StackName = "BppBilingualItemNameStack";
    private const string LabelName = "BppBilingualItemNameSubtitle";

    private static bool IsAlive([NotNullWhen(true)] UnityEngine.Object? value) =>
        value != null && !value.WasCollected;

    internal static bool TryShow(
        CardTooltipController controller,
        string? secondaryTitle,
        bool chinese
    )
    {
        var header = IsAlive(controller) ? controller.headerText : null;
        if (!IsAlive(header))
            return false;
        var subtitle = BilingualItemNamePresentation.TryBuildSubtitle(header.text, secondaryTitle);
        if (subtitle == null)
            return false;

        var font = AndroidGameFont.Font ?? header.font;
        if (!IsAlive(font))
            return false;
        var stack = EnsureStack(header);
        if (!IsAlive(stack))
            return false;
        var label = FindLabel(stack);
        if (!IsAlive(label))
        {
            var child = new GameObject(LabelName);
            child.AddComponent<RectTransform>().SetParent(stack, false);
            label = child.AddComponent<TextMeshProUGUI>();
            label.raycastTarget = false;
            label.enableAutoSizing = false;
            label.richText = false;
            label.textWrappingMode = TextWrappingModes.Normal;
            label.overflowMode = TextOverflowModes.Overflow;
        }

        label.font = font;
        label.fontSize = Mathf.Max(16f, header.fontSize * 0.52f);
        label.alignment = header.alignment;
        label.color = header.color;
        label.text = subtitle;
        if (chinese)
            AndroidGameFont.WarmChinese();
        AndroidGameFont.Cover(label);
        label.gameObject.SetActive(true);
        LayoutRebuilder.MarkLayoutForRebuild(stack);
        return true;
    }

    internal static void Hide(CardTooltipController controller)
    {
        var header = IsAlive(controller) ? controller.headerText : null;
        if (!IsAlive(header))
            return;
        var parent = header.transform.parent;
        if (!IsAlive(parent) || parent.name != StackName)
            return;
        var stack = parent.TryCast<RectTransform>();
        if (!IsAlive(stack))
            return;
        var label = FindLabel(stack);
        if (!IsAlive(label))
            return;
        label.text = string.Empty;
        label.gameObject.SetActive(false);
        LayoutRebuilder.MarkLayoutForRebuild(stack);
    }

    private static TextMeshProUGUI? FindLabel(RectTransform stack)
    {
        var child = stack.Find(LabelName);
        return IsAlive(child) ? child.GetComponent<TextMeshProUGUI>() : null;
    }

    // Replace only the title's slot. The native header still owns the icon and its visibility,
    // and the tooltip layout can measure both lines before it positions tags and ammo.
    private static RectTransform? EnsureStack(TMP_Text header)
    {
        var rect = header.rectTransform;
        if (!IsAlive(rect))
            return null;
        var parent = rect.parent;
        if (!IsAlive(parent))
            return null;
        if (parent.name == StackName)
            return parent.TryCast<RectTransform>();

        var root = new GameObject(StackName);
        var stack = root.AddComponent<RectTransform>();
        stack.SetParent(parent, false);
        stack.SetSiblingIndex(rect.GetSiblingIndex());
        stack.anchorMin = rect.anchorMin;
        stack.anchorMax = rect.anchorMax;
        stack.pivot = rect.pivot;
        stack.anchoredPosition = rect.anchoredPosition;
        stack.sizeDelta = rect.sizeDelta;

        var source = header.GetComponent<LayoutElement>();
        if (IsAlive(source))
        {
            var slot = root.AddComponent<LayoutElement>();
            slot.ignoreLayout = source.ignoreLayout;
            slot.minWidth = source.minWidth;
            slot.preferredWidth = source.preferredWidth;
            slot.flexibleWidth = source.flexibleWidth;
        }
        var layout = root.AddComponent<VerticalLayoutGroup>();
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        if (!IsAlive(parent.GetComponent<LayoutGroup>()))
            root.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter
                .FitMode
                .PreferredSize;

        rect.SetParent(stack, false);
        return stack;
    }
}
