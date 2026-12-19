#pragma warning disable CS0436
#nullable enable
using System.Reflection;
using BazaarPlusPlus.Game.NameOverride;
using BazaarPlusPlus.GameInterop;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.NameOverride;

internal static class NameOverrideHelper
{
    public static bool IsEnabled => BppPatchHost.Services.Config.EnableNameOverrideConfig.Value;

    public static void OverrideBanner(ref string name, ref int id, NameOverrideOperation operation)
    {
        var enabled = IsEnabled;
        var profileName = enabled ? BppClientCacheBridge.TryGetProfileUsername() : null;
        if (enabled && string.IsNullOrWhiteSpace(profileName))
            NameOverrideLog.ProfileUnavailable();
        if (
            !NameOverrideRules.TryGetReplacementName(
                enabled,
                profileName,
                name,
                out var replacement
            )
        )
            return;

        name = replacement!;
        id = 0;
        NameOverrideLog.Applied(operation);
    }
}

[HarmonyPatch]
public static class PlayerProfileGetDisplayUsernamePatch
{
    private static MethodBase? TargetMethod()
    {
        var playerProfileType = AccessTools.TypeByName("TheBazaar.PlayerProfile");
        return playerProfileType == null
            ? null
            : AccessTools.Method(playerProfileType, "GetDisplayUsername");
    }

    [HarmonyPostfix]
    private static void Postfix(ref string __result)
    {
        if (
            !NameOverrideRules.TryGetDisplayNameOverride(
                NameOverrideHelper.IsEnabled,
                __result,
                out var replacementName
            )
        )
            return;

        __result = replacementName!;
        NameOverrideLog.Applied(NameOverrideOperation.DisplayUsername);
    }
}

[HarmonyPatch(
    typeof(HeroBannerController),
    "UpdatePlayer",
    new[]
    {
        typeof(string),
        typeof(int),
        typeof(string),
        typeof(TheBazaar.ProfileData.ISeasonRank),
        typeof(int?),
    }
)]
public static class UpdatePlayerPatch
{
    [HarmonyPrefix]
    private static void Prefix(ref string userName, ref int nameId) =>
        NameOverrideHelper.OverrideBanner(
            ref userName,
            ref nameId,
            NameOverrideOperation.UpdatePlayer
        );
}

[HarmonyPatch(typeof(HeroBannerController), "SetHeroName")]
public static class SetHeroNamePatch
{
    [HarmonyPrefix]
    private static void Prefix(ref string newName, ref int usernameId) =>
        NameOverrideHelper.OverrideBanner(
            ref newName,
            ref usernameId,
            NameOverrideOperation.SetHeroName
        );
}
