using HarmonyLib;
using TheBazaar;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.Patches.Input;

// Native input runs before Update. Reserve Escape for drawer collapse or replay exit
// so opening Settings cannot consume the press before the HUD sees it.
[HarmonyPatch(typeof(PopupManager), nameof(PopupManager.HandleEscape))]
internal static class FullRunReplayEscapePatch
{
    [HarmonyPrefix]
    private static bool Prefix(PopupManager __instance) =>
        !BppPatchHost.FullRunReplayActive
        || Keyboard.current?.escapeKey.wasPressedThisFrame != true
        || BppPatchHost.PassFullRunEscape(__instance.IsAnyPopupOpen, __instance.IsSettingsOpen);
}
