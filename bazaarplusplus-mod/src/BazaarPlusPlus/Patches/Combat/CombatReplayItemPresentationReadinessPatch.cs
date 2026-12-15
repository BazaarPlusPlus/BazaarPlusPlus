#nullable enable
#pragma warning disable CS0436

using System.Reflection;
using BazaarGameClient.Domain.Models.Cards;
using BazaarPlusPlus.Game.CombatReplay.Bootstrap;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.Combat;

[HarmonyPatch]
internal static class CombatReplayItemPresentationReadinessPatch
{
    [HarmonyPatch(typeof(ItemController), nameof(ItemController.Setup), [typeof(Card)])]
    [HarmonyPostfix]
    private static void TrackItemSetup(ref Task __result) =>
        __result = ReplayItemPresentationReadiness.Track(__result);
}

[HarmonyPatch]
internal static class CombatReplayBoardSpawnReadinessPatch
{
    [HarmonyTargetMethod]
    internal static MethodBase? TargetMethod() => ResolveTargetMethod(typeof(ReplayState));

    internal static MethodBase? ResolveTargetMethod(Type replayStateType) =>
        AccessTools.Method(replayStateType, "SpawnCombatCards", [typeof(bool)])
        ?? AccessTools.Method(replayStateType, "SpawnCombatCards", Type.EmptyTypes);

    [HarmonyPostfix]
    private static void TrackBoardSpawn(ref Task __result) =>
        __result = ReplayItemPresentationReadiness.Track(__result);
}
