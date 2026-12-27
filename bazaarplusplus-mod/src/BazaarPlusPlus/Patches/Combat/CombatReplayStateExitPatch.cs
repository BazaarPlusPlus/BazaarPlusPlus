#nullable enable
using BazaarPlusPlus.Game.CombatReplay;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.Combat;

[HarmonyPatch(typeof(ReplayState), nameof(ReplayState.Exit))]
internal static class CombatReplayStateExitPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return !CombatReplayRuntime.TryExitBootstrappedSavedReplayToMenu();
    }
}

// CombatSimHandler also emits CombatStarted during ReplayState. The injected
// replay has already selected and started its warmed track.
[HarmonyPatch(typeof(SoundEventListener), "OnCombatStart")]
internal static class ReplayCombatMusicPatch
{
    [HarmonyPrefix]
    internal static bool Prefix()
    {
        if (!CombatReplayPatchGuard.IsReplayStartOrPlaybackActive)
            return true;
        BppPatchHost.OnReplayCombatStart();
        return false;
    }
}
