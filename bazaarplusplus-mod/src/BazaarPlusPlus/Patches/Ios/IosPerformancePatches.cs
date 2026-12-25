#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Host.Ios;
using HarmonyLib;
using TheBazaar.QualityFramework;
using TheBazaar.Utilities;

namespace BazaarPlusPlus.Patches.Ios;

/// <summary>
/// Wakes up Tempo's mobile performance policy on the iOS Mono host. Because
/// <c>TheBazaarRuntime.dll</c> is compiled for macOS,
/// <see cref="MobilePerformancePolicy.IsActiveOnCurrentPlatform"/> returns <c>false</c> and both
/// <see cref="MobileThermalBridge"/> and <see cref="IosThermalBridge"/> return <c>-1</c>.
/// Every patch gates on <see cref="IosDirectLoginConfig.IsEnabled"/> in <c>[HarmonyPrepare]</c>.
/// </summary>
[HarmonyPatch(
    typeof(MobilePerformancePolicy),
    nameof(MobilePerformancePolicy.IsActiveOnCurrentPlatform),
    MethodType.Getter
)]
internal static class IosMobilePerformancePolicyPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPrefix]
    private static bool Prefix(ref bool __result)
    {
        __result = true;
        return false;
    }
}

/// <summary>Wires <see cref="MobileThermalBridge.GetThermalState"/> to iOS <c>NSProcessInfo</c>.</summary>
[HarmonyPatch(typeof(MobileThermalBridge), nameof(MobileThermalBridge.GetThermalState))]
internal static class IosMobileThermalBridgePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPrefix]
    private static bool Prefix(ref int __result)
    {
        __result = IosNativeThermalReader.GetThermalState();
        return false;
    }
}

/// <summary>Wires <see cref="IosThermalBridge"/> thermal and Low Power Mode probes on iOS.</summary>
[HarmonyPatch(typeof(IosThermalBridge))]
internal static class IosThermalBridgePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPrefix]
    [HarmonyPatch(nameof(IosThermalBridge.GetThermalState))]
    private static bool GetThermalStatePrefix(ref int __result)
    {
        __result = IosNativeThermalReader.GetThermalState();
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(nameof(IosThermalBridge.GetLowPowerMode))]
    private static bool GetLowPowerModePrefix(ref int __result)
    {
        __result = IosNativeThermalReader.GetLowPowerMode();
        return false;
    }
}
