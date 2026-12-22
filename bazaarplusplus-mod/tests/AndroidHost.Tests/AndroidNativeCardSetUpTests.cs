using System.Reflection;
using Architecture.Tests;
using BazaarPlusPlus.Android.GameInterop;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Xunit;

namespace AndroidHost.Tests;

// Leave writes to device checks because they construct IL2CPP dictionaries.
public sealed class AndroidNativeCardSetUpTests
{
    private const string SetUp = "BazaarPlusPlus.Android.GameInterop.AndroidNativeCardSetUp";
    private const string Backend =
        "BazaarPlusPlus.Android.GameInterop.CardRental.AndroidCardRentalBackend";
    private const string CardPreview = "Il2CppTheBazaar.UI.CardPreviewBase";

    private static readonly Lazy<CompiledAssembly> Host = new(() =>
        CompiledAssembly.Load(
            typeof(AndroidNativeCardSetUpTests)
                .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "BppAndroidHostAssembly")
                .Value!
        )
    );

    [Fact]
    public void A_saved_value_maps_to_the_attribute_of_its_member_name()
    {
        var values = AndroidNativeCardSetUp.Values(
            new Dictionary<string, int> { ["DamageAmount"] = 55, ["Heated"] = 1 }
        );
        Assert.Equal(2, values.Count);
        Assert.Equal(55, values[ECardAttributeType.DamageAmount]);
        Assert.Equal(1, values[ECardAttributeType.Heated]);
    }

    [Fact]
    public void An_unknown_or_differently_cased_name_is_dropped()
    {
        var values = AndroidNativeCardSetUp.Values(
            new Dictionary<string, int> { ["NotAGameAttribute"] = 9, ["damageamount"] = 7 }
        );
        Assert.Empty(values);
    }

    [Fact]
    public void No_saved_values_is_an_empty_set()
    {
        Assert.Empty(AndroidNativeCardSetUp.Values(null));
    }

    [Fact]
    public void Reset_for_reuse_clears_client_card_and_enchantment_before_pooled_setup()
    {
        var resetMethod = Host
            .Value.Types.Single(type => type.FullName == SetUp)
            .Methods.Single(method =>
                method.Name == "ResetForReuse" && method.DeclaringType == SetUp
            );
        Assert.Contains(resetMethod.Instructions, op => op.Targets(CardPreview, "set__clientCard"));
        Assert.Contains(
            resetMethod.Instructions,
            op => op.Targets(CardPreview, "set__enchantmentType")
        );

        var backendType = Host.Value.Types.Single(type => type.FullName == Backend);
        var beginSetUp = backendType
            .Methods.Single(method =>
                method.Name == "BeginSetUp" && method.DeclaringType == Backend
            )
            .Instructions.ToList();
        var resetIndex = beginSetUp.FindIndex(op => op.Targets(SetUp, "ResetForReuse"));
        var setUpIndex = beginSetUp.FindIndex(op => op.Targets(CardPreview, "SetUp"));
        Assert.True(resetIndex >= 0, "BeginSetUp must reset pooled cards before SetUp.");
        Assert.True(
            setUpIndex > resetIndex,
            "BeginSetUp must clear stale _clientCard before invoking CardPreviewBase.SetUp."
        );

        foreach (var cleanup in new[] { "Park", "Detach" })
        {
            var method = backendType.Methods.Single(candidate =>
                candidate.Name == cleanup && candidate.DeclaringType == Backend
            );
            Assert.Contains(method.Instructions, op => op.Targets(SetUp, "ResetForReuse"));
        }
    }
}
