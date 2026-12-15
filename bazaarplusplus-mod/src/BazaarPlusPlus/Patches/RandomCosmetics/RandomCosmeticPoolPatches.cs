#nullable enable
using System.Reflection;
using BazaarGameShared;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.TempoNet.Models;
using BazaarPlusPlus.Game.RandomCosmetics;
using BazaarPlusPlus.GameInterop.RandomCosmetics;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.RandomCosmetics;

// The pool requires all patches so a missing target cannot leave the loadout showing marks
// that the player cannot change.

[HarmonyPatch]
internal static class RandomCosmeticPoolLoadoutPatch
{
    [HarmonyPrepare]
    internal static bool Prepare() => TargetMethod() != null;

    [HarmonyTargetMethod]
    internal static MethodBase? TargetMethod() =>
        NativeRandomCosmeticInterop.ResolveLegacyLoadoutTarget();

    [HarmonyPostfix]
    private static void Postfix(
        CollectionManager __instance,
        EHero hero,
        EquipLoadoutRequest __result
    )
    {
        if (!RandomCosmeticPoolPatchCapabilities.Armed || __result == null)
            return;
        try
        {
            BppPatchHost.Features.RandomCosmeticPool.ApplyTo(__instance, hero, __result);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.ApplyLoadout,
                ex
            );
        }
    }
}

[HarmonyPatch]
internal static class RandomCosmeticPoolSdkLoadoutPatch
{
    [HarmonyPrepare]
    internal static bool Prepare() => TargetMethod() != null;

    [HarmonyTargetMethod]
    internal static MethodBase? TargetMethod() =>
        NativeRandomCosmeticInterop.ResolveSdkRandomiseLoadoutTarget();

    [HarmonyPostfix]
    private static void Postfix(object __instance, object hero, object? __result)
    {
        if (!RandomCosmeticPoolPatchCapabilities.Armed || __result == null)
            return;
        try
        {
            BppPatchHost.Features.RandomCosmeticPool.ApplyToSdk(__instance, hero, __result);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.ApplyLoadout,
                ex
            );
        }
    }
}

[HarmonyPatch(typeof(CosmeticsPanelController), "OnCosmeticPressed")]
internal static class RandomCosmeticPoolCategoryPatch
{
    [HarmonyPrefix]
    private static void Prefix(CosmeticsPanelController __instance, out bool __state)
    {
        __state = false;
        if (!RandomCosmeticPoolPatchCapabilities.Armed)
            return;
        try
        {
            __state = BppPatchHost.Features.RandomCosmeticPool.HoldRandomize(__instance);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.KeepRandomize,
                ex
            );
        }
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(
        CosmeticsPanelController __instance,
        bool __state,
        Exception? __exception
    )
    {
        if (!__state)
            return __exception;
        try
        {
            BppPatchHost.Features.RandomCosmeticPool.ReleaseRandomize(__instance);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.KeepRandomize,
                ex
            );
        }
        return __exception;
    }
}

// The native toggle closes the cosmetic list when Randomize turns on; the list stays open
// and its marks follow the toggle instead.
[HarmonyPatch(typeof(LoadoutPopupController), "OnRandomizeToggled")]
internal static class RandomCosmeticPoolKeepListPatch
{
    [HarmonyPrefix]
    private static bool Prefix() => !RandomCosmeticPoolPatchCapabilities.Armed;
}

[HarmonyPatch(typeof(CosmeticsPanelController), "OnRandomizeToggleChanged")]
internal static class RandomCosmeticPoolTogglePatch
{
    [HarmonyPrefix]
    private static void Prefix(
        CosmeticsPanelController __instance,
        bool value,
        out BazaarInventoryTypes.ECollectionType __state
    )
    {
        __state = BazaarInventoryTypes.ECollectionType.Invalid;
        if (!RandomCosmeticPoolPatchCapabilities.Armed || !value)
            return;
        try
        {
            __state = BppPatchHost.Features.RandomCosmeticPool.HoldSelectedCategory(__instance);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.KeepRandomize,
                ex
            );
        }
    }

    [HarmonyPostfix]
    private static void Postfix(CosmeticsPanelController __instance)
    {
        if (!RandomCosmeticPoolPatchCapabilities.Armed)
            return;
        try
        {
            BppPatchHost.Features.RandomCosmeticPool.RefreshPanel(__instance);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.RefreshList,
                ex
            );
        }
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(
        CosmeticsPanelController __instance,
        BazaarInventoryTypes.ECollectionType __state,
        Exception? __exception
    )
    {
        if (__state == BazaarInventoryTypes.ECollectionType.Invalid)
            return __exception;
        try
        {
            BppPatchHost.Features.RandomCosmeticPool.ReleaseSelectedCategory(__instance, __state);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.KeepRandomize,
                ex
            );
        }
        return __exception;
    }
}

// Randomize dims the category buttons; in Pool Mode they open the pool, so they stay lit.
[HarmonyPatch(typeof(CosmeticsPanelController), "HandleButtonDimming")]
internal static class RandomCosmeticPoolDimmingPatch
{
    [HarmonyPrefix]
    private static void Prefix(ref bool isRandomized)
    {
        if (RandomCosmeticPoolPatchCapabilities.Armed)
            isRandomized = false;
    }
}

[HarmonyPatch(typeof(CosmeticsListManager), "EquipItem")]
internal static class RandomCosmeticPoolClickPatch
{
    [HarmonyPrefix]
    private static bool Prefix(CosmeticsListManager __instance, EquipableItem item)
    {
        if (!RandomCosmeticPoolPatchCapabilities.Armed)
            return true;
        try
        {
            return !BppPatchHost.Features.RandomCosmeticPool.EditPool(__instance, item);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.EditPool,
                ex
            );
            return true;
        }
    }
}

[HarmonyPatch(typeof(CosmeticsListManager), "FetchCosmetics")]
internal static class RandomCosmeticPoolListPatch
{
    [HarmonyPostfix]
    private static void Postfix(CosmeticsListManager __instance)
    {
        if (!RandomCosmeticPoolPatchCapabilities.Armed)
            return;
        try
        {
            BppPatchHost.Features.RandomCosmeticPool.RefreshList(__instance);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.RefreshList,
                ex
            );
        }
    }
}

[HarmonyPatch(typeof(CosmeticItem), nameof(CosmeticItem.SetData))]
internal static class RandomCosmeticPoolItemDataPatch
{
    [HarmonyPrepare]
    internal static bool Prepare() => NativeRandomCosmeticInterop.UsesSdkLoadout;

    [HarmonyPostfix]
    private static void Postfix(CosmeticItem __instance, bool isEquipped)
    {
        if (!RandomCosmeticPoolPatchCapabilities.Armed)
            return;
        try
        {
            BppPatchHost.Features.RandomCosmeticPool.RefreshItem(__instance, isEquipped);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.RefreshList,
                ex
            );
        }
    }
}

[HarmonyPatch(typeof(CosmeticItem), nameof(CosmeticItem.SetEquipState))]
internal static class RandomCosmeticPoolSelectedPatch
{
    [HarmonyPrefix]
    private static void Prefix(CosmeticItem __instance, ref bool state)
    {
        if (!RandomCosmeticPoolPatchCapabilities.Armed)
            return;
        try
        {
            BppPatchHost.Features.RandomCosmeticPool.ResolveSelected(__instance, ref state);
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.ShowPool,
                ex
            );
        }
    }
}

[HarmonyPatch(typeof(CosmeticButtonBase), "HandleButtonHovered")]
internal static class RandomCosmeticPoolHoverPatch
{
    [HarmonyPrefix]
    private static bool Prefix(CosmeticButtonBase __instance, CosmeticButtonBase selectedButton)
    {
        if (!RandomCosmeticPoolPatchCapabilities.Armed)
            return true;
        try
        {
            return !BppPatchHost.Features.RandomCosmeticPool.KeepPoolLook(
                __instance,
                selectedButton
            );
        }
        catch (Exception ex)
        {
            BppPatchHost.Features.RandomCosmeticPool.Report(
                RandomCosmeticPoolOperation.ShowPool,
                ex
            );
            return true;
        }
    }
}
