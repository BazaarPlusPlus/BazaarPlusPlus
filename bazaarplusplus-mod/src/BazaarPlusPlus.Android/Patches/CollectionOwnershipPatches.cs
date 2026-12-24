#nullable enable
using HarmonyLib;
using Il2CppTheBazaar.UI;
using SaleItems = Il2CppSystem.Collections.Generic.IReadOnlyList<Il2Cpp.BazaarSaleItem>;

namespace BazaarPlusPlus.Android.Patches;

internal static class CollectionOwnershipHooks
{
    internal static Game.Collections.CollectionOwnershipFilter? Filter =>
        AndroidPatchHost.Mode == AndroidPatchMode.Enabled
            ? AndroidPatchHost.Features?.CollectionOwnership
            : null;

    internal static void Run(
        string probe,
        Action<Game.Collections.CollectionOwnershipFilter> action
    )
    {
        if (Filter is not { } filter)
            return;
        try
        {
            action(filter);
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError(probe, ex);
        }
    }
}

[HarmonyPatch(
    typeof(CollectionsScreenController),
    nameof(CollectionsScreenController.SetupShelfData)
)]
internal static class CollectionOwnershipShelvesPatch
{
    [HarmonyPrefix]
    private static void Prefix(
        CollectionsScreenController __instance,
        ref SaleItems __0,
        out SaleItems? __state
    )
    {
        __state = null;
        try
        {
            __state = CollectionOwnershipHooks.Filter?.Filter(__instance, ref __0);
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("collection_ownership_filter", ex);
        }
    }

    [HarmonyPostfix]
    private static void Postfix(CollectionsScreenController __instance, SaleItems? __state)
    {
        if (__state != null)
            CollectionOwnershipHooks.Run(
                "collection_ownership_shelves",
                filter => filter.CheckShelves(__instance, __state)
            );
    }
}

[HarmonyPatch(typeof(CollectionUIController), nameof(CollectionUIController.UpdateHeroFilter))]
internal static class CollectionOwnershipRefreshPatch
{
    [HarmonyPostfix]
    private static void Postfix(CollectionUIController __instance)
    {
        try
        {
            CollectionOwnershipHooks.Filter?.Refresh(__instance);
        }
        catch (Exception ex)
        {
            CollectionOwnershipHooks.Filter?.Reset();
            AndroidPatchHost.ReportProbeError("collection_ownership_refresh", ex);
        }
    }
}

[HarmonyPatch(typeof(CollectionUIController), nameof(CollectionUIController.OnLocaleChanged))]
internal static class CollectionOwnershipLocalizePatch
{
    [HarmonyPostfix]
    private static void Postfix() =>
        CollectionOwnershipHooks.Run(
            "collection_ownership_locale",
            static filter => filter.Localize()
        );
}

[HarmonyPatch(typeof(CollectionUIController), nameof(CollectionUIController.OnDestroy))]
internal static class CollectionOwnershipDestroyPatch
{
    [HarmonyPrefix]
    private static void Prefix(CollectionUIController __instance) =>
        CollectionOwnershipHooks.Run(
            "collection_ownership_destroy",
            filter => filter.Reset(__instance)
        );
}

[HarmonyPatch(
    typeof(CollectionUIController),
    nameof(CollectionUIController.ConfigureCollectionNavigation)
)]
internal static class CollectionOwnershipNavigationPatch
{
    [HarmonyPostfix]
    private static void Postfix(CollectionUIController __instance) =>
        CollectionOwnershipHooks.Run(
            "collection_ownership_navigation",
            filter => filter.ConfigureNavigation(__instance)
        );
}
