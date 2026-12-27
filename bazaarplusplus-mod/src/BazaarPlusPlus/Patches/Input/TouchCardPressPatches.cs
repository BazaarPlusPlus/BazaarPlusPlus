#nullable enable
using BazaarPlusPlus.GameInterop.Touch;
using HarmonyLib;
using UnityEngine.EventSystems;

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

/// <summary>
/// Legacy mobile card press shim for older Mac builds where <c>CardController.OnPointerDown</c>
/// and <c>OnPointerUp</c> had empty bodies (<see cref="TouchCardPress"/>). Disabled automatically
/// when the game includes native mobile card press handling (1.0.13628+).
/// </summary>
[HarmonyPatch]
internal static class TouchCardPressFallbackPatches
{
    [HarmonyPrepare]
    private static bool Prepare() =>
        TouchPlatform.IsMobile && !TouchCardPress.HasNativeMobilePress();

    [HarmonyPostfix]
    [HarmonyPatch(typeof(CardController), nameof(CardController.OnPointerDown))]
    private static void Down(CardController __instance, PointerEventData eventData) =>
        TouchCardPress.Down(__instance, eventData);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(CardController), nameof(CardController.OnPointerUp))]
    private static void Up(CardController __instance, PointerEventData eventData) =>
        TouchCardPress.Up(__instance, eventData);

    // MainPointerUp runs the click on a mobile platform.
    [HarmonyPrefix]
    [HarmonyPatch(typeof(CardController), nameof(CardController.OnPointerClick))]
    private static bool Click() => false;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(ItemController), nameof(ItemController.OnBeginDrag))]
    private static void BeganDrag(ItemController __instance) => TouchCardPress.Moved(__instance);
}
