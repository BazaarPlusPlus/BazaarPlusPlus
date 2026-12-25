#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Host.Ios;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.Ios;

/// <summary>
/// Optimizes <see cref="SoundManager"/> FMOD bank memory and async loading on the iOS Mono host:
/// <list type="bullet">
///   <item>
///     <description>
///       Tunes <c>_voBankLru</c> from 8 down to 3 on <see cref="SoundManager.Awake"/> so inactive
///       hero/encounter VO banks are evicted instead of accumulating ~40 MB in native FMOD heap.
///     </description>
///   </item>
///   <item>
///     <description>
///       Replaces <see cref="SoundManager.LoadSoundtrack"/>'s eager every-20s full-album preload
///       with a 2-track sliding window (active + next track) and unloads inactive music banks on
///       track switch, soundtrack unload, and board/menu transitions.
///     </description>
///   </item>
///   <item>
///     <description>
///       Redirects <see cref="SoundManager.LoadTutorialVO"/> from synchronous
///       <c>WaitForCompletion()</c> loading to <see cref="SoundManager.LoadBankAsync"/> and fixes
///       <see cref="SoundManager.UnloadTutorialVO"/> so tutorial VO banks actually unload on run end.
///     </description>
///   </item>
/// </list>
/// Every patch gates strictly on <see cref="IosDirectLoginConfig.IsEnabled"/> in
/// <c>[HarmonyPrepare]</c>; Desktop and Android behavior remain 100% unchanged.
/// </summary>
[HarmonyPatch(typeof(SoundManager))]
internal static class IosFmodSoundManagerPatches
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPostfix]
    [HarmonyPatch("Awake")]
    private static void AwakePostfix(SoundManager __instance) =>
        IosFmodBankPolicy.TuneVoBankLru(__instance);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(SoundManager.LoadSoundtrack), typeof(SoundtrackSO))]
    private static bool LoadSoundtrackPrefix(SoundManager __instance, SoundtrackSO BoardSoundtrack)
    {
        IosFmodBankPolicy.StartLoadSoundtrack(__instance, BoardSoundtrack);
        return false;
    }

    [HarmonyPostfix]
    [HarmonyPatch("PlayTrack", typeof(uint))]
    private static void PlayTrackPostfix(SoundManager __instance, uint index) =>
        IosFmodBankPolicy.OnSoundtrackTrackPlayed(__instance, index);

    [HarmonyPostfix]
    [HarmonyPatch(nameof(SoundManager.UnloadSoundTrack))]
    private static void UnloadSoundTrackPostfix(SoundManager __instance) =>
        IosFmodBankPolicy.OnSoundtrackUnloaded(__instance);

    [HarmonyPrefix]
    [HarmonyPatch("LoadTutorialVO")]
    private static bool LoadTutorialVoPrefix(SoundManager __instance)
    {
        IosFmodBankPolicy.StartLoadTutorialVoAsync(__instance);
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch("UnloadTutorialVO")]
    private static bool UnloadTutorialVoPrefix(SoundManager __instance)
    {
        IosFmodBankPolicy.UnloadTutorialVo(__instance);
        return false;
    }
}

/// <summary>
/// Eliminates synchronous <c>Addressables.WaitForCompletion()</c> stalls in
/// <see cref="SoundBankLoader.Start"/> on iOS by routing bank loading through
/// <see cref="SoundManager.LoadBankAsync"/> with lifecycle-safe unload tracking on
/// <see cref="SoundBankLoader.OnDestroy"/>.
/// </summary>
[HarmonyPatch(typeof(SoundBankLoader))]
internal static class IosSoundBankLoaderAsyncPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPrefix]
    [HarmonyPatch("Start")]
    private static bool StartPrefix(SoundBankLoader __instance)
    {
        IosFmodBankPolicy.StartSoundBankLoaderAsync(__instance);
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch("OnDestroy")]
    private static bool OnDestroyPrefix(SoundBankLoader __instance)
    {
        IosFmodBankPolicy.StopSoundBankLoader(__instance);
        return false;
    }
}

/// <summary>
/// Sweeps any residual orphaned gameplay <see cref="Assets.Scripts.Audio.FModBank.EBankType.Music"/>
/// banks when returning to Main Menu audio on iOS so 0 MB of board soundtrack banks remain resident
/// outside a run.
/// </summary>
[HarmonyPatch(typeof(SoundMenuHandler), "StartMenuAudio")]
internal static class IosSoundMenuMusicSweepPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPostfix]
    private static void Postfix(SoundMenuHandler __instance) =>
        IosFmodBankPolicy.OnMenuAudioStarted(__instance?._soundManager);
}
