#nullable enable
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.Combat;

[HarmonyPatch(typeof(StartRunAppState), nameof(StartRunAppState.FinalizeRunInitialization))]
internal static class CombatReplayFinalizeRunInitializationPatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref Task __result)
    {
        if (!CombatReplayPatchGuard.IsReplayStartOrPlaybackActive)
            return true;

        __result = Task.CompletedTask;
        return false;
    }
}

// Replay bootstrap unloads GameplayLoading itself, without the live run's Fadeout.
// Let Awake continue through the native carpet, portrait and tick registration.
[HarmonyPatch(
    typeof(TheBazaar.SequenceFramework.VisualSequences.TransitionInComponent),
    "WaitForLoadingScreenFade"
)]
internal static class ReplayLoadingScreenFadePatch
{
    [HarmonyPrefix]
    internal static bool Prefix(ref Task __result)
    {
        if (!CombatReplayPatchGuard.IsReplayStartOrPlaybackActive)
            return true;
        __result = Task.CompletedTask;
        return false;
    }
}
