#pragma warning disable CS0436
#nullable enable
using HarmonyLib;
using TheBazaar;
using TheBazaar.UI.EndOfRun;
using UnityEngine.Playables;

namespace BazaarPlusPlus.Patches.LegendaryPosition;

[HarmonyPatch(typeof(HeroBannerController), "SetLeaderboardPosition")]
internal static class HeroBannerSetLeaderboardPositionPatch
{
    [HarmonyPostfix]
    private static void Postfix(HeroBannerController __instance, int? leaderboardPosition)
    {
        if (BppPatchHost.TryGetFeatures(out var features) && features != null)
            features.RankDisplay.ApplyHeroBannerLeaderboardPosition(
                __instance,
                leaderboardPosition
            );
    }
}

[HarmonyPatch(typeof(HeroBannerController), "SetRankDivision")]
internal static class HeroBannerSetRankDivisionPatch
{
    [HarmonyPostfix]
    private static void Postfix(HeroBannerController __instance, int division)
    {
        if (BppPatchHost.TryGetFeatures(out var features) && features != null)
            features.RankDisplay.ApplyHeroBannerDivision(__instance, division);
    }
}

[HarmonyPatch(typeof(EndOfRunRankController), "SetLeaderboardPosition")]
internal static class EndOfRunSetLeaderboardPositionPatch
{
    [HarmonyPostfix]
    private static void Postfix(EndOfRunRankController __instance, int position)
    {
        if (BppPatchHost.TryGetFeatures(out var features) && features != null)
            features.RankDisplay.ApplyEndOfRunLeaderboardPosition(__instance, position);
    }
}

[HarmonyPatch(typeof(EndOfRunRankController), "SetRankDivision")]
internal static class EndOfRunSetRankDivisionPatch
{
    [HarmonyPostfix]
    private static void Postfix(EndOfRunRankController __instance, int division)
    {
        if (BppPatchHost.TryGetFeatures(out var features) && features != null)
            features.RankDisplay.ApplyEndOfRunDivision(__instance, division);
    }
}

[HarmonyPatch(typeof(EndOfRunRankController), "RankUpCompleted")]
internal static class EndOfRunRankUpCompletedPatch
{
    [HarmonyPostfix]
    private static void Postfix(
        EndOfRunRankController __instance,
        PlayableDirector playableDirector
    )
    {
        _ = playableDirector;
        if (BppPatchHost.TryGetFeatures(out var features) && features != null)
            features.RankDisplay.ApplyEndOfRunRankUpCompleted(__instance);
    }
}
