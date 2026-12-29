#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Host;
using HarmonyLib;
using TheBazaar;
using UnityEngine.UI;

namespace BazaarPlusPlus.Patches.Ios;

[HarmonyPatch(typeof(Button), "Press")]
internal static class IosHapticsButtonPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(Button __instance, out long __state)
    {
        __state =
            __instance != null && __instance.IsActive() && __instance.IsInteractable()
                ? BppPatchHost.CurrentHapticDomainSequence()
                : -1L;
    }

    [HarmonyPostfix]
    private static void Postfix(long __state)
    {
        if (__state >= 0L && BppPatchHost.CurrentHapticDomainSequence() == __state)
            BppPatchHost.NotifyHapticUiButtonClicked();
    }
}

[HarmonyPatch(typeof(Toggle), "InternalToggle")]
internal static class IosHapticsTogglePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(Toggle __instance, out long __state)
    {
        __state =
            __instance != null && __instance.IsActive() && __instance.IsInteractable()
                ? BppPatchHost.CurrentHapticDomainSequence()
                : -1L;
    }

    [HarmonyPostfix]
    private static void Postfix(long __state)
    {
        if (__state >= 0L && BppPatchHost.CurrentHapticDomainSequence() == __state)
            BppPatchHost.NotifyHapticUiButtonClicked();
    }
}

[HarmonyPatch(typeof(CardController), "Select", new Type[0])]
internal static class IosHapticsCardFocusPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(CardController __instance, out bool __state) =>
        __state = __instance != null && __instance.IsCursorOverCard;

    [HarmonyPostfix]
    private static void Postfix(CardController __instance, bool __state)
    {
        if (
            !__state
            && __instance != null
            && __instance.IsCardVisible
            && __instance.IsCursorOverCard
        )
            BppPatchHost.NotifyHapticCardFocused();
    }
}

[HarmonyPatch(typeof(QuickConfirmDragPresenter), "SetState")]
internal static class IosHapticsQuickConfirmPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(QuickConfirmDragPresenter __instance, out bool __state) =>
        __state = __instance != null && __instance.IsArmed;

    [HarmonyPostfix]
    private static void Postfix(QuickConfirmDragPresenter __instance, bool __state)
    {
        var armed = __instance != null && __instance.IsArmed;
        if (!__state && armed)
            BppPatchHost.NotifyHapticQuickConfirmArmed();
        else if (__state && !armed)
            BppPatchHost.NotifyHapticQuickConfirmEnded();
    }
}
