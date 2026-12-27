#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Ios.Audio;
using HarmonyLib;
using TheBazaar;

namespace BazaarPlusPlus.Patches.Ios;

/// <summary>
/// Intercepts <see cref="SoundManager"/> lifecycle and soundtrack/tutorial VO loading hooks on the
/// iOS Mono host and delegates bank eviction, sliding-window preloading, and async loading to the iOS audio adapters.
/// Every patch gates strictly on <see cref="HostPlatformKey.IsIos"/> in
/// <c>[HarmonyPrepare]</c>; Desktop and Android behavior remain unchanged.
/// </summary>
[HarmonyPatch(typeof(SoundManager))]
internal static class IosFmodSoundManagerPatches
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    [HarmonyPatch("Awake")]
    private static void AwakePostfix(SoundManager __instance) =>
        IosVoBankLruTuner.TuneVoBankLru(__instance);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(SoundManager.LoadSoundtrack), typeof(SoundtrackSO))]
    private static bool LoadSoundtrackPrefix(SoundManager __instance, SoundtrackSO BoardSoundtrack)
    {
        IosSoundtrackWindowController.StartLoadSoundtrack(__instance, BoardSoundtrack);
        return false;
    }

    [HarmonyPostfix]
    [HarmonyPatch("PlayTrack", typeof(uint))]
    private static void PlayTrackPostfix(SoundManager __instance, uint index) =>
        IosSoundtrackWindowController.OnSoundtrackTrackPlayed(__instance, index);

    [HarmonyPostfix]
    [HarmonyPatch(nameof(SoundManager.UnloadSoundTrack))]
    private static void UnloadSoundTrackPostfix(SoundManager __instance) =>
        IosSoundtrackWindowController.OnSoundtrackUnloaded(__instance);

    [HarmonyPrefix]
    [HarmonyPatch("LoadTutorialVO")]
    private static bool LoadTutorialVoPrefix(SoundManager __instance)
    {
        IosTutorialVoLoader.StartLoadTutorialVoAsync(__instance);
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch("UnloadTutorialVO")]
    private static bool UnloadTutorialVoPrefix(SoundManager __instance)
    {
        IosTutorialVoLoader.UnloadTutorialVo(__instance);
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
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    [HarmonyPatch("Start")]
    private static bool StartPrefix(SoundBankLoader __instance)
    {
        IosSoundBankLoaderAdapter.StartSoundBankLoaderAsync(__instance);
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch("OnDestroy")]
    private static bool OnDestroyPrefix(SoundBankLoader __instance)
    {
        IosSoundBankLoaderAdapter.StopSoundBankLoader(__instance);
        return false;
    }
}

/// <summary>
/// Sweeps eligible orphaned gameplay <see cref="Assets.Scripts.Audio.FModBank.EBankType.Music"/>
/// banks on Main Menu audio entry on iOS via <see cref="IosSoundtrackWindowController.OnMenuAudioStarted"/>.
/// </summary>
[HarmonyPatch(typeof(SoundMenuHandler), "StartMenuAudio")]
internal static class IosSoundMenuMusicSweepPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(SoundMenuHandler __instance) =>
        IosSoundtrackWindowController.OnMenuAudioStarted(__instance?._soundManager);
}
