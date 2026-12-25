#nullable enable
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Mobile.NativeAdjustment;
using HarmonyLib;
using Unity.Cinemachine;
using UnityEngine;
using Fill = BazaarPlusPlus.Core.Ui.ScreenFill;

namespace BazaarPlusPlus.Patches.ScreenFill;

/// <summary>
/// Cinemachine's brain writes its lens and position to the output camera in <c>LateUpdate</c>;
/// once it has, the Mobile UI's <see cref="TouchScreenFill.AfterCameraUpdate"/> widens the view
/// for a screen narrower than 16:10 (mobile platform only, ADR-0024). The argument-less
/// <c>LateUpdate</c> is hooked rather than <c>PushStateToUnityCamera</c>, as on the Android host,
/// whose <c>ref CameraState</c> argument crashed the IL2CPP trampoline. On iOS the postfix runs
/// through <c>Host/Ios/InterpreterMethodPatcher</c> like every other patch.
/// </summary>
[HarmonyPatch(typeof(CinemachineBrain), "LateUpdate")]
internal static class TouchScreenFillCameraPatch
{
    /// <summary>The HUD's Screen Fill while the HUD is mounted, else null.</summary>
    internal static TouchScreenFill? ScreenFill { get; set; }

    [HarmonyPrepare]
    private static bool Prepare() =>
        TouchPlatform.IsMobile
        && (
            !HostPlatformKey.IsIos
            || NeedsCameraHook(SystemInfo.deviceModel, Screen.width, Screen.height)
        );

    // Prepare runs once. Keep the hook for unknown devices, tablets and resizable Android windows.
    internal static bool NeedsCameraHook(string? model, int width, int height) =>
        string.IsNullOrEmpty(model)
        || !model.StartsWith("iPhone", StringComparison.Ordinal)
        || height <= 0
        || Fill.Aspect(width, height) < Fill.ReferenceAspect;

    [HarmonyPostfix]
    private static void Postfix(CinemachineBrain __instance) =>
        ScreenFill?.AfterCameraUpdate(__instance.OutputCamera);
}
