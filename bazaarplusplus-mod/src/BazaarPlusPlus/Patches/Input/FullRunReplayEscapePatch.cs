using HarmonyLib;
using TheBazaar;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.Patches.Input;

// The native input callback runs before Update. Reserve keyboard Escape for the open
// drawer so the same press cannot also open settings. Existing popups still get Back.
[HarmonyPatch(typeof(PopupManager), nameof(PopupManager.HandleEscape))]
internal static class FullRunReplayEscapePatch
{
    [HarmonyPrefix]
    private static bool Prefix(PopupManager __instance) =>
        !BppPatchHost.FullRunReplayActive
        || Keyboard.current?.escapeKey.wasPressedThisFrame != true
        || __instance.IsAnyPopupOpen
        || __instance.IsSettingsOpen
        || !BppPatchHost.FullRunDrawerExpanded;
}
