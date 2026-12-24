#nullable enable
using HarmonyLib;
using TheBazaar.UI;
using CollectionScreen = TheBazaar.UI.CollectionsScreenController;
using SaleItems = System.Collections.Generic.IReadOnlyList<BazaarSaleItem>;

namespace BazaarPlusPlus.Patches;

[HarmonyPatch(typeof(CollectionScreen), nameof(CollectionScreen.SetupShelfData))]
internal static class CollectionOwnershipShelvesPatch
{
    [HarmonyPrefix]
    private static void Prefix(
        CollectionScreen __instance,
        ref SaleItems __0,
        out SaleItems? __state
    )
    {
        __state = BppPatchHost.Features.CollectionOwnership.Filter(__instance, ref __0);
    }

    [HarmonyPostfix]
    private static void Postfix(CollectionScreen __instance, SaleItems? __state)
    {
        if (__state != null)
            BppPatchHost.Features.CollectionOwnership.CheckShelves(__instance, __state);
    }
}

[HarmonyPatch(typeof(CollectionUIController), nameof(CollectionUIController.UpdateHeroFilter))]
internal static class CollectionOwnershipRefreshPatch
{
    [HarmonyPostfix]
    private static void Postfix(CollectionUIController __instance)
    {
        BppPatchHost.Features.CollectionOwnership.Refresh(__instance);
    }
}

[HarmonyPatch(typeof(CollectionUIController), nameof(CollectionUIController.OnLocaleChanged))]
internal static class CollectionOwnershipLocalizePatch
{
    [HarmonyPostfix]
    private static void Postfix() => BppPatchHost.Features.CollectionOwnership.Localize();
}

[HarmonyPatch(typeof(CollectionUIController), nameof(CollectionUIController.OnDestroy))]
internal static class CollectionOwnershipDestroyPatch
{
    [HarmonyPrefix]
    private static void Prefix(CollectionUIController __instance)
    {
        if (BppPatchHost.TryGetFeatures(out var features))
            features!.CollectionOwnership.Reset(__instance);
    }
}

[HarmonyPatch(
    typeof(CollectionUIController),
    nameof(CollectionUIController.ConfigureCollectionNavigation)
)]
internal static class CollectionOwnershipNavigationPatch
{
    [HarmonyPostfix]
    private static void Postfix(CollectionUIController __instance) =>
        BppPatchHost.Features.CollectionOwnership.ConfigureNavigation(__instance);
}
