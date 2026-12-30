#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Host;
using HarmonyLib;
using TheBazaar.AppFramework;
using TheBazaar.Auth;
using TheBazaar.UI.Components;
using UnityEngine.Events;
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
        Bind(
            altToggle.onValueChanged,
            value => SyncSiblingGroupToggles(altToggle, value),
            altToggle.SetIsOnWithoutNotify,
            () => altToggle.gameObject.SetActive(true),
            value =>
            {
                if (altToggle is BazaarToggleController controller)
                    controller.SetSelected(value);
            }
        );
    }

    internal static void Bind(
        UnityEvent<bool> changes,
        Action<bool> siblings,
        Action<bool> toggle,
        Action activate,
        Action<bool> select
    )
    {
        var alternative = PlayerPreferences.Data.AlternativeInput;
        // Activating the group may select its first member again.
        siblings(!alternative);
        toggle(alternative);
        activate();
        siblings(!alternative);
        toggle(alternative);
        select(alternative);
        Detach(changes);
        changes.AddListener(OnAlternativeInputChanged);
    }

    internal static void Detach(UnityEvent<bool> changes) =>
        changes.RemoveListener(OnAlternativeInputChanged);

    internal static void DetachAlternativeInputToggle(OptionsDialogController instance)
    {
        var altToggle = instance.AlternativeInputToggle;
        if (altToggle != null)
            Detach(altToggle.onValueChanged);
    }

    private static void SyncSiblingGroupToggles(Toggle altToggle, bool selected)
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
            sibling.SetIsOnWithoutNotify(selected);
            if (sibling is BazaarToggleController controller)
                controller.SetSelected(selected);
        }
    }

    internal static void OnAlternativeInputChanged(bool isOn)
    {
        PlayerPreferences.Data.AlternativeInput = isOn;
    }
}
