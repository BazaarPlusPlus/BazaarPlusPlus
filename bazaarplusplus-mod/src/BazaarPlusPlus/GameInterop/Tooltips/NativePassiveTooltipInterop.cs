#nullable enable
#pragma warning disable CS0436

using System.Reflection;
using System.Text;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Cards;
using TheBazaar.Tooltips;
using TheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.GameInterop.Tooltips;

internal static class NativePassiveTooltipInterop
{
    internal static TooltipSegment CreateSegment(
        string text,
        ECardAttributeType? attribute = null,
        float? value = null,
        int attributeCharacterIndex = -1,
        List<TooltipNestedSegment>? nestedSegments = null,
        bool shouldDim = false,
        bool worksFromStash = false
    ) =>
        new TooltipSegment(
            text,
            attribute,
            value,
            attributeCharacterIndex,
            nestedSegments,
            shouldDim,
            worksFromStash
        );

    internal static TooltipSegment WithText(TooltipSegment original, string text) =>
        WithTextAndFlags(original, text, original.ShouldDim, original.WorksFromStash);

    internal static TooltipSegment WithTextAndFlags(
        TooltipSegment original,
        string text,
        bool shouldDim,
        bool worksFromStash
    ) =>
        new TooltipSegment(
            text,
            original.Attribute,
            original.Value,
            original.AttributeCharacterIndex,
            original.NestedSegements,
            shouldDim,
            worksFromStash
        );

    internal static string ExtractPassiveText(IReadOnlyList<TooltipSegment>? segments)
    {
        if (segments == null || segments.Count == 0)
            return string.Empty;

        StringBuilder? builder = null;
        for (var i = 0; i < segments.Count; i++)
        {
            var segmentText = segments[i].Text;
            if (string.IsNullOrWhiteSpace(segmentText))
                continue;

            builder ??= new StringBuilder();
            if (builder.Length > 0)
                builder.Append('\n');
            builder.Append(segmentText);
        }

        return builder?.ToString() ?? string.Empty;
    }

    internal static bool HasPassiveText(IReadOnlyList<TooltipSegment>? segments)
    {
        if (segments == null)
            return false;

        for (var i = 0; i < segments.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(segments[i].Text))
                return true;
        }

        return false;
    }

    internal static bool TryAppendPackageMerchantSummary(
        List<TooltipSegment>? segments,
        string summary
    )
    {
        if (segments == null)
            return false;
        for (var i = segments.Count - 1; i >= 0; i--)
        {
            var last = segments[i];
            if (string.IsNullOrWhiteSpace(last.Text))
                continue;
            var builder = new StringBuilder(last.Text);
            PackageMerchantSummaryText.AppendToPassiveBlock(builder, summary);
            segments[i] = WithText(last, builder.ToString());
            return true;
        }
        return false;
    }

    internal static void ResetClonedEffectController(
        CardEffectTooltipController controller,
        CardEffectTooltipController? source = null
    )
    {
        if (controller == null)
            return;

        try
        {
            // Cloning a slot currently displaying a stash icon causes Awake() on the clone to
            // capture the shifted text margins; copy the source slot's baseline first.
            if (source != null && EffectControllerHooks.OriginalTextMargins != null)
            {
                var baselineMargins = EffectControllerHooks.OriginalTextMargins.GetValue(source);
                EffectControllerHooks.OriginalTextMargins.SetValue(controller, baselineMargins);
            }
            EffectControllerHooks.SetStashIconVisible?.Invoke(controller, [false]);
            EffectControllerHooks.Dim?.Invoke(controller, [false]);
            EffectControllerHooks.SetVisible?.Invoke(controller, [true]);
        }
        catch
        {
            // Cloned controllers in stripped or partial prefabs may omit optional visibility wiring.
        }
    }

    private static class EffectControllerHooks
    {
        internal static readonly FieldInfo? OriginalTextMargins =
            typeof(CardEffectTooltipController).GetField(
                "_originalTextMargins",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            );

        internal static readonly MethodInfo? SetStashIconVisible =
            typeof(CardEffectTooltipController).GetMethod(
                "SetStashIconVisible",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                [typeof(bool)],
                modifiers: null
            );

        internal static readonly MethodInfo? Dim = typeof(CardEffectTooltipController).GetMethod(
            "Dim",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            [typeof(bool)],
            modifiers: null
        );

        internal static readonly MethodInfo? SetVisible =
            typeof(CardEffectTooltipController).GetMethod(
                "SetVisible",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                [typeof(bool)],
                modifiers: null
            );
    }
}
