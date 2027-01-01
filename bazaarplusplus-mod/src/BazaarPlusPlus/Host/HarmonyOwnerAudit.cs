using HarmonyLib;
using HostHarmony = HarmonyLib.Harmony;

namespace BazaarPlusPlus.Host;

internal static class HarmonyOwnerAudit
{
    internal static IEnumerable<string> Read(Func<Patch, bool>? allowed = null) =>
        Collect(HostHarmony.GetAllPatchedMethods().Select(HostHarmony.GetPatchInfo), allowed);

    internal static IEnumerable<string> Collect(
        IEnumerable<HarmonyLib.Patches?> patches,
        Func<Patch, bool>? allowed = null
    ) =>
        patches
            .OfType<HarmonyLib.Patches>()
            .SelectMany(info =>
                ReportedOwners(
                    info.Owners,
                    info.Prefixes.Concat(info.Postfixes)
                        .Concat(info.Transpilers)
                        .Concat(info.Finalizers)
                        .Concat(info.ILManipulators),
                    allowed
                )
            )
            .Distinct(StringComparer.Ordinal);

    internal static IEnumerable<string> ReportedOwners(
        IEnumerable<string> owners,
        IEnumerable<Patch> patches,
        Func<Patch, bool>? allowed
    )
    {
        var unseen = new HashSet<string>(owners, StringComparer.Ordinal);
        foreach (var patch in patches)
        {
            unseen.Remove(patch.owner);
            if (allowed?.Invoke(patch) != true)
                yield return patch.owner;
        }
        foreach (var owner in unseen)
            yield return owner;
    }
}
