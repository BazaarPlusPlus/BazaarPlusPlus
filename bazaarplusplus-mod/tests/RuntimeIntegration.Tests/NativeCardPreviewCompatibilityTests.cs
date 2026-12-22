using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class NativeCardPreviewCompatibilityTests
{
    [Fact]
    public void Native_preview_setup_selects_the_instance_overload_in_the_installed_game()
    {
        // Load game metadata before initializing the mod's name-based type lookup.
        Assembly.Load("TheBazaarRuntime");
        var reflection = Assembly
            .Load("BazaarPlusPlus")
            .GetType("BazaarPlusPlus.GameInterop.CardPreview.NativeCardPreviewReflection", true)!;
        var field = reflection.GetField("SetUpMethod", BindingFlags.Static | BindingFlags.Public)!;

        var setup = Assert.IsAssignableFrom<MethodInfo>(field.GetValue(null));

        Assert.Equal(typeof(Task), setup.ReturnType);
        Assert.Equal(
            [
                "BazaarGameShared.Domain.Cards.TCardBase",
                "System.Boolean",
                "BazaarGameShared.Domain.Cards.TCardInstance",
                "System.Threading.CancellationToken",
            ],
            setup.GetParameters().Select(parameter => parameter.ParameterType.FullName)
        );
    }

    [Fact]
    public void Native_preview_reset_for_reuse_clears_stale_client_card_and_enchantment()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var clientAssembly = Assembly.Load("BazaarGameClient");
        var sharedAssembly = Assembly.Load("BazaarGameShared");
        var modAssembly = Assembly.Load("BazaarPlusPlus");

        var previewBaseType = runtime.GetType("TheBazaar.UI.CardPreviewBase", true)!;
        var previewItemType = runtime.GetType("TheBazaar.UI.CardPreviewItem", true)!;
        var itemCardType = clientAssembly.GetType(
            "BazaarGameClient.Domain.Models.Cards.ItemCard",
            true
        )!;
        var enchantmentEnum = sharedAssembly.GetType(
            "BazaarGameShared.Domain.Core.Types.EEnchantmentType",
            true
        )!;
        var setUpType = modAssembly.GetType(
            "BazaarPlusPlus.GameInterop.Cards.NativeCardSetUp",
            true
        )!;
        var resetMethod = setUpType.GetMethod(
            "ResetForReuse",
            BindingFlags.Static | BindingFlags.Public
        )!;

        var clientCardField = previewBaseType.GetField(
            "_clientCard",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        )!;
        var enchantmentField = previewBaseType.GetField(
            "_enchantmentType",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        )!;

        var preview = RuntimeHelpers.GetUninitializedObject(previewItemType);
        clientCardField.SetValue(preview, RuntimeHelpers.GetUninitializedObject(itemCardType));
        enchantmentField.SetValue(preview, Enum.Parse(enchantmentEnum, "Fiery"));

        resetMethod.Invoke(null, [preview]);

        Assert.Null(clientCardField.GetValue(preview));
        Assert.Null(enchantmentField.GetValue(preview));

        // Null preview must also be a safe no-op.
        resetMethod.Invoke(null, [null]);
    }
}
