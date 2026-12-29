#nullable enable
using HarmonyLib;
using Il2Cpp;
using Il2CppTheBazaar;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Patches;

[HarmonyPatch(typeof(Button), "Press")]
internal static class AndroidHapticsButtonPatch
{
    private static void Prefix(Button __instance, out long __state)
    {
        __state =
            __instance != null && __instance.IsActive() && __instance.IsInteractable()
                ? AndroidPatchHost.CurrentHapticDomainSequence()
                : -1L;
    }

    private static void Postfix(long __state)
    {
        if (__state >= 0L && AndroidPatchHost.CurrentHapticDomainSequence() == __state)
            AndroidPatchHost.NotifyHapticUiButtonClicked();
    }
}

[HarmonyPatch(typeof(Toggle), "InternalToggle")]
internal static class AndroidHapticsTogglePatch
{
    private static void Prefix(Toggle __instance, out long __state)
    {
        __state =
            __instance != null && __instance.IsActive() && __instance.IsInteractable()
                ? AndroidPatchHost.CurrentHapticDomainSequence()
                : -1L;
    }

    private static void Postfix(long __state)
    {
        if (__state >= 0L && AndroidPatchHost.CurrentHapticDomainSequence() == __state)
            AndroidPatchHost.NotifyHapticUiButtonClicked();
    }
}

[HarmonyPatch(typeof(CardController), "Select", new Type[0])]
internal static class AndroidHapticsCardFocusPatch
{
    private static void Prefix(CardController __instance, out bool __state) =>
        __state = __instance != null && __instance.IsCursorOverCard;

    private static void Postfix(CardController __instance, bool __state)
    {
        if (
            !__state
            && __instance != null
            && __instance.IsCardVisible
            && __instance.IsCursorOverCard
        )
            AndroidPatchHost.NotifyHapticCardFocused();
    }
}

[HarmonyPatch(typeof(QuickConfirmDragPresenter), "SetState")]
internal static class AndroidHapticsQuickConfirmPatch
{
    private static void Prefix(QuickConfirmDragPresenter __instance, out bool __state) =>
        __state = __instance != null && __instance.IsArmed;

    private static void Postfix(QuickConfirmDragPresenter __instance, bool __state)
    {
        var armed = __instance != null && __instance.IsArmed;
        if (!__state && armed)
            AndroidPatchHost.NotifyHapticQuickConfirmArmed();
        else if (__state && !armed)
            AndroidPatchHost.NotifyHapticQuickConfirmEnded();
    }
}
