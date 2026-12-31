using BazaarPlusPlus.Android.Game;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.NameOverride;
using HarmonyLib;
using Il2CppBazaarGameShared.TempoNet.Enums;
using Il2CppTheBazaar;
using Il2CppTheBazaar.ProfileData;

namespace BazaarPlusPlus.Android.Patches;

[HarmonyPatch(typeof(PlayerProfile), nameof(PlayerProfile.GetDisplayUsername))]
internal static class NameOverrideDisplayUsernamePatch
{
    [HarmonyPostfix]
    private static void Postfix(ref string __result)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            if (
                !NameOverrideRules.TryGetDisplayNameOverride(
                    AndroidPatchHost.Features?.EnableNameOverride.Value == true,
                    __result,
                    out var replacement
                )
            )
                return;
            __result = replacement!;
            NameOverrideLog.Applied(NameOverrideOperation.DisplayUsername);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("name_override", exception);
        }
    }
}

// All three UpdatePlayer overloads call SetHeroName. Leave HeroBannerUpdateData to this
// hook so the IL2CPP ValueType proxy and its embedded nullable never enter a struct patch.
[HarmonyPatch(typeof(HeroBannerController), nameof(HeroBannerController.SetHeroName))]
internal static class NameOverrideSetHeroNamePatch
{
    [HarmonyPrefix]
    private static void Prefix(
        HeroBannerController __instance,
        ref string newName,
        ref int usernameId
    ) => OverrideBanner(ref newName, ref usernameId, __instance, NameOverrideOperation.SetHeroName);

    internal static void OverrideBanner(
        ref string name,
        ref int id,
        HeroBannerController? banner,
        NameOverrideOperation operation
    )
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            if (AndroidPatchHost.Features?.EnableNameOverride.Value != true)
                return;
            var profileName = AndroidClientCache.TryGetProfileUsername();
            if (profileName == null)
                NameOverrideLog.ProfileUnavailable();
            if (
                !NameOverrideRules.TryGetReplacementName(
                    true,
                    profileName,
                    name,
                    out var replacement
                ) || (banner != null && AndroidNameOverride.IsOpponent(banner))
            )
                return;
            name = replacement!;
            id = 0;
            NameOverrideLog.Applied(operation);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("name_override", exception);
        }
    }
}

// Use the nullable proxy only for overload resolution. Neither prefix reads leaderboardPosition.
[HarmonyPatch(
    typeof(HeroBannerController),
    nameof(HeroBannerController.UpdatePlayer),
    new[]
    {
        typeof(string),
        typeof(int),
        typeof(string),
        typeof(ISeasonRank),
        typeof(Il2CppSystem.Nullable<int>),
    }
)]
internal static class NameOverrideSeasonRankPatch
{
    [HarmonyPrefix]
    private static void Prefix(
        HeroBannerController __instance,
        ref string userName,
        ref int nameId
    ) =>
        NameOverrideSetHeroNamePatch.OverrideBanner(
            ref userName,
            ref nameId,
            __instance,
            NameOverrideOperation.UpdatePlayer
        );
}

[HarmonyPatch(
    typeof(HeroBannerController),
    nameof(HeroBannerController.UpdatePlayer),
    new[]
    {
        typeof(string),
        typeof(int),
        typeof(string),
        typeof(ERank),
        typeof(int),
        typeof(Il2CppSystem.Nullable<int>),
    }
)]
internal static class NameOverrideRankPatch
{
    [HarmonyPrefix]
    private static void Prefix(
        HeroBannerController __instance,
        ref string userName,
        ref int nameId
    ) =>
        NameOverrideSetHeroNamePatch.OverrideBanner(
            ref userName,
            ref nameId,
            __instance,
            NameOverrideOperation.UpdatePlayer
        );
}
