#nullable enable
#pragma warning disable CS0436

using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Cards;
using TheBazaar.Tooltips;
using TheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.GameInterop.Tooltips;

internal static class NativePassiveTooltipInterop
{
    private delegate TooltipSegment SegmentCreator(
        string text,
        ECardAttributeType? attribute,
        float? value,
        int attributeCharacterIndex,
        List<TooltipNestedSegment>? nestedSegments,
        bool shouldDim,
        bool worksFromStash
    );

    private static readonly SegmentCreator CreateSegmentDelegate = BuildSegmentCreator();
    private static readonly Func<TooltipSegment, bool> ReadShouldDim = BuildBoolFieldReader(
        "ShouldDim"
    );
    private static readonly Func<TooltipSegment, bool> ReadWorksFromStash = BuildBoolFieldReader(
        "WorksFromStash"
    );

    internal static TooltipSegment CreateSegment(
        string text,
        ECardAttributeType? attribute = null,
        float? value = null,
        int attributeCharacterIndex = -1,
        List<TooltipNestedSegment>? nestedSegments = null,
        bool shouldDim = false,
        bool worksFromStash = false
    ) =>
        CreateSegmentDelegate(
            text,
            attribute,
            value,
            attributeCharacterIndex,
            nestedSegments,
            shouldDim,
            worksFromStash
        );

    internal static TooltipSegment WithText(TooltipSegment original, string text) =>
        WithTextAndFlags(original, text, ReadShouldDim(original), ReadWorksFromStash(original));

    internal static TooltipSegment WithTextAndFlags(
        TooltipSegment original,
        string text,
        bool shouldDim,
        bool worksFromStash
    ) =>
        CreateSegmentDelegate(
            text,
            original.Attribute,
            original.Value,
            original.AttributeCharacterIndex,
            original.NestedSegements,
            shouldDim,
            worksFromStash
        );

    internal static bool GetShouldDim(TooltipSegment segment) => ReadShouldDim(segment);

    internal static bool GetWorksFromStash(TooltipSegment segment) => ReadWorksFromStash(segment);

    internal static string ExtractPassiveText(object? passiveArg)
    {
        if (passiveArg is string text)
            return text;

        if (passiveArg is not IReadOnlyList<TooltipSegment> segments || segments.Count == 0)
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

    internal static bool HasPassiveText(object? passiveArg)
    {
        if (passiveArg is string text)
            return !string.IsNullOrEmpty(text);

        if (passiveArg is not IReadOnlyList<TooltipSegment> segments)
            return false;

        for (var i = 0; i < segments.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(segments[i].Text))
                return true;
        }

        return false;
    }

    internal static bool TryAppendPackageMerchantSummary(object? passiveResult, string summary)
    {
        if (passiveResult is ValueTuple<StringBuilder, TooltipSegment?> legacyResult)
        {
            if (legacyResult.Item1 == null || legacyResult.Item1.Length == 0)
                return false;

            PackageMerchantSummaryText.AppendToPassiveBlock(legacyResult.Item1, summary);
            return true;
        }

        if (passiveResult is List<TooltipSegment> segments)
        {
            var lastIndex = -1;
            for (var i = segments.Count - 1; i >= 0; i--)
            {
                if (!string.IsNullOrWhiteSpace(segments[i].Text))
                {
                    lastIndex = i;
                    break;
                }
            }

            if (lastIndex < 0)
                return false;

            var last = segments[lastIndex];
            var builder = new StringBuilder(last.Text);
            PackageMerchantSummaryText.AppendToPassiveBlock(builder, summary);
            segments[lastIndex] = WithText(last, builder.ToString());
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

    private static SegmentCreator BuildSegmentCreator()
    {
        var sevenParamCtor = typeof(TooltipSegment).GetConstructor([
            typeof(string),
            typeof(ECardAttributeType?),
            typeof(float?),
            typeof(int),
            typeof(List<TooltipNestedSegment>),
            typeof(bool),
            typeof(bool),
        ]);
        var fiveParamCtor = typeof(TooltipSegment).GetConstructor([
            typeof(string),
            typeof(ECardAttributeType?),
            typeof(float?),
            typeof(int),
            typeof(List<TooltipNestedSegment>),
        ]);

        var textParam = Expression.Parameter(typeof(string), "text");
        var attrParam = Expression.Parameter(typeof(ECardAttributeType?), "attribute");
        var valueParam = Expression.Parameter(typeof(float?), "value");
        var indexParam = Expression.Parameter(typeof(int), "attributeCharacterIndex");
        var nestedParam = Expression.Parameter(
            typeof(List<TooltipNestedSegment>),
            "nestedSegments"
        );
        var shouldDimParam = Expression.Parameter(typeof(bool), "shouldDim");
        var worksFromStashParam = Expression.Parameter(typeof(bool), "worksFromStash");

        if (sevenParamCtor != null)
        {
            var body = Expression.New(
                sevenParamCtor,
                textParam,
                attrParam,
                valueParam,
                indexParam,
                nestedParam,
                shouldDimParam,
                worksFromStashParam
            );
            return Expression
                .Lambda<SegmentCreator>(
                    body,
                    textParam,
                    attrParam,
                    valueParam,
                    indexParam,
                    nestedParam,
                    shouldDimParam,
                    worksFromStashParam
                )
                .Compile();
        }

        if (fiveParamCtor != null)
        {
            var body = Expression.New(
                fiveParamCtor,
                textParam,
                attrParam,
                valueParam,
                indexParam,
                nestedParam
            );
            return Expression
                .Lambda<SegmentCreator>(
                    body,
                    textParam,
                    attrParam,
                    valueParam,
                    indexParam,
                    nestedParam,
                    shouldDimParam,
                    worksFromStashParam
                )
                .Compile();
        }

        throw new MissingMethodException(typeof(TooltipSegment).FullName, ".ctor");
    }

    private static Func<TooltipSegment, bool> BuildBoolFieldReader(string fieldName)
    {
        var field = typeof(TooltipSegment).GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (field == null || field.FieldType != typeof(bool))
            return static _ => false;

        var segmentParam = Expression.Parameter(typeof(TooltipSegment), "segment");
        return Expression
            .Lambda<Func<TooltipSegment, bool>>(Expression.Field(segmentParam, field), segmentParam)
            .Compile();
    }
}
