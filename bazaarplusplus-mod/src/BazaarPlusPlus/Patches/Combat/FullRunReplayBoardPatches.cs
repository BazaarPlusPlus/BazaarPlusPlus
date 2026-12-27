#nullable enable
using System.Reflection;
using HarmonyLib;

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
    private static bool Prefix(ref bool __result) =>
        FullRunReplayBoardViewPatch.Prefix(ref __result);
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
