#nullable enable

using System.Reflection;
using System.Runtime.Loader;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.GameInterop.Tooltips;
using BazaarPlusPlus.Patches.CollectionPanel;
using BazaarPlusPlus.Patches.Tooltips;
using HarmonyLib;
using TheBazaar.Tooltips;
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

        Assert.NotNull(parameterlessGetPassive);
        Assert.Equal(typeof(List<TooltipSegment>), parameterlessGetPassive.ReturnType);
    }

    [Fact]
    public void ExtractPassiveText_and_HasPassiveText_support_TooltipSegment_lists()
    {
        Assert.Equal(string.Empty, NativePassiveTooltipInterop.ExtractPassiveText(null));
        Assert.False(NativePassiveTooltipInterop.HasPassiveText(null));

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
        var original = NativePassiveTooltipInterop.CreateSegment(
            "Original text",
            attribute: ECardAttributeType.DamageAmount,
            value: 15f,
            attributeCharacterIndex: 4,
            shouldDim: true,
            worksFromStash: true
        );
        var updated = NativePassiveTooltipInterop.WithText(original, "Updated text");
        Assert.Equal("Updated text", updated.Text);
        Assert.Equal(ECardAttributeType.DamageAmount, updated.Attribute);
        Assert.Equal(15f, updated.Value);
        Assert.Equal(4, updated.AttributeCharacterIndex);
        Assert.True(updated.ShouldDim);
        Assert.True(updated.WorksFromStash);
    }

    [Fact]
    public void PackageMerchantSummary_appends_to_segment_lists_preserving_flags()
    {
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

        Assert.Equal("Intro line", segments[0].Text);
        var updated = segments[1];
        Assert.Contains("Get an item from Pol", updated.Text);
        Assert.Contains("Pol: Sells Large items", updated.Text);
        Assert.True(updated.ShouldDim);
        Assert.True(updated.WorksFromStash);
    }

    [Fact]
    public void CollectionTierTooltipPreview_merges_passive_segments_and_preserves_stash_and_dim_flags()
    {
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

        CollectionTierTooltipPreview.MergeCapturedSegments(tiers, variants, originalSegments);
        Assert.Equal(2, originalSegments.Count);
        Assert.Contains("1", originalSegments[0].Text);
        Assert.Contains("2", originalSegments[0].Text);
        Assert.True(originalSegments[0].ShouldDim);
        Assert.True(originalSegments[0].WorksFromStash);
        Assert.Equal("Extra silver passive", originalSegments[1].Text);
        Assert.False(originalSegments[1].ShouldDim);
        Assert.True(originalSegments[1].WorksFromStash);
    }

    [Fact]
    public void CollectionTierTooltipPreview_uses_contributor_flags_when_original_segment_is_blank_and_keeps_nested_list()
    {
        var originalNestedList = new List<TooltipNestedSegment>();
        var originalSegments = new List<TooltipSegment>
        {
            NativePassiveTooltipInterop.CreateSegment(" ", nestedSegments: originalNestedList),
        };

        var tiers = new[] { ETier.Bronze, ETier.Silver };
        var variants = new IReadOnlyList<CollectionTierTooltipPreview.SegmentSnapshot>[]
        {
            [new CollectionTierTooltipPreview.SegmentSnapshot(" ", false, false)],
            [new CollectionTierTooltipPreview.SegmentSnapshot("Ability", true, true)],
        };

        CollectionTierTooltipPreview.MergeCapturedSegments(tiers, variants, originalSegments);
        var merged = Assert.Single(originalSegments);
        Assert.Equal("Ability", merged.Text);
        Assert.Same(originalNestedList, merged.NestedSegements);
        Assert.True(merged.ShouldDim);
        Assert.True(merged.WorksFromStash);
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

    private static List<TooltipSegment> CreateSegmentList(
        params (string Text, bool ShouldDim, bool WorksFromStash)[] items
    ) =>
        items
            .Select(item =>
                NativePassiveTooltipInterop.CreateSegment(
                    item.Text,
                    shouldDim: item.ShouldDim,
                    worksFromStash: item.WorksFromStash
                )
            )
            .ToList();
}
