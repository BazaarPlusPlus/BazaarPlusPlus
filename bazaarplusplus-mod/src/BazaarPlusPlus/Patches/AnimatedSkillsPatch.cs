#nullable enable
using HarmonyLib;
using TheBazaar;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Patches;

// Both SkillController and SkillProxyRenderer use this setter, including tier changes.
[HarmonyPatch(typeof(SkillIconUpdater), nameof(SkillIconUpdater.UpdateSkillIconMaterial))]
internal static class AnimatedSkillIconPatch
{
    [HarmonyPostfix]
    private static void Postfix(
        SkillIconUpdater __instance,
        Material ____instancedSkillIconMaterial,
        bool __result
    )
    {
        if (!__result || !BppPatchHost.TryGetFeatures(out var features))
            return;
        Behaviour? tierSource = __instance.GetComponentInParent<SkillProxyRenderer>(true);
        if (!tierSource)
            tierSource = __instance.GetComponentInParent<SkillController>(true);
        features!.SkillAnimation?.Track(__instance, tierSource, ____instancedSkillIconMaterial);
    }
}

[HarmonyPatch(typeof(MobileSkillOverlayEntryView), nameof(MobileSkillOverlayEntryView.Bind))]
internal static class AnimatedSkillDetailPatch
{
    [HarmonyPostfix]
    private static void Postfix(RawImage ____iconImage, SkillProxyRenderer skillProxy)
    {
        if (BppPatchHost.TryGetFeatures(out var features))
            features!.SkillAnimation?.Track(____iconImage, skillProxy);
    }
}
