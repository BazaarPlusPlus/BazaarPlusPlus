using HarmonyLib;
using Il2CppTheBazaar;
using Il2CppTheBazaar.UI.EndOfRun;
using UnityEngine.Playables;

namespace BazaarPlusPlus.Android.Patches;

// Omit the Il2CppSystem.Nullable<int> argument from the Postfix so IL2CPP value-type marshaling
// never enters the hook; the handler reads the live cache and the label that the game just set.
[HarmonyPatch(typeof(HeroBannerController), nameof(HeroBannerController.SetLeaderboardPosition))]
internal static class HeroBannerSetLeaderboardPositionPatch
{
    [HarmonyPostfix]
    private static void Postfix(HeroBannerController __instance)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            AndroidPatchHost.Features?.RankDisplay?.ApplyHeroBannerLeaderboardPosition(__instance);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("rank_display_leaderboard", exception);
        }
    }
}

[HarmonyPatch(typeof(HeroBannerController), nameof(HeroBannerController.SetRankDivision))]
internal static class HeroBannerSetRankDivisionPatch
{
    [HarmonyPostfix]
    private static void Postfix(HeroBannerController __instance, int division)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            AndroidPatchHost.Features?.RankDisplay?.ApplyHeroBannerDivision(__instance, division);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("rank_display_division", exception);
        }
    }
}

[HarmonyPatch(
    typeof(EndOfRunRankController),
    nameof(EndOfRunRankController.SetLeaderboardPosition)
)]
internal static class EndOfRunSetLeaderboardPositionPatch
{
    [HarmonyPostfix]
    private static void Postfix(EndOfRunRankController __instance, int position)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            AndroidPatchHost.Features?.RankDisplay?.ApplyEndOfRunLeaderboardPosition(
                __instance,
                position
            );
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("rank_display_eor_leaderboard", exception);
        }
    }
}

[HarmonyPatch(typeof(EndOfRunRankController), nameof(EndOfRunRankController.SetRankDivision))]
internal static class EndOfRunSetRankDivisionPatch
{
    [HarmonyPostfix]
    private static void Postfix(EndOfRunRankController __instance, int division)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            AndroidPatchHost.Features?.RankDisplay?.ApplyEndOfRunDivision(__instance, division);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("rank_display_eor_division", exception);
        }
    }
}

[HarmonyPatch(typeof(EndOfRunRankController), nameof(EndOfRunRankController.RankUpCompleted))]
internal static class EndOfRunRankUpCompletedPatch
{
    [HarmonyPostfix]
    private static void Postfix(
        EndOfRunRankController __instance,
        PlayableDirector playableDirector
    )
    {
        _ = playableDirector;
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            AndroidPatchHost.Features?.RankDisplay?.ApplyEndOfRunRankUpCompleted(__instance);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("rank_display_eor_rankup", exception);
        }
    }
}
