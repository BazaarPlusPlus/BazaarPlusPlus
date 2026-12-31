using HostHarmony = HarmonyLib.Harmony;

namespace BazaarPlusPlus.Host;

internal static class HarmonyOwnerAudit
{
    internal static IEnumerable<string> Read() =>
        Collect(HostHarmony.GetAllPatchedMethods().Select(HostHarmony.GetPatchInfo));

    internal static IEnumerable<string> Collect(IEnumerable<HarmonyLib.Patches?> patches) =>
        patches
            .SelectMany(info => info?.Owners.AsEnumerable() ?? [])
            .Distinct(StringComparer.Ordinal);
}
