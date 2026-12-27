#nullable enable
using BazaarPlusPlus.GameInterop.Touch;
using HarmonyLib;

namespace BazaarPlusPlus.Patches.Input;

/// <summary>Touch tooltip upgrade-preview reset on mobile platforms.</summary>
[HarmonyPatch]
internal static class TouchCardPressPatches
{
    [HarmonyPrepare]
    private static bool Prepare() => TouchPlatform.IsMobile;

    // A new card's tooltip starts its upgrade toggle at the settings switch.
    [HarmonyPrefix]
    [HarmonyPatch(typeof(CardController), "ShowTooltips")]
    private static void ShowingTooltips(CardController __instance)
    {
        if (BppPatchHost.TryGetFeatures(out var features))
            features?.BeginTouchUpgradeTooltip?.Invoke(__instance.CardData);
    }
}
