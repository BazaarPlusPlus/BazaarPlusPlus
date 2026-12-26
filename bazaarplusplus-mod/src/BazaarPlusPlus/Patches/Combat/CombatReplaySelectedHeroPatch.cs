using BazaarGameShared.Domain.Core.Types;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.Combat;

[HarmonyPatch(typeof(Data), nameof(Data.SelectedHero), MethodType.Getter)]
internal static class CombatReplaySelectedHeroPatch
{
    [HarmonyPrefix]
    internal static bool Prefix(ref EHero __result)
    {
        // CurrentRun takes precedence over menu selection while a live run is paused.
        if (BppPatchHost.ReplayPlayerHeroOverride is not { } hero || hero == EHero.Common)
            return true;

        __result = hero;
        return false;
    }
}
