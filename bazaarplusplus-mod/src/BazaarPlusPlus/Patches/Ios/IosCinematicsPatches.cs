#pragma warning disable CS0436
#nullable enable
using BazaarGameShared.Domain.Core.Types;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.Ios;

/// <summary>
/// Disables desktop intro and hero trailers on the iOS Mono host so stripping the 466 MB
/// <c>trailers_assets_all.bundle</c> never stalls boot, triggers <c>Events.PlayingTrailer</c>
/// (which hides <c>MainMenuController</c> children), or loads missing <c>VideoClip</c> assets.
/// Every patch gates on <see cref="IosDirectLoginConfig.IsEnabled"/> in <c>[HarmonyPrepare]</c>.
/// </summary>
[HarmonyPatch(typeof(Config), nameof(Config.DisableCinematics), MethodType.Getter)]
internal static class IosDisableCinematicsPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPrefix]
    private static bool Prefix(ref bool __result)
    {
        __result = true;
        return false;
    }
}

/// <summary>
/// Defensive guards on <see cref="TrailerComponent"/> on iOS: skips scanning trailer addresses,
/// reports no hero trailers pending, and short-circuits <c>StartRunVideo</c> before touching
/// <c>Addressables</c> or <c>Events.PlayingTrailer</c>.
/// </summary>
[HarmonyPatch(typeof(TrailerComponent))]
internal static class IosSkipTrailersPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPrefix]
    [HarmonyPatch("CheckForTrailers")]
    private static bool CheckForTrailersPrefix()
    {
        TrailerComponent._trailerAssets?.Clear();
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(nameof(TrailerComponent.ShouldShowTrailerForHero), typeof(EHero))]
    private static bool ShouldShowTrailerForHeroPrefix(ref bool __result)
    {
        __result = false;
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch("StartRunVideo", typeof(string))]
    private static bool StartRunVideoPrefix(TrailerComponent __instance, ref Task __result)
    {
        if (__instance != null)
            __instance.HandleVideoPlayerCleanup();
        __result = Task.CompletedTask;
        return false;
    }
}
