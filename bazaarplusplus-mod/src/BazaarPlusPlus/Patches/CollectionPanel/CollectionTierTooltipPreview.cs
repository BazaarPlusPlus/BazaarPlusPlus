#nullable enable
using System.Text;
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Interfaces;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Game.CollectionPanel.Tooltips;
using BazaarPlusPlus.GameInterop.Cards;
using BazaarPlusPlus.GameInterop.Tooltips;
using HarmonyLib;
using TheBazaar;
using TheBazaar.Tooltips;
using TheBazaar.Utilities;

namespace BazaarPlusPlus.Patches.CollectionPanel;

internal static class CollectionTierTooltipPreview
{
    [ThreadStatic]
    private static bool _isRenderingVariant;

    // Active, passive and cooldown postfixes can share variants because rendering only
    // fills their compiled-tooltip memo and native lock variants use separate card copies.
    public static bool IsRenderingVariant => _isRenderingVariant;

    public static void MergeActive(
        CardTooltipData tooltipData,
        List<TooltipSegment>? originalSegments
    ) =>
        MergeSegments(
            tooltipData,
            originalSegments,
            static data => data.GetActiveAbilityTooltipBlock()
        );

    public static void MergePassiveSegments(
        CardTooltipData tooltipData,
        List<TooltipSegment>? originalSegments
    )
    {
        if (RenderPassiveSegments is not { } renderPassiveSegments)
            return;

        MergeSegments(tooltipData, originalSegments, renderPassiveSegments);
    }

    public static void MergePassiveLegacy(
        CardTooltipData tooltipData,
        ValueTuple<StringBuilder, TooltipSegment?> original
    )
    {
        if (
            RenderPassiveLegacy is not { } renderPassive
            || original.Item1 == null
            || !TryGetPreviewTiers(tooltipData, out var slot)
            || slot.Tiers.Length < 2
        )
            return;

        var tiers = slot.Tiers;

        var variants = new List<IReadOnlyList<string>>(tiers.Length);
        foreach (var tier in tiers)
        {
            if (tier == tooltipData.CardInstance.Tier)
            {
                variants.Add(SplitLines(original.Item1));
                continue;
            }

            var tierData = slot.VariantFor(tooltipData, tier);
            var tierResult = RenderVariant(() => renderPassive(tierData, tierData.CardInstance));
            try
            {
                variants.Add(SplitLines(tierResult.Item1));
            }
            finally
            {
                tierResult.Item1.ReturnStringBuilder();
            }
        }

        original.Item1.Clear();
        var maximumCount = variants.Max(lines => lines.Count);
        for (var lineIndex = 0; lineIndex < maximumCount; lineIndex++)
        {
            var merged = MergeLine(tiers, variants, lineIndex);
            if (!string.IsNullOrWhiteSpace(merged))
                original.Item1.AppendLine(merged);
        }
    }

    internal readonly record struct SegmentSnapshot(
        string Text,
        bool ShouldDim,
        bool WorksFromStash
    );

    private static void MergeSegments(
        CardTooltipData tooltipData,
        List<TooltipSegment>? originalSegments,
        Func<CardTooltipData, List<TooltipSegment>> renderTierSegments
    )
    {
        if (
            originalSegments == null
            || !TryGetPreviewTiers(tooltipData, out var slot)
            || slot.Tiers.Length < 2
        )
            return;

        var tiers = slot.Tiers;

        var variants = new List<IReadOnlyList<SegmentSnapshot>>(tiers.Length);
        foreach (var tier in tiers)
        {
            if (tier == tooltipData.CardInstance.Tier)
            {
                variants.Add(CaptureSnapshots(originalSegments));
                continue;
            }

            var tierData = slot.VariantFor(tooltipData, tier);
            var tierSegments = RenderVariant(() => renderTierSegments(tierData));
            try
            {
                variants.Add(CaptureSnapshots(tierSegments));
            }
            finally
            {
                tierSegments.ReturnTooltipSegments();
            }
        }

        MergeCapturedSegments(tiers, variants, originalSegments);
    }

    private static SegmentSnapshot[] CaptureSnapshots(IReadOnlyList<TooltipSegment> segments)
    {
        var snapshots = new SegmentSnapshot[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            snapshots[i] = new SegmentSnapshot(
                segment.Text,
                NativePassiveTooltipInterop.GetShouldDim(segment),
                NativePassiveTooltipInterop.GetWorksFromStash(segment)
            );
        }

        return snapshots;
    }

    internal static void MergeCapturedSegments(
        IReadOnlyList<ETier> tiers,
        IReadOnlyList<IReadOnlyList<SegmentSnapshot>> variants,
        List<TooltipSegment> originalSegments
    )
    {
        if (variants.Count == 0 || tiers.Count == 0)
            return;

        var originalCount = originalSegments.Count;
        var maximumCount = variants.Max(lines => lines.Count);
        for (var lineIndex = 0; lineIndex < maximumCount; lineIndex++)
        {
            var lineVariants = new List<CollectionTierTooltipText>(tiers.Count);
            var fallbackShouldDim = false;
            var fallbackWorksFromStash = false;
            var hasFallbackMetadata = false;

            for (var tierIndex = 0; tierIndex < tiers.Count; tierIndex++)
            {
                var lines = variants[tierIndex];
                if (lineIndex >= lines.Count || string.IsNullOrWhiteSpace(lines[lineIndex].Text))
                    continue;

                var snapshot = lines[lineIndex];
                lineVariants.Add(
                    new CollectionTierTooltipText(TierFacet(tiers[tierIndex]), snapshot.Text)
                );
                if (!hasFallbackMetadata)
                {
                    fallbackShouldDim = snapshot.ShouldDim;
                    fallbackWorksFromStash = snapshot.WorksFromStash;
                    hasFallbackMetadata = true;
                }
            }

            var merged = CollectionTierTooltipTextMerger.Merge(lineVariants);
            if (string.IsNullOrWhiteSpace(merged))
                continue;

            if (lineIndex < originalCount)
            {
                var originalSegment = originalSegments[lineIndex];
                originalSegments[lineIndex] = string.IsNullOrWhiteSpace(originalSegment.Text)
                    ? NativePassiveTooltipInterop.WithTextAndFlags(
                        originalSegment,
                        merged,
                        fallbackShouldDim,
                        fallbackWorksFromStash
                    )
                    : NativePassiveTooltipInterop.WithText(originalSegment, merged);
            }
            else
            {
                originalSegments.Add(
                    NativePassiveTooltipInterop.CreateSegment(
                        merged,
                        shouldDim: fallbackShouldDim,
                        worksFromStash: fallbackWorksFromStash
                    )
                );
            }
        }
    }

    public static string? MergedCrit(CardTooltipData data)
    {
        if (IsRenderingVariant || !TryGetPreviewTiers(data, out var slot) || slot.Tiers.Length < 2)
            return null;

        var variants = new List<CollectionTierTooltipText>();
        string? original = null;
        foreach (var tier in slot.Tiers)
        {
            var current = tier == data.CardInstance.Tier;
            var preview = current ? data : slot.VariantFor(data, tier);
            var text = RenderVariant(() => preview.RenderCritChanceTooltip()?.Text);
            if (current)
                original = text;
            if (!string.IsNullOrWhiteSpace(text))
                variants.Add(new CollectionTierTooltipText(TierFacet(tier), text));
        }
        var merged = CollectionTierTooltipTextMerger.Merge(variants);
        if (merged.Length == 0)
            return null;
        if (variants.Count < slot.Tiers.Length)
            return CollectionTierTooltipTextMerger.WithTierMarkers(variants, merged);
        return merged != original ? merged : null;
    }

    public static string RenderReward(CardTooltipData data, Func<CardTooltipData, string> render)
    {
        if (IsRenderingVariant || !TryGetPreviewTiers(data, out var slot) || slot.Tiers.Length < 2)
            return render(data);

        // Native tooltip tokens look up quest reward attributes using the instance tier.
        var variants = new List<CollectionTierTooltipText>(slot.Tiers.Length);
        foreach (var tier in slot.Tiers)
        {
            var preview = tier == data.CardInstance.Tier ? data : slot.VariantFor(data, tier);
            variants.Add(
                new CollectionTierTooltipText(TierFacet(tier), RenderVariant(() => render(preview)))
            );
        }
        return CollectionTierTooltipTextMerger.MergeLines(variants);
    }

    public static bool TryGetTierAttributeValues(
        CardTooltipData tooltipData,
        ECardAttributeType attributeType,
        string numberFormat,
        out IReadOnlyList<CollectionTierTooltipText> values
    )
    {
        values = Array.Empty<CollectionTierTooltipText>();
        if (!TryGetPreviewTiers(tooltipData, out var slot) || slot.Tiers.Length < 2)
            return false;

        var tiers = slot.Tiers;

        var result = new List<CollectionTierTooltipText>(tiers.Length);
        foreach (var tier in tiers)
        {
            var tierData =
                tier == tooltipData.CardInstance.Tier
                    ? tooltipData
                    : slot.VariantFor(tooltipData, tier);
            var value = tierData.GetCurrentAttributeValue(attributeType);
            if (
                !value.HasValue
                || value.Value < 0f
                || (value.Value == 0f && attributeType != ECardAttributeType.SellPrice)
            )
                return false;
            result.Add(
                new CollectionTierTooltipText(
                    TierFacet(tier),
                    value.Value.ToString(
                        numberFormat,
                        System.Globalization.CultureInfo.InvariantCulture
                    )
                )
            );
        }

        values = result;
        return result.Select(value => value.Text).Distinct(StringComparer.Ordinal).Skip(1).Any();
    }

    private static string MergeLine(
        IReadOnlyList<ETier> tiers,
        IReadOnlyList<IReadOnlyList<string>> variants,
        int lineIndex
    )
    {
        var lineVariants = new List<CollectionTierTooltipText>(tiers.Count);
        for (var tierIndex = 0; tierIndex < tiers.Count; tierIndex++)
        {
            var lines = variants[tierIndex];
            if (lineIndex < lines.Count && !string.IsNullOrWhiteSpace(lines[lineIndex]))
                lineVariants.Add(
                    new CollectionTierTooltipText(TierFacet(tiers[tierIndex]), lines[lineIndex])
                );
        }

        return CollectionTierTooltipTextMerger.Merge(lineVariants);
    }

    private static CardTier TierFacet(ETier tier) =>
        DesktopCardFacets.Tier.TryToFacet(tier, out var facet) ? facet : CardTier.Bronze;

    private static CardTooltipData CreateTierTooltipData(CardTooltipData source, ETier tier)
    {
        var previewCard = source.CardInstance.CreateCopy();
        previewCard.Tier = tier;
        previewCard.Template ??= source.CardTemplate;
        previewCard.Attributes = TheBazaar.CardExtensions.BuildAttributeDictionaryForTier(
            source.CardInstance,
            source.CardTemplate,
            tier
        );
        return new CardTooltipData(previewCard, source.CardTemplate);
    }

    private static bool TryGetPreviewTiers(CardTooltipData tooltipData, out VariantSlot slot)
    {
        slot = null!;
        if (
            tooltipData == null
            || !CollectionTierTooltipRegistry.Contains(tooltipData.CardInstance)
            || tooltipData!.CardTemplate is not IHasTierData tierData
        )
            return false;

        var card = tooltipData.CardInstance;
        if (
            CollectionTierTooltipRegistry.PreviewSlotFor(card) is not VariantSlot cached
            || !cached.Matches(tooltipData)
        )
        {
            var tiers = tierData
                .Tiers.Keys.Where(tier => tier >= tooltipData.CardTemplate.StartingTier)
                .OrderBy(tier => tier)
                .ToArray();
            cached = new VariantSlot(tooltipData, tiers);
            CollectionTierTooltipRegistry.SetPreviewSlot(card, cached);
        }

        slot = cached;
        return slot.Tiers.Length > 0;
    }

    // Online exposes GetPassiveTooltipBlock(Card) -> (StringBuilder, TooltipSegment?);
    // Staging exposes GetPassiveTooltipBlock() -> List<TooltipSegment>.
    private static readonly Func<
        CardTooltipData,
        Card,
        ValueTuple<StringBuilder, TooltipSegment?>
    >? RenderPassiveLegacy = BindRenderPassiveLegacy();

    private static readonly Func<CardTooltipData, List<TooltipSegment>>? RenderPassiveSegments =
        BindRenderPassiveSegments();

    internal static bool HasLegacyPassiveRenderer => RenderPassiveLegacy != null;

    internal static bool HasSegmentPassiveRenderer => RenderPassiveSegments != null;

    private static Func<
        CardTooltipData,
        Card,
        ValueTuple<StringBuilder, TooltipSegment?>
    >? BindRenderPassiveLegacy()
    {
        var method = AccessTools.DeclaredMethod(
            typeof(CardTooltipData),
            nameof(CardTooltipData.GetPassiveTooltipBlock),
            [typeof(Card)]
        );
        return method?.ReturnType == typeof(ValueTuple<StringBuilder, TooltipSegment?>)
            ? AccessTools.MethodDelegate<
                Func<CardTooltipData, Card, ValueTuple<StringBuilder, TooltipSegment?>>
            >(method)
            : null;
    }

    private static Func<CardTooltipData, List<TooltipSegment>>? BindRenderPassiveSegments()
    {
        var method = AccessTools.DeclaredMethod(
            typeof(CardTooltipData),
            nameof(CardTooltipData.GetPassiveTooltipBlock),
            Type.EmptyTypes
        );
        return method?.ReturnType == typeof(List<TooltipSegment>)
            ? AccessTools.MethodDelegate<Func<CardTooltipData, List<TooltipSegment>>>(method)
            : null;
    }

    private static T RenderVariant<T>(Func<T> render)
    {
        var previous = _isRenderingVariant;
        _isRenderingVariant = true;
        try
        {
            return render();
        }
        finally
        {
            _isRenderingVariant = previous;
        }
    }

    private sealed class VariantSlot(CardTooltipData source, ETier[] tiers)
    {
        private readonly Card _card = source.CardInstance;
        private readonly ITCard _template = source.CardTemplate;
        private readonly ETier _tier = source.CardInstance.Tier;
        private readonly Dictionary<ETier, CardTooltipData> _variants = new();

        public ETier[] Tiers { get; } = tiers;

        public bool Matches(CardTooltipData data) =>
            ReferenceEquals(_card, data.CardInstance)
            && ReferenceEquals(_template, data.CardTemplate)
            && _tier == data.CardInstance.Tier;

        public CardTooltipData VariantFor(CardTooltipData source, ETier tier)
        {
            if (!_variants.TryGetValue(tier, out var variant))
            {
                variant = CreateTierTooltipData(source, tier);
                _variants[tier] = variant;
            }
            return variant;
        }
    }

    private static IReadOnlyList<string> SplitLines(StringBuilder builder) =>
        builder
            .ToString()
            .Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToArray();
}
