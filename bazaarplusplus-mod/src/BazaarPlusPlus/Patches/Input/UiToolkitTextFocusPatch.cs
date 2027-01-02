using BazaarPlusPlus.Core.Game.Input;
using BazaarPlusPlus.GameInterop.Input;
using HarmonyLib;
using TheBazaar.Inputs.Navigation;
using UnityEngine.EventSystems;
using UnityEngine.UIElements;

namespace BazaarPlusPlus.Patches.Input;

[HarmonyPatch(typeof(MenuNavigator), "SelectionHandlesDrag")]
internal static class UiToolkitTextFocusPatch
{
    // OnClickCanceled deselects non-drag targets on mouse-up, blurring the entire panel.
    [HarmonyPostfix]
    private static void Postfix(ref bool __result)
    {
        if (__result)
            return;

        var selected = EventSystem.current?.currentSelectedGameObject;
        if (selected == null)
            return;

        var isPanel = selected.TryGetComponent<PanelEventHandler>(out var handler);
        __result = UiToolkitTextFocusSelectionGuard.ShouldPreserveSelection(
            __result,
            isPanel,
            isPanel && UiToolkitTextFocus.HasEditableField(handler.panel?.focusController)
        );
    }
}
