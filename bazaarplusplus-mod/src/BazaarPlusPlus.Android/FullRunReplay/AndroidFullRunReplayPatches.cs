using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Game.FullRunReplay;
using HarmonyLib;
using Il2Cpp;
using Il2CppTheBazaar;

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
    internal static bool Prefix(ref bool __result)
    {
        if (AndroidFullRunFusionPatch.Starting)
        {
            __result = false;
            return false;
        }
        return AndroidFullRunReplayViewPatch.Prefix(ref __result);
    }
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

// OnCardFusedHandler reads the sync flag before its first await. The postfix runs at
// that suspension, leaving purchases, hover, encounter clicks and pedestal sync observed.
[HarmonyPatch(typeof(BoardManager), "OnCardFusedHandler")]
internal static class AndroidFullRunFusionPatch
{
    internal static bool Starting { get; private set; }

    [HarmonyPrefix]
    private static void Prefix() =>
        Starting =
            AndroidPatchHost.Mode == AndroidPatchMode.Enabled
            && FullRunReplayGuard.IsActive
            && FullRunReplayGuard.LiveStep != null;

    [HarmonyPostfix]
    private static void Postfix() => Starting = false;
}

[HarmonyPatch(typeof(CarpetController), nameof(CarpetController.UnlockPlayerSockets))]
internal static class AndroidFullRunCarpetPatch
{
    [HarmonyPostfix]
    private static void Postfix(
        CarpetController __instance,
        Il2CppSystem.Threading.Tasks.Task __result
    )
    {
        // Both targets already match only when UnlockPlayerSockets finishes synchronously.
        if (
            !(AndroidPatchHost.Mode == AndroidPatchMode.Enabled && FullRunReplayGuard.IsActive)
            || !__result.IsCompleted
            || __result.IsFaulted
            || __result.IsCanceled
        )
            return;
        var board = BoardManager.Instance;
        if (
            board is { WasCollected: false }
            && board != null
            && board._isUnrolling
            && board.playerCarpet == __instance
        )
            board.CarpetUnrolled();
    }
}
