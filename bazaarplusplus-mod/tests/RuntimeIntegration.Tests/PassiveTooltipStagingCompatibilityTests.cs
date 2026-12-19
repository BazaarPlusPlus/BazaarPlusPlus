#nullable enable

using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.GameInterop.Tooltips;
using BazaarPlusPlus.Patches.CollectionPanel;
using BazaarPlusPlus.Patches.Tooltips;
using HarmonyLib;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class PassiveTooltipStagingCompatibilityTests
{
    static PassiveTooltipStagingCompatibilityTests()
    {
        var managed = typeof(PassiveTooltipStagingCompatibilityTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Theory]
    [InlineData(typeof(CollectionTierAmmoTooltipPatch), "AmmoRenderer", "RenderFromTooltip")]
    [InlineData(typeof(CollectionTierCritTooltipPatch), "CritRenderer", "RenderFromTooltip")]
    [InlineData(typeof(CollectionTierSellPriceTooltipPatch), "SellPriceRenderer", "Render")]
    public void Collection_stat_patches_bind_to_the_loaded_renderers(
        Type patch,
        string renderer,
        string method
    )
    {
        var type = Assembly
            .Load("TheBazaarRuntime")
            .GetType("TheBazaar.UI.Tooltips." + renderer, throwOnError: true)!;
        VerifyPostfixContract(patch, type.GetMethod(method)!);
    }

    [Fact]
    public void Passive_tooltip_patches_bind_cleanly_to_loaded_runtime_methods()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var controllerType = runtime.GetType(
            "TheBazaar.UI.Tooltips.CardTooltipController",
            throwOnError: true
        )!;
        var tooltipDataType = runtime.GetType(
            "TheBazaar.Tooltips.CardTooltipData",
            throwOnError: true
        )!;

        var renderPassive = controllerType.GetMethod(
            "RenderPassiveEffectTextBlock",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        var getPassive = tooltipDataType.GetMethod(
            "GetPassiveTooltipBlock",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        Assert.NotNull(renderPassive);
        Assert.NotNull(getPassive);

        VerifyPostfixContract(typeof(EncounterEventTooltipPatch), renderPassive!);
        VerifyPostfixContract(typeof(BppTooltipSectionRenderPatch), renderPassive!);
        VerifyPostfixContract(typeof(RunSkillImpactTooltipPatch), renderPassive!);
        VerifyPostfixContract(typeof(AggregateItemMissingTypesTooltipPatch), renderPassive!);
        VerifyPostfixContract(typeof(PackageMerchantSummaryTooltipPatch), getPassive!);
        VerifyPostfixContract(typeof(CollectionTierPassiveTooltipPatch), getPassive!);
    }

    [Fact]
    public void CollectionTierTooltipPreview_binds_matching_passive_renderer_for_loaded_channel()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var tooltipDataType = runtime.GetType(
            "TheBazaar.Tooltips.CardTooltipData",
            throwOnError: true
        )!;
        var parameterlessGetPassive = tooltipDataType.GetMethod(
            "GetPassiveTooltipBlock",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            Type.EmptyTypes,
            modifiers: null
        );

        if (parameterlessGetPassive != null)
        {
            Assert.True(CollectionTierTooltipPreview.HasSegmentPassiveRenderer);
            Assert.False(CollectionTierTooltipPreview.HasLegacyPassiveRenderer);
        }
        else
        {
            Assert.True(CollectionTierTooltipPreview.HasLegacyPassiveRenderer);
            Assert.False(CollectionTierTooltipPreview.HasSegmentPassiveRenderer);
        }
    }

    [Fact]
    public void ExtractPassiveText_and_HasPassiveText_support_string_and_TooltipSegment_lists()
    {
        Assert.Equal(string.Empty, NativePassiveTooltipInterop.ExtractPassiveText(null));
        Assert.False(NativePassiveTooltipInterop.HasPassiveText(null));

        Assert.Equal(
            "Legacy passive",
            NativePassiveTooltipInterop.ExtractPassiveText("Legacy passive")
        );
        Assert.True(NativePassiveTooltipInterop.HasPassiveText("Legacy passive"));
        Assert.False(NativePassiveTooltipInterop.HasPassiveText(string.Empty));

        var segments = CreateSegmentList(
            ("   ", false, false),
            ("First passive", true, false),
            ("Works from stash", false, true)
        );
        Assert.Equal(
            "First passive\nWorks from stash",
            NativePassiveTooltipInterop.ExtractPassiveText(segments)
        );
        Assert.True(NativePassiveTooltipInterop.HasPassiveText(segments));

        var emptySegments = CreateSegmentList(("  ", false, false));
        Assert.Equal(string.Empty, NativePassiveTooltipInterop.ExtractPassiveText(emptySegments));
        Assert.False(NativePassiveTooltipInterop.HasPassiveText(emptySegments));
    }

    [Fact]
    public void Segment_factory_and_WithText_preserve_metadata_including_staging_flags()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var segmentType = runtime.GetType("TheBazaar.Tooltips.TooltipSegment", throwOnError: true)!;
        var hasStagingFlags = segmentType.GetField("WorksFromStash") != null;

        var original = CreateSegment(
            "Original text",
            attribute: ECardAttributeType.DamageAmount,
            value: 15f,
            attributeCharacterIndex: 4,
            shouldDim: true,
            worksFromStash: true
        );
        var updated = InvokeStatic(
            typeof(NativePassiveTooltipInterop),
            "WithText",
            [original, "Updated text"]
        )!;

        Assert.Equal("Updated text", ReadField(updated, "Text"));
        Assert.Equal(ECardAttributeType.DamageAmount, ReadField(updated, "Attribute"));
        Assert.Equal(15f, ReadField(updated, "Value"));
        Assert.Equal(4, ReadField(updated, "AttributeCharacterIndex"));
        Assert.Equal(
            hasStagingFlags,
            (bool)InvokeStatic(typeof(NativePassiveTooltipInterop), "GetShouldDim", [updated])!
        );
        Assert.Equal(
            hasStagingFlags,
            (bool)InvokeStatic(typeof(NativePassiveTooltipInterop), "GetWorksFromStash", [updated])!
        );
    }

    [Fact]
    public void PackageMerchantSummary_appends_to_both_legacy_tuple_and_segment_lists_preserving_flags()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var segmentType = runtime.GetType("TheBazaar.Tooltips.TooltipSegment", throwOnError: true)!;
        var hasStagingFlags = segmentType.GetField("WorksFromStash") != null;

        // Legacy ValueTuple<StringBuilder, TooltipSegment?> path
        var nullableSegmentType = typeof(Nullable<>).MakeGenericType(segmentType);
        var tupleType = typeof(ValueTuple<,>).MakeGenericType(
            typeof(StringBuilder),
            nullableSegmentType
        );
        var emptyTuple = Activator.CreateInstance(tupleType, new StringBuilder(), null)!;
        Assert.False(
            NativePassiveTooltipInterop.TryAppendPackageMerchantSummary(
                emptyTuple,
                "Pol: Sells Large items"
            )
        );

        var legacyBuilder = new StringBuilder("Get an item from Pol\n");
        var legacyTuple = Activator.CreateInstance(tupleType, legacyBuilder, null)!;
        Assert.True(
            NativePassiveTooltipInterop.TryAppendPackageMerchantSummary(
                legacyTuple,
                "Pol: Sells Large items"
            )
        );
        Assert.Contains("Get an item from Pol", legacyBuilder.ToString());
        Assert.Contains("Pol: Sells Large items", legacyBuilder.ToString());

        // Staging List<TooltipSegment> path
        var emptyList = CreateSegmentList(("   ", false, false));
        Assert.False(
            NativePassiveTooltipInterop.TryAppendPackageMerchantSummary(
                emptyList,
                "Pol: Sells Large items"
            )
        );

        var segments = CreateSegmentList(
            ("Intro line", false, false),
            ("Get an item from Pol", true, true)
        );
        Assert.True(
            NativePassiveTooltipInterop.TryAppendPackageMerchantSummary(
                segments,
                "Pol: Sells Large items"
            )
        );

        var list = (IList)segments;
        Assert.Equal("Intro line", ReadField(list[0]!, "Text"));
        var updatedSegment = list[1]!;
        var updatedText = Assert.IsType<string>(ReadField(updatedSegment, "Text"));
        Assert.Contains("Get an item from Pol", updatedText);
        Assert.Contains("Pol: Sells Large items", updatedText);
        Assert.Equal(
            hasStagingFlags,
            (bool)
                InvokeStatic(typeof(NativePassiveTooltipInterop), "GetShouldDim", [updatedSegment])!
        );
        Assert.Equal(
            hasStagingFlags,
            (bool)
                InvokeStatic(
                    typeof(NativePassiveTooltipInterop),
                    "GetWorksFromStash",
                    [updatedSegment]
                )!
        );
    }

    [Fact]
    public void CollectionTierTooltipPreview_merges_passive_segments_and_preserves_stash_and_dim_flags()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var segmentType = runtime.GetType("TheBazaar.Tooltips.TooltipSegment", throwOnError: true)!;
        var hasStagingFlags = segmentType.GetField("WorksFromStash") != null;

        var originalSegments = CreateSegmentList(("Gain 1 Gold", true, true));
        var tiers = new[] { ETier.Bronze, ETier.Silver };
        var variants = new IReadOnlyList<CollectionTierTooltipPreview.SegmentSnapshot>[]
        {
            [new CollectionTierTooltipPreview.SegmentSnapshot("Gain 1 Gold", true, true)],
            [
                new CollectionTierTooltipPreview.SegmentSnapshot("Gain 2 Gold", false, false),
                new CollectionTierTooltipPreview.SegmentSnapshot(
                    "Extra silver passive",
                    false,
                    true
                ),
            ],
        };

        var mergeMethod = typeof(CollectionTierTooltipPreview).GetMethod(
            "MergeCapturedSegments",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        mergeMethod.Invoke(null, [tiers, variants, originalSegments]);

        var list = (IList)originalSegments;
        Assert.Equal(2, list.Count);
        var firstText = Assert.IsType<string>(ReadField(list[0]!, "Text"));
        Assert.Contains("1", firstText);
        Assert.Contains("2", firstText);
        Assert.Equal(
            hasStagingFlags,
            (bool)InvokeStatic(typeof(NativePassiveTooltipInterop), "GetShouldDim", [list[0]!])!
        );
        Assert.Equal(
            hasStagingFlags,
            (bool)
                InvokeStatic(typeof(NativePassiveTooltipInterop), "GetWorksFromStash", [list[0]!])!
        );

        Assert.Equal("Extra silver passive", ReadField(list[1]!, "Text"));
        Assert.False(
            (bool)InvokeStatic(typeof(NativePassiveTooltipInterop), "GetShouldDim", [list[1]!])!
        );
        Assert.Equal(
            hasStagingFlags,
            (bool)
                InvokeStatic(typeof(NativePassiveTooltipInterop), "GetWorksFromStash", [list[1]!])!
        );
    }

    [Fact]
    public void CollectionTierTooltipPreview_uses_contributor_flags_when_original_segment_is_blank_and_keeps_nested_list()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var segmentType = runtime.GetType("TheBazaar.Tooltips.TooltipSegment", throwOnError: true)!;
        var nestedType = runtime.GetType(
            "TheBazaar.Tooltips.TooltipNestedSegment",
            throwOnError: true
        )!;
        var hasStagingFlags = segmentType.GetField("WorksFromStash") != null;

        var originalNestedList = Activator.CreateInstance(
            typeof(List<>).MakeGenericType(nestedType)
        )!;
        var originalSegment = InvokeStatic(
            typeof(NativePassiveTooltipInterop),
            "CreateSegment",
            [" ", null, null, -1, originalNestedList, false, false]
        )!;
        var originalSegments = (IList)
            Activator.CreateInstance(typeof(List<>).MakeGenericType(segmentType))!;
        originalSegments.Add(originalSegment);

        var tiers = new[] { ETier.Bronze, ETier.Silver };
        var variants = new IReadOnlyList<CollectionTierTooltipPreview.SegmentSnapshot>[]
        {
            [new CollectionTierTooltipPreview.SegmentSnapshot(" ", false, false)],
            [new CollectionTierTooltipPreview.SegmentSnapshot("Ability", true, true)],
        };

        var mergeMethod = typeof(CollectionTierTooltipPreview).GetMethod(
            "MergeCapturedSegments",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        mergeMethod.Invoke(null, [tiers, variants, originalSegments]);

        Assert.Single(originalSegments);
        var merged = originalSegments[0]!;
        Assert.Equal("Ability", ReadField(merged, "Text"));
        Assert.Same(originalNestedList, ReadField(merged, "NestedSegements"));
        Assert.Equal(
            hasStagingFlags,
            (bool)InvokeStatic(typeof(NativePassiveTooltipInterop), "GetShouldDim", [merged])!
        );
        Assert.Equal(
            hasStagingFlags,
            (bool)InvokeStatic(typeof(NativePassiveTooltipInterop), "GetWorksFromStash", [merged])!
        );
    }

    private static void VerifyPostfixContract(Type patchType, MethodInfo target)
    {
        var patchAttr = patchType.GetCustomAttribute<HarmonyPatch>();
        Assert.NotNull(patchAttr);
        Assert.Equal(target.DeclaringType, patchAttr!.info.declaringType);
        Assert.Equal(target.Name, patchAttr.info.methodName);

        var postfix = patchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyPostfix>() != null);

        var targetParams = target.GetParameters();
        var targetParamsByName = targetParams.ToDictionary(p => p.Name!, p => p.ParameterType);

        foreach (var param in postfix.GetParameters())
        {
            if (param.Name == "__instance")
            {
                Assert.Equal(target.DeclaringType, param.ParameterType);
            }
            else if (param.Name == "__result")
            {
                // Avoid ref object covariance with reference-type returns (List<TooltipSegment>).
                Assert.False(param.ParameterType.IsByRef);
                Assert.True(param.ParameterType.IsAssignableFrom(target.ReturnType));
            }
            else if (param.Name!.StartsWith("___", StringComparison.Ordinal))
            {
                var field = AccessTools.Field(target.DeclaringType, param.Name[3..]);
                Assert.NotNull(field);
                Assert.Equal(field.FieldType, param.ParameterType);
            }
            else if (param.Name!.StartsWith("__", StringComparison.Ordinal))
            {
                var index = int.Parse(param.Name[2..]);
                Assert.InRange(index, 0, targetParams.Length - 1);
                Assert.False(param.ParameterType.IsByRef);
                var originalParamType = targetParams[index].ParameterType;
                var elementType = originalParamType.IsByRef
                    ? originalParamType.GetElementType()!
                    : originalParamType;
                Assert.True(param.ParameterType.IsAssignableFrom(elementType));
            }
            else
            {
                Assert.True(targetParamsByName.TryGetValue(param.Name, out var originalType));
                Assert.Equal(originalType, param.ParameterType);
            }
        }
    }

    private static object CreateSegmentList(
        params (string Text, bool ShouldDim, bool WorksFromStash)[] items
    )
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var segmentType = runtime.GetType("TheBazaar.Tooltips.TooltipSegment", throwOnError: true)!;
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(segmentType))!;
        foreach (var item in items)
            list.Add(
                CreateSegment(
                    item.Text,
                    shouldDim: item.ShouldDim,
                    worksFromStash: item.WorksFromStash
                )
            );
        return list;
    }

    private static object CreateSegment(
        string text,
        ECardAttributeType? attribute = null,
        float? value = null,
        int attributeCharacterIndex = -1,
        bool shouldDim = false,
        bool worksFromStash = false
    ) =>
        InvokeStatic(
            typeof(NativePassiveTooltipInterop),
            "CreateSegment",
            [text, attribute, value, attributeCharacterIndex, null, shouldDim, worksFromStash]
        )!;

    private static object? InvokeStatic(Type type, string methodName, object?[] args) =>
        type.GetMethod(
                    methodName,
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
                )!
            .Invoke(null, args);

    private static object? ReadField(object instance, string fieldName) =>
        instance
            .GetType()
            .GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!
            .GetValue(instance);
}
