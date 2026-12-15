#nullable enable
using System.Reflection;
using BazaarPlusPlus.GameInterop.RandomCosmetics;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.RandomCosmetics;

// Patches apply per class. Require every patch and native member before arming the pool
// so a partial install cannot alter the native loadout.
internal static class RandomCosmeticPoolPatchCapabilities
{
    private static volatile bool _armed;

    internal static bool Armed => _armed;

    internal static void Capture()
    {
        bool armed;
        try
        {
            armed = Probe(
                Harmony.GetPatchInfo,
                BppPatchHost.Features.RandomCosmeticPool.CanReadCollection
            );
        }
        catch (Exception)
        {
            armed = false;
        }

        _armed = armed;
        if (!armed)
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Lobby,
                    "lobby.random_cosmetic_pool.unavailable",
                    storm: []
                )
            );
    }

    internal static void Clear() => _armed = false;

    internal static bool CanSupportLoadedRuntime() =>
        HasLoadoutTargetAndAdapter()
        && AccessTools.DeclaredMethod(typeof(CosmeticsPanelController), "OnCosmeticPressed") != null
        && AccessTools.DeclaredMethod(typeof(LoadoutPopupController), "OnRandomizeToggled") != null
        && AccessTools.DeclaredMethod(typeof(CosmeticsPanelController), "OnRandomizeToggleChanged")
            != null
        && AccessTools.DeclaredMethod(typeof(CosmeticsPanelController), "HandleButtonDimming")
            != null
        && AccessTools.DeclaredMethod(typeof(CosmeticsListManager), "EquipItem") != null
        && AccessTools.DeclaredMethod(typeof(CosmeticsListManager), "FetchCosmetics") != null
        && (
            !NativeRandomCosmeticInterop.UsesSdkLoadout
            || AccessTools.DeclaredMethod(typeof(CosmeticItem), nameof(CosmeticItem.SetData))
                != null
        )
        && AccessTools.DeclaredMethod(typeof(CosmeticItem), nameof(CosmeticItem.SetEquipState))
            != null
        && AccessTools.DeclaredMethod(typeof(CosmeticButtonBase), "HandleButtonHovered") != null
        && HasRequiredFields()
        && NativeRandomCosmeticInterop.CanReadCollection;

    internal static bool Probe(
        Func<MethodBase, HarmonyLib.Patches?> getPatchInfo,
        bool canReadCollection
    ) =>
        HasInstalledLoadoutPatch(getPatchInfo)
        && Installed(
            getPatchInfo,
            typeof(CosmeticsPanelController),
            "OnCosmeticPressed",
            typeof(RandomCosmeticPoolCategoryPatch),
            info => info.Prefixes
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticsPanelController),
            "OnCosmeticPressed",
            typeof(RandomCosmeticPoolCategoryPatch),
            info => info.Finalizers
        )
        && Installed(
            getPatchInfo,
            typeof(LoadoutPopupController),
            "OnRandomizeToggled",
            typeof(RandomCosmeticPoolKeepListPatch),
            info => info.Prefixes
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticsPanelController),
            "OnRandomizeToggleChanged",
            typeof(RandomCosmeticPoolTogglePatch),
            info => info.Prefixes
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticsPanelController),
            "OnRandomizeToggleChanged",
            typeof(RandomCosmeticPoolTogglePatch),
            info => info.Postfixes
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticsPanelController),
            "OnRandomizeToggleChanged",
            typeof(RandomCosmeticPoolTogglePatch),
            info => info.Finalizers
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticsPanelController),
            "HandleButtonDimming",
            typeof(RandomCosmeticPoolDimmingPatch),
            info => info.Prefixes
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticsListManager),
            "EquipItem",
            typeof(RandomCosmeticPoolClickPatch),
            info => info.Prefixes
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticsListManager),
            "FetchCosmetics",
            typeof(RandomCosmeticPoolListPatch),
            info => info.Postfixes
        )
        && (
            !NativeRandomCosmeticInterop.UsesSdkLoadout
            || Installed(
                getPatchInfo,
                typeof(CosmeticItem),
                nameof(CosmeticItem.SetData),
                typeof(RandomCosmeticPoolItemDataPatch),
                info => info.Postfixes
            )
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticItem),
            nameof(CosmeticItem.SetEquipState),
            typeof(RandomCosmeticPoolSelectedPatch),
            info => info.Prefixes
        )
        && Installed(
            getPatchInfo,
            typeof(CosmeticButtonBase),
            "HandleButtonHovered",
            typeof(RandomCosmeticPoolHoverPatch),
            info => info.Prefixes
        )
        && HasRequiredFields()
        && canReadCollection;

    private static bool HasLoadoutTargetAndAdapter() =>
        RandomCosmeticPoolLoadoutPatch.TargetMethod() != null
        || (
            RandomCosmeticPoolSdkLoadoutPatch.TargetMethod() != null
            && NativeRandomCosmeticInterop.CanApplySdkLoadout
        );

    private static bool HasInstalledLoadoutPatch(Func<MethodBase, HarmonyLib.Patches?> getPatchInfo)
    {
        if (RandomCosmeticPoolLoadoutPatch.TargetMethod() is { } legacyTarget)
            return Installed(
                getPatchInfo,
                legacyTarget,
                typeof(RandomCosmeticPoolLoadoutPatch),
                info => info.Postfixes
            );

        if (
            RandomCosmeticPoolSdkLoadoutPatch.TargetMethod() is { } sdkTarget
            && NativeRandomCosmeticInterop.CanApplySdkLoadout
        )
            return Installed(
                getPatchInfo,
                sdkTarget,
                typeof(RandomCosmeticPoolSdkLoadoutPatch),
                info => info.Postfixes
            );

        return false;
    }

    private static bool HasRequiredFields() =>
        HasField(typeof(CosmeticsPanelController), "_randomizeToggle")
        && HasField(typeof(CosmeticsPanelController), "_cosmeticsListManager")
        && HasField(typeof(CosmeticsPanelController), "_lastSelectedType")
        && HasField(typeof(CosmeticsListManager), "_cosmeticsContent")
        && HasField(typeof(CosmeticsListManager), "_lastEquippedItem")
        && HasField(typeof(CosmeticItem), "_equipableItem");

    private static bool Installed(
        Func<MethodBase, HarmonyLib.Patches?> getPatchInfo,
        Type type,
        string method,
        Type patchClass,
        Func<HarmonyLib.Patches, IEnumerable<Patch>> kind
    )
    {
        var original = AccessTools.DeclaredMethod(type, method);
        return original != null && Installed(getPatchInfo, original, patchClass, kind);
    }

    private static bool Installed(
        Func<MethodBase, HarmonyLib.Patches?> getPatchInfo,
        MethodBase original,
        Type patchClass,
        Func<HarmonyLib.Patches, IEnumerable<Patch>> kind
    )
    {
        var info = getPatchInfo(original);
        return info != null
            && kind(info)
                .Any(patch =>
                    patch.owner == BppPluginMetadata.Guid
                    && patch.PatchMethod?.DeclaringType == patchClass
                );
    }

    private static bool HasField(Type type, string name) =>
        AccessTools.DeclaredField(type, name) is FieldInfo;
}
