#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Host;
using HarmonyLib;
using TheBazaar.Inputs;
using TheBazaar.Steam;
using TheBazaar.UI.Menu;
using UnityEngine;

namespace BazaarPlusPlus.Patches.Ios;

/// <summary>
/// Stops <see cref="InputSchemeTracker"/> from spawning <c>DetectSteamDeckAsync</c>, which would
/// otherwise yield every frame forever while <see cref="SteamModule.Initialized"/> stays false.
/// </summary>
[HarmonyPatch(typeof(InputSchemeTracker), "DetectSteamDeck")]
internal static class IosSkipSteamDeckDetectionPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix(InputSchemeTracker __instance)
    {
        __instance._steamDeckResolved = true;
        return false;
    }
}

/// <summary>Replaces the <c>steam://openurl/...</c> demo link with an HTTPS URL on iOS.</summary>
[HarmonyPatch(typeof(MainMenuDemoPopup), "OnPageOpen")]
internal static class IosDemoPopupWebUrlPatch
{
    private const string WebStoreUrl = "https://playthebazaar.com";

    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static bool Prefix()
    {
        Application.OpenURL(WebStoreUrl);
        return false;
    }
}
