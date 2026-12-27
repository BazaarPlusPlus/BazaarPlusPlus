using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Game.FullRunReplay;
using HarmonyLib;
using Il2Cpp;

namespace BazaarPlusPlus.Android.FullRunReplay;

[HarmonyPatch(typeof(BoardManager), nameof(BoardManager.IsObservedBoardViewActive))]
internal static class AndroidFullRunReplayViewPatch
{
    [HarmonyPrefix]
    internal static bool Prefix(ref bool __result)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled || !FullRunReplayGuard.IsActive)
            return true;
        __result = true;
        return false;
    }
}

[HarmonyPatch(typeof(BoardManager), nameof(BoardManager.IsObservedBoardSyncActive))]
internal static class AndroidFullRunReplaySyncPatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref bool __result) =>
        AndroidFullRunReplayViewPatch.Prefix(ref __result);
}

[HarmonyPatch(typeof(BoardManager), nameof(BoardManager.IsStorageOpeningBlocked))]
internal static class AndroidFullRunReplayStoragePatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref bool __result)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled || !FullRunReplayGuard.IsActive)
            return true;
        __result = false;
        return false;
    }
}
