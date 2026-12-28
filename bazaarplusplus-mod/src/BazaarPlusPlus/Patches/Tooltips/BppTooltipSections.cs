#nullable enable
#pragma warning disable CS0436
using BazaarPlusPlus.Game.Tooltips;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.GameInterop.Tooltips;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar.UI.Tooltips;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Patches.Tooltips;

internal static class BppTooltipSections
{
    // Clearly below the native body size so appended blocks read as secondary info.
    private const float DefaultFontScale = 0.75f;

    internal sealed class Section
    {
        public GameObject Block = null!;
        public CardEffectTooltipController Text = null!;
        public GameObject? Divider;
        public UnityEngine.UI.Image? DividerImage;
        public UnityEngine.UI.LayoutGroup? SourceLayout;
        public int SourceBottomPadding;
        public UnityEngine.UI.LayoutGroup? QuestGroupLayout;
        public int QuestGroupBottomPadding;
    }

    internal sealed class Style
    {
        public float? SectionTopPaddingScale { get; init; }
        public float? SectionBottomPaddingScale { get; init; }
        public float? NativeSectionBottomPaddingScale { get; init; }
        public float? SourceBottomPaddingScale { get; init; }
        public float? QuestGroupBottomPaddingScale { get; init; }
        public float? ParagraphSpacing { get; init; }
        public float FontScale { get; init; } = DefaultFontScale;
        public bool ShowNativeDivider { get; init; }
        public float DividerHorizontalInset { get; init; }
    }

    private static readonly Dictionary<(CardTooltipController, string), Section> Sections = new();

    public static bool TryShow(
        CardTooltipController controller,
        string key,
        GameObject? anchor,
        string content,
        Style? style = null
    )
    {
        if (anchor == null)
            return false;

        var section = Ensure(controller, key, anchor, style);
        if (section == null)
            return false;

        ApplyHostPadding(section, style);
        if (
            NativeGameTypography.EnsureNativeTextCoverage(
                section.Text.textObject,
                content,
                blockIfPending: true
            )
            is not (NativeGameTypography.Outcome.Applied or NativeGameTypography.Outcome.NotNeeded)
        )
        {
            Hide(controller, key);
            return false;
        }
        section.Text.SetText(content);
        section.Text.gameObject.SetActive(true);
        var siblingIndex = anchor.transform.GetSiblingIndex() + 1;
        if (section.Divider != null)
        {
            // The inset helper may replace the cloned image with a visible child.
            // Refresh that image on every reuse, after native tier styling.
            if (section.DividerImage != null && controller.dividerImage != null)
                section.DividerImage.sprite = controller.dividerImage.sprite;
            section.Divider.transform.SetSiblingIndex(siblingIndex);
            section.Divider.SetActive(true);
            siblingIndex++;
        }
        section.Block.transform.SetSiblingIndex(siblingIndex);
        section.Block.SetActive(true);
        return true;
    }

    public static void Hide(CardTooltipController controller, string key)
    {
        if (!Sections.TryGetValue((controller, key), out var section))
            return;
        if (section.Block == null)
        {
            if (section.Divider != null)
                Object.Destroy(section.Divider);
            Sections.Remove((controller, key));
            return;
        }
        if (section.Divider != null)
            section.Divider.SetActive(false);
        RestoreHostPadding(section);
        section.Block.SetActive(false);
    }

    internal static void HideAll(string key)
    {
        List<CardTooltipController>? owners = null;
        foreach (var entry in Sections)
        {
            if (!string.Equals(entry.Key.Item2, key, System.StringComparison.Ordinal))
                continue;

            owners ??= new List<CardTooltipController>();
            owners.Add(entry.Key.Item1);
        }

        if (owners == null)
            return;
        foreach (var owner in owners)
            Hide(owner, key);
    }

    public static void ReleaseAll(CardTooltipController controller)
    {
        List<(CardTooltipController, string)>? owned = null;
        foreach (var entry in Sections)
        {
            if (!ReferenceEquals(entry.Key.Item1, controller))
                continue;
            owned ??= new List<(CardTooltipController, string)>();
            owned.Add(entry.Key);
            RestoreHostPadding(entry.Value);
            if (entry.Value.Divider != null)
                Object.Destroy(entry.Value.Divider);
            if (entry.Value.Block != null)
                Object.Destroy(entry.Value.Block);
        }

        if (owned == null)
            return;
        foreach (var key in owned)
            Sections.Remove(key);
    }

    private static Section? Ensure(
        CardTooltipController controller,
        string key,
        GameObject anchor,
        Style? style
    )
    {
        if (Sections.TryGetValue((controller, key), out var existing))
        {
            if (existing.Block != null && existing.Text != null)
                return existing;
            Sections.Remove((controller, key));
        }

        var passiveBlock = controller.passiveEffectParent;
        if (passiveBlock == null)
        {
            ReportHostDegraded(key, TooltipLogReasonCode.PassiveEffectParentUnavailable);
            return null;
        }

        var blockClone = Object.Instantiate(passiveBlock, anchor.transform.parent);
        blockClone.name = $"BppTooltipSection_{key}";
        var sourceLayout =
            style?.SourceBottomPaddingScale == null
                ? null
                : anchor.GetComponent<UnityEngine.UI.LayoutGroup>();
        var sourceBottomPadding = sourceLayout?.padding.bottom ?? 0;
        // Cache both padding baselines so trimming a quest-only section can be undone on pool reuse.
        var questGroupLayout =
            style?.QuestGroupBottomPaddingScale == null
                ? null
                : controller.QuestGroupParent?.GetComponent<UnityEngine.UI.LayoutGroup>();
        var questGroupBottomPadding = questGroupLayout?.padding.bottom ?? 0;

        GameObject? dividerClone = null;
        UnityEngine.UI.Image? dividerImage = null;
        if (style?.ShowNativeDivider == true && controller.dividerParent != null)
        {
            dividerClone = Object.Instantiate(controller.dividerParent, anchor.transform.parent);
            dividerClone.name = $"BppTooltipSectionDivider_{key}";
            foreach (var group in dividerClone.GetComponentsInChildren<CanvasGroup>(true))
                group.alpha = 1f;
            var dividerRect = dividerClone.GetComponent<RectTransform>();
            var dividerImages = dividerClone.GetComponentsInChildren<UnityEngine.UI.Image>(true);
            var sourceImages =
                controller.dividerParent.GetComponentsInChildren<UnityEngine.UI.Image>(true);
            for (var i = 0; i < sourceImages.Length; i++)
                if (sourceImages[i] == controller.dividerImage)
                    dividerImage = dividerImages[i];
            foreach (var image in dividerImages)
            {
                image.enabled = true;
                var color = image.color;
                color.a = 1f;
                image.color = color;
                image.canvasRenderer.SetAlpha(1f);
                if (dividerRect != null && style.DividerHorizontalInset > 0f)
                {
                    var visibleImage = InsetDividerImage(
                        image,
                        dividerRect,
                        style.DividerHorizontalInset
                    );
                    if (image == dividerImage)
                        dividerImage = visibleImage;
                }
            }
            var dividerLayout =
                dividerClone.GetComponent<UnityEngine.UI.LayoutElement>()
                ?? dividerClone.AddComponent<UnityEngine.UI.LayoutElement>();
            dividerLayout.ignoreLayout = false;
            if (dividerRect != null && dividerLayout.preferredHeight < 0f)
                dividerLayout.preferredHeight = dividerRect.rect.height;
        }

        var sourceTextController = passiveBlock.GetComponentInChildren<CardEffectTooltipController>(
            includeInactive: true
        );
        var textController = blockClone.GetComponentInChildren<CardEffectTooltipController>(
            includeInactive: true
        );
        if (textController == null)
        {
            ReportHostDegraded(key, TooltipLogReasonCode.TextControllerUnavailable);
            if (dividerClone != null)
                Object.Destroy(dividerClone);
            Object.Destroy(blockClone);
            return null;
        }

        // The source block's visibility state (animated alpha) is cloned as-is; force
        // the clone fully opaque so SetActive toggling is the only visibility gate.
        foreach (var group in blockClone.GetComponentsInChildren<CanvasGroup>(true))
            group.alpha = 1f;

        // The cloned quest container or extra passive slots on staging can stay active and add dead height.
        var textTransform = textController.transform;
        foreach (Transform child in blockClone.transform)
            if (child != textTransform && !textTransform.IsChildOf(child))
                child.gameObject.SetActive(false);
        foreach (var other in blockClone.GetComponentsInChildren<CardEffectTooltipController>(true))
            if (other != textController)
                other.gameObject.SetActive(false);
        NativePassiveTooltipInterop.ResetClonedEffectController(
            textController,
            sourceTextController
        );

        // The seam to the block above already carries the native box's bottom
        // padding and the layout spacing; the clone's own top padding doubles it up.
        if (blockClone.GetComponent<UnityEngine.UI.LayoutGroup>() is { } layoutGroup)
        {
            var sourceTopPadding = layoutGroup.padding.top;
            var nativeBottomPadding = layoutGroup.padding.bottom;
            if (style?.SectionTopPaddingScale is { } topScale)
                layoutGroup.padding.top = Mathf.RoundToInt(sourceTopPadding * topScale);
            else
                layoutGroup.padding.top = 0;
            if (style?.NativeSectionBottomPaddingScale is { } nativeBottomScale)
                layoutGroup.padding.bottom = Mathf.RoundToInt(
                    nativeBottomPadding * nativeBottomScale
                );
            else if (style?.SectionBottomPaddingScale is { } bottomScale)
                layoutGroup.padding.bottom = Mathf.RoundToInt(sourceTopPadding * bottomScale);
        }

        // Cloning a hidden native block can inherit ignoreLayout, which prevents the tooltip's
        // fitter from growing around this section.
        var rootLayoutElement =
            blockClone.GetComponent<UnityEngine.UI.LayoutElement>()
            ?? blockClone.AddComponent<UnityEngine.UI.LayoutElement>();
        rootLayoutElement.ignoreLayout = false;

        var label = textController.textObject;
        if (label != null)
        {
            if (style?.ParagraphSpacing is { } paragraphSpacing)
                label.paragraphSpacing = paragraphSpacing;
            if (label.enableAutoSizing)
            {
                label.fontSizeMax *= style?.FontScale ?? DefaultFontScale;
                label.fontSizeMin = Mathf.Min(label.fontSizeMin, label.fontSizeMax);
            }
            else
            {
                label.fontSize *= style?.FontScale ?? DefaultFontScale;
            }
        }

        var section = new Section
        {
            Block = blockClone,
            Text = textController,
            Divider = dividerClone,
            DividerImage = dividerImage,
            SourceLayout = sourceLayout,
            SourceBottomPadding = sourceBottomPadding,
            QuestGroupLayout = questGroupLayout,
            QuestGroupBottomPadding = questGroupBottomPadding,
        };
        Sections[(controller, key)] = section;
        return section;
    }

    private static void ReportHostDegraded(string key, TooltipLogReasonCode reasonCode) =>
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.Tooltips,
                "tooltips.section_host.degraded",
                storm: ["section_id", "reason_code"]
            ),
            ("section_id", ResolveSectionId(key)),
            ("reason_code", reasonCode)
        );

    private static TooltipSectionId ResolveSectionId(string key) =>
        key switch
        {
            "enchant-preview-with-native" => TooltipSectionId.EnchantPreview,
            "enchant-preview-after-quest" => TooltipSectionId.EnchantPreview,
            "enchant-preview-without-native" => TooltipSectionId.EnchantPreview,
            "quest-reward-preview" => TooltipSectionId.QuestRewardPreview,
            "aggregate-missing-types" => TooltipSectionId.AggregateMissingTypes,
            "encounter" => TooltipSectionId.EncounterPreview,
            "level-rewards" => TooltipSectionId.HeroLevelRewards,
            "run-skill-impact" => TooltipSectionId.RunSkillImpact,
            MonsterItemLookupPatch.SectionKey => TooltipSectionId.MonsterItemLookup,
            _ => TooltipSectionId.Unknown,
        };

    private static void ApplyHostPadding(Section section, Style? style)
    {
        if (section.SourceLayout != null && style?.SourceBottomPaddingScale is { } sourceScale)
            section.SourceLayout.padding.bottom = Mathf.RoundToInt(
                section.SourceBottomPadding * sourceScale
            );
        if (
            section.QuestGroupLayout != null
            && style?.QuestGroupBottomPaddingScale is { } questScale
        )
            section.QuestGroupLayout.padding.bottom = Mathf.RoundToInt(
                section.QuestGroupBottomPadding * questScale
            );
    }

    private static void RestoreHostPadding(Section section)
    {
        if (section.SourceLayout != null)
            section.SourceLayout.padding.bottom = section.SourceBottomPadding;
        if (section.QuestGroupLayout != null)
            section.QuestGroupLayout.padding.bottom = section.QuestGroupBottomPadding;
    }

    private static UnityEngine.UI.Image InsetDividerImage(
        UnityEngine.UI.Image image,
        RectTransform dividerRect,
        float inset
    )
    {
        var imageRect = image.rectTransform;
        if (imageRect == dividerRect)
        {
            var insetObject = new GameObject(
                "BppInsetDividerImage",
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(UnityEngine.UI.Image)
            );
            var insetRect = (RectTransform)insetObject.transform;
            insetRect.SetParent(dividerRect, worldPositionStays: false);
            insetRect.anchorMin = Vector2.zero;
            insetRect.anchorMax = Vector2.one;
            insetRect.offsetMin = new Vector2(inset, 0f);
            insetRect.offsetMax = new Vector2(-inset, 0f);

            var insetImage = insetObject.GetComponent<UnityEngine.UI.Image>();
            insetImage.sprite = image.sprite;
            insetImage.material = image.material;
            insetImage.color = image.color;
            insetImage.type = image.type;
            insetImage.preserveAspect = image.preserveAspect;
            insetImage.fillCenter = image.fillCenter;
            insetImage.raycastTarget = false;
            image.enabled = false;
            return insetImage;
        }

        imageRect.offsetMin = new Vector2(imageRect.offsetMin.x + inset, imageRect.offsetMin.y);
        imageRect.offsetMax = new Vector2(imageRect.offsetMax.x - inset, imageRect.offsetMax.y);
        return image;
    }
}
