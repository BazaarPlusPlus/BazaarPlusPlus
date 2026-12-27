#nullable enable
using System.Reflection;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.Combat;

[HarmonyPatch]
internal static class FullRunReplayBoardViewPatch
{
    internal static MethodInfo? Resolve(
        Type board,
        string name,
        BindingFlags scope = BindingFlags.Static
    ) =>
        board.GetMethod(
            name,
            scope | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            Type.EmptyTypes,
            null
        )
            is { ReturnType: var result } method
        && result == typeof(bool)
            ? method
            : null;

    private static MethodBase? TargetMethod() =>
        Resolve(typeof(BoardManager), "IsObservedBoardViewActive");

    private static bool Prepare() => TargetMethod() != null;

    [HarmonyPrefix]
    internal static bool Prefix(ref bool __result)
    {
        if (!BppPatchHost.FullRunReplayActive)
            return true;
        __result = true;
        return false;
    }
}

[HarmonyPatch]
internal static class FullRunReplayBoardSyncPatch
{
    private static MethodBase? TargetMethod() =>
        FullRunReplayBoardViewPatch.Resolve(typeof(BoardManager), "IsObservedBoardSyncActive");

    private static bool Prepare() => TargetMethod() != null;

    [HarmonyPrefix]
    internal static bool Prefix(ref bool __result)
    {
        if (FullRunFusionPatch.Starting)
        {
            __result = false;
            return false;
        }
        return FullRunReplayBoardViewPatch.Prefix(ref __result);
    }
}

[HarmonyPatch]
internal static class FullRunReplayStoragePatch
{
    private static MethodBase? TargetMethod() =>
        FullRunReplayBoardViewPatch.Resolve(
            typeof(BoardManager),
            "IsStorageOpeningBlocked",
            BindingFlags.Instance
        );

    private static bool Prepare() => TargetMethod() != null;

    [HarmonyPrefix]
    internal static bool Prefix(ref bool __result)
    {
        if (!BppPatchHost.FullRunReplayActive)
            return true;
        __result = false;
        return false;
    }
}

// OnCardFusedHandler reads the sync flag before its first await. The postfix runs at
// that suspension, leaving purchases, hover, encounter clicks and pedestal sync observed.
[HarmonyPatch(typeof(BoardManager), "OnCardFusedHandler")]
internal static class FullRunFusionPatch
{
    internal static bool Starting { get; private set; }

    [HarmonyPrefix]
    private static void Prefix() => Starting = BppPatchHost.FullRunReplayPlayingStep;

    [HarmonyPostfix]
    private static void Postfix() => Starting = false;
}

[HarmonyPatch(typeof(CarpetController), nameof(CarpetController.UnlockPlayerSockets))]
internal static class FullRunCarpetPatch
{
    [HarmonyPostfix]
    private static void Postfix(CarpetController __instance, Task __result)
    {
        // Both targets already match only when UnlockPlayerSockets finishes synchronously.
        if (
            !(BppPatchHost.FullRunReplayActive)
            || !__result.IsCompleted
            || __result.IsFaulted
            || __result.IsCanceled
        )
            return;
        var board = Singleton<BoardManager>.Instance;
        if (board != null && board._isUnrolling && board.playerCarpet == __instance)
            board.CarpetUnrolled();
    }
}
