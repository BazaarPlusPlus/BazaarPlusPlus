#nullable enable
using BazaarPlusPlus.GameInterop.Touch;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Patches;

// Both SkillController and SkillProxyRenderer use this setter, including tier changes.
[HarmonyPatch(typeof(SkillIconUpdater), nameof(SkillIconUpdater.UpdateSkillIconMaterial))]
internal static class AnimatedSkillIconPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => !TouchPlatform.IsMobile;

    [HarmonyPostfix]
    private static void Postfix(
        SkillIconUpdater __instance,
        Material ____instancedSkillIconMaterial,
        MeshRenderer ____skillIconMeshRenderer,
        int ____skillIconMaterialIndex,
        bool __result
    )
    {
        if (
            !__result
            || !BppPatchHost.TryGetFeatures(out var features)
            || features!.SkillAnimation == null
        )
            return;
        features.SkillAnimation.Track(
            __instance,
            ____instancedSkillIconMaterial,
            ____skillIconMeshRenderer,
            ____skillIconMaterialIndex
        );
    }
}

[HarmonyPatch(typeof(MobileSkillOverlayEntryView), nameof(MobileSkillOverlayEntryView.Bind))]
internal static class AnimatedSkillDetailPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => !TouchPlatform.IsMobile;

    [HarmonyPostfix]
    private static void Postfix(RawImage ____iconImage)
    {
        if (BppPatchHost.TryGetFeatures(out var features) && features!.SkillAnimation != null)
            features.SkillAnimation.Track(____iconImage);
    }
}
