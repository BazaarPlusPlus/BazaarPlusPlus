#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Host;
using HarmonyLib;
using TheBazaar.AppFramework;
using TheBazaar.Auth;
using TheBazaar.UI.Components;
using UnityEngine.UI;

namespace BazaarPlusPlus.Patches.Ios;

/// <summary>
/// Restores iOS Settings controls that the macOS Steam build hides in
/// <c>OptionsDialogController.OnEnable</c>: the Account / Log Out button (for Tempo Direct Login)
/// and <c>AlternativeInputToggle</c> (Advanced Mode under Mobile -&gt; Input Mode).
/// </summary>
[HarmonyPatch(typeof(OptionsDialogController))]
internal static class IosSettingsAccountButtonPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    [HarmonyPatch("OnEnable")]
    private static void OnEnablePostfix(OptionsDialogController __instance)
    {
        RestoreAccountButton(__instance);
        RestoreAlternativeInputToggle(__instance);
    }

    [HarmonyPrefix]
    [HarmonyPatch("OnDisable")]
    private static void OnDisablePrefix(OptionsDialogController __instance)
    {
        var button = __instance.LogOutButton;
        if (button != null)
            button.onClick.RemoveListener(__instance.OnLogOutButtonClick);
        DetachAlternativeInputToggle(__instance);
    }

    private static void RestoreAccountButton(OptionsDialogController instance)
    {
        var button = instance.LogOutButton;
        if (button == null)
            return;
        var signedIn =
            Services.TryGet<AccountSessionCoordinator>(out _) is { } session
            && session.Player.SignedIn;
        button.gameObject.SetActive(signedIn);
        button.onClick.RemoveListener(instance.OnLogOutButtonClick);
        if (signedIn)
            button.onClick.AddListener(instance.OnLogOutButtonClick);
    }

    internal static void RestoreAlternativeInputToggle(OptionsDialogController instance)
    {
        var altToggle = instance.AlternativeInputToggle;
        if (altToggle == null)
            return;
        var alternative = PlayerPreferences.Data.AlternativeInput;
        SyncSiblingGroupToggles(altToggle, alternative);
        altToggle.SetIsOnWithoutNotify(alternative);
        altToggle.gameObject.SetActive(true);
        SyncSiblingGroupToggles(altToggle, alternative);
        altToggle.SetIsOnWithoutNotify(alternative);
        if (altToggle is BazaarToggleController altController)
            altController.SetSelected(alternative);
        altToggle.onValueChanged.RemoveListener(OnAlternativeInputChanged);
        altToggle.onValueChanged.AddListener(OnAlternativeInputChanged);
    }

    internal static void DetachAlternativeInputToggle(OptionsDialogController instance)
    {
        var altToggle = instance.AlternativeInputToggle;
        if (altToggle != null)
            altToggle.onValueChanged.RemoveListener(OnAlternativeInputChanged);
    }

    private static void SyncSiblingGroupToggles(Toggle altToggle, bool alternative)
    {
        var group = altToggle.group;
        if (group == null)
            return;
        var scope = altToggle.transform.parent?.parent ?? altToggle.transform.parent;
        if (scope == null)
            return;
        foreach (var sibling in scope.GetComponentsInChildren<Toggle>(true))
        {
            if (sibling == null || sibling == altToggle || sibling.group != group)
                continue;
            sibling.SetIsOnWithoutNotify(!alternative);
            if (sibling is BazaarToggleController controller)
                controller.SetSelected(!alternative);
        }
    }

    internal static void OnAlternativeInputChanged(bool isOn)
    {
        PlayerPreferences.Data.AlternativeInput = isOn;
    }
}
