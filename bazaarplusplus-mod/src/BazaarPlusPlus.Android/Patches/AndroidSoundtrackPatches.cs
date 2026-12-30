#nullable enable
using BazaarPlusPlus.Android.GameInterop;
using HarmonyLib;
using Il2Cpp;
using Il2CppTheBazaar;

namespace BazaarPlusPlus.Android.Patches;

[HarmonyPatch(typeof(SoundManager), nameof(SoundManager.LoadSoundtrack), typeof(SoundtrackSO))]
internal static class AndroidSoundtrackLoadPatch
{
    [HarmonyPrefix]
    private static bool Prefix(SoundManager __instance, SoundtrackSO BoardSoundtrack)
    {
        if (
            AndroidPatchHost.Mode != AndroidPatchMode.Enabled
            || !AndroidSoundtrackPatchGate.IsActive
        )
            return true;
        try
        {
            AndroidSoundtrackWindowController.StartLoadSoundtrack(__instance, BoardSoundtrack);
            return false;
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("soundtrack_load", ex);
            return true;
        }
    }
}

[HarmonyPatch(typeof(SoundManager), nameof(SoundManager.PlayTrack), typeof(uint))]
internal static class AndroidSoundtrackPlayTrackPatch
{
    [HarmonyPostfix]
    private static void Postfix(SoundManager __instance, uint index)
    {
        if (
            AndroidPatchHost.Mode != AndroidPatchMode.Enabled
            || !AndroidSoundtrackPatchGate.IsActive
        )
            return;
        try
        {
            AndroidSoundtrackWindowController.OnSoundtrackTrackPlayed(__instance, index);
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("soundtrack_play_track", ex);
        }
    }
}

[HarmonyPatch(typeof(SoundManager), nameof(SoundManager.UnloadSoundTrack))]
internal static class AndroidSoundtrackUnloadPatch
{
    [HarmonyPostfix]
    private static void Postfix(SoundManager __instance)
    {
        if (
            AndroidPatchHost.Mode != AndroidPatchMode.Enabled
            || !AndroidSoundtrackPatchGate.IsActive
        )
            return;
        try
        {
            AndroidSoundtrackWindowController.OnSoundtrackUnloaded(__instance);
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("soundtrack_unload", ex);
        }
    }
}

[HarmonyPatch(typeof(SoundMenuHandler), nameof(SoundMenuHandler.StartMenuAudio))]
internal static class AndroidSoundMenuAudioPatch
{
    [HarmonyPostfix]
    private static void Postfix(SoundMenuHandler __instance)
    {
        if (
            AndroidPatchHost.Mode != AndroidPatchMode.Enabled
            || !AndroidSoundtrackPatchGate.IsActive
        )
            return;
        try
        {
            AndroidSoundtrackWindowController.OnMenuAudioStarted(__instance?._soundManager);
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("soundtrack_menu_audio", ex);
        }
    }
}
