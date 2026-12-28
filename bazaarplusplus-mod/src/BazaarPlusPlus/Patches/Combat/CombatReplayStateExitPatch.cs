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

// Both board loaders write IsCombatState() after awaiting materials. ReplayState
// returns false, bypassing BoardManager's already-true frame cache.
[HarmonyPatch(typeof(HeroBoardController), nameof(HeroBoardController.SetToCombat))]
internal static class CombatReplayBoardFramePatch
{
    internal static bool InPvpReplay =>
        CombatReplayPatchGuard.IsReplayStartOrPlaybackActive
        && AppState.CurrentState is ReplayState
        && Data.SimPvpOpponent != null;

    [HarmonyPrefix]
    internal static void Prefix(ref bool __0)
    {
        if (!__0 && InPvpReplay)
            __0 = true;
    }
}

// Registration alone doesn't apply the cached mode while materials are pending.
[HarmonyPatch(typeof(HeroBoardController), "OnEnable")]
internal static class CombatReplayBoardEnablePatch
{
    [HarmonyPostfix]
    internal static void Postfix(HeroBoardController __instance)
    {
        if (CombatReplayBoardFramePatch.InPvpReplay)
            __instance.SetToCombat(true);
    }
}
