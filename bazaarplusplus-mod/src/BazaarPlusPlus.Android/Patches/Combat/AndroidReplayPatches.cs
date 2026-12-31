using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.CombatReplay.Bootstrap;
using BazaarPlusPlus.Android.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar;
using Il2CppTheBazaar.Game.CardFrames;
using Il2CppTheBazaar.UI.EncounterPicker;

namespace BazaarPlusPlus.Android.Patches;

// IL2CPP can inline a method at native call sites, so a successful detour install does not prove
// the hook runs.
internal static class AndroidReplayPatchCounters
{
    private static long _exitHits;
    private static long _exitsHandled;
    private static long _finalizeSkips;
    private static long _readinessTracked;
    private static long _visualSkips;

    public static long ExitHit() => Interlocked.Increment(ref _exitHits);

    public static void ExitHandled() => Interlocked.Increment(ref _exitsHandled);

    public static void FinalizeSkipped() => Interlocked.Increment(ref _finalizeSkips);

    public static void ReadinessTracked() => Interlocked.Increment(ref _readinessTracked);

    public static void VisualSkipped() => Interlocked.Increment(ref _visualSkips);

    public static BppLogField[] Summary() =>
        [
            ("replay_exit_hits", Interlocked.Read(ref _exitHits)),
            ("replay_exits_handled", Interlocked.Read(ref _exitsHandled)),
            ("replay_finalize_skips", Interlocked.Read(ref _finalizeSkips)),
            ("replay_readiness_tracked", Interlocked.Read(ref _readinessTracked)),
            ("replay_visual_skips", Interlocked.Read(ref _visualSkips)),
        ];

    public static bool ManagedReplayActive =>
        AndroidPatchHost.Mode == AndroidPatchMode.Enabled
        && (
            AndroidReplayGuard.IsActive
            || BazaarPlusPlus.Game.FullRunReplay.FullRunReplayGuard.IsActive
        );

    public static bool ReplayActive =>
        AndroidPatchHost.Mode == AndroidPatchMode.Enabled && AndroidReplayGuard.IsActive;
}

[HarmonyPatch(typeof(ReplayState), nameof(ReplayState.Exit))]
internal static class AndroidReplayStateExitPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        AndroidReplayPatchCounters.ExitHit();
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return true;
        try
        {
            if (!AndroidCombatReplayRuntime.TryExitBootstrappedSavedReplayToMenu())
                return true;
            AndroidReplayPatchCounters.ExitHandled();
            return false;
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("replay_exit", exception);
            return true;
        }
    }
}

// The lobby bootstrap would otherwise initialize the replay's run against the live server.
[HarmonyPatch(typeof(StartRunAppState), nameof(StartRunAppState.FinalizeRunInitialization))]
internal static class AndroidReplayFinalizeRunInitializationPatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        if (!AndroidReplayPatchCounters.ManagedReplayActive)
            return true;
        __result = Il2CppSystem.Threading.Tasks.Task.CompletedTask;
        AndroidReplayPatchCounters.FinalizeSkipped();
        return false;
    }
}

// GameplayLoading is unloaded by replay bootstrap. Keep the rest of Awake native.
[HarmonyPatch(
    typeof(Il2CppTheBazaar.SequenceFramework.VisualSequences.TransitionInComponent),
    "WaitForLoadingScreenFade"
)]
internal static class AndroidReplayLoadingScreenFadePatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        if (!AndroidReplayPatchCounters.ManagedReplayActive)
            return true;
        __result = Il2CppSystem.Threading.Tasks.Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(ItemController), nameof(ItemController.Setup))]
internal static class AndroidReplayItemSetupReadinessPatch
{
    [HarmonyPostfix]
    private static void Postfix(Il2CppSystem.Threading.Tasks.Task __result)
    {
        var tasks = AndroidReplayPresentation.Tasks;
        if (!tasks.IsTracking || __result == null)
            return;
        tasks.Track(__result);
        AndroidReplayPatchCounters.ReadinessTracked();
    }
}

[HarmonyPatch(typeof(ReplayState), nameof(ReplayState.SpawnCombatCards), typeof(bool))]
internal static class AndroidReplayBoardSpawnReadinessPatch
{
    [HarmonyPostfix]
    private static void Postfix(Il2CppSystem.Threading.Tasks.Task __result)
    {
        var tasks = AndroidReplayPresentation.Tasks;
        if (!tasks.IsTracking || __result == null)
            return;
        tasks.Track(__result);
        AndroidReplayPatchCounters.ReadinessTracked();
    }
}

[HarmonyPatch(typeof(EncounterPickerMapController), nameof(EncounterPickerMapController.Show))]
internal static class AndroidReplayEncounterPickerShowPatch
{
    [HarmonyPrefix]
    private static bool Prefix(EncounterPickerMapController __instance)
    {
        if (!AndroidReplayPatchCounters.ReplayActive)
            return true;
        AndroidReplayPatchCounters.VisualSkipped();
        AndroidReplayPlaybackUi.HideEncounterPickerOverlays();
        if (__instance != null)
            __instance.gameObject.SetActive(false);
        return false;
    }
}

[HarmonyPatch(
    typeof(InjectedEncounterPickerMapController),
    nameof(InjectedEncounterPickerMapController.PlayEnter)
)]
internal static class AndroidReplayInjectedEncounterPickerPatch
{
    [HarmonyPrefix]
    private static bool Prefix(InjectedEncounterPickerMapController __instance)
    {
        if (!AndroidReplayPatchCounters.ReplayActive)
            return true;
        AndroidReplayPatchCounters.VisualSkipped();
        AndroidReplayPlaybackUi.HideEncounterPickerOverlays();
        if (__instance != null)
            __instance.gameObject.SetActive(false);
        return false;
    }
}

[HarmonyPatch(
    typeof(ClockInjectedEncounterController),
    nameof(ClockInjectedEncounterController.SpawnEncounterPickerVFX)
)]
internal static class AndroidReplayClockEncounterPickerPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        if (!AndroidReplayPatchCounters.ReplayActive)
            return true;
        AndroidReplayPatchCounters.VisualSkipped();
        AndroidReplayPlaybackUi.HideEncounterPickerOverlays();
        return false;
    }
}

[HarmonyPatch(typeof(PriceTagContainer), nameof(PriceTagContainer.PlayPriceChangeVFX))]
internal static class AndroidReplayPriceTagVfxPatch
{
    [HarmonyPrefix]
    internal static bool Prefix()
    {
        if (!AndroidReplayPatchCounters.ManagedReplayActive)
            return true;
        AndroidReplayPatchCounters.VisualSkipped();
        return false;
    }
}

[HarmonyPatch(typeof(Data), nameof(Data.SelectedHero), MethodType.Getter)]
internal static class AndroidReplaySelectedHeroPatch
{
    [HarmonyPrefix]
    internal static bool Prefix(ref EHero __result)
    {
        // CurrentRun takes precedence over menu selection while a live run is paused.
        if (
            AndroidPatchHost.Mode != AndroidPatchMode.Enabled
            || AndroidReplayPlayerHeroOverride.Current is not { } hero
            || hero == EHero.Common
        )
            return true;

        __result = hero;
        return false;
    }
}

// CombatSimHandler also emits CombatStarted during ReplayState. The injected
// replay has already selected and started its warmed track.
[HarmonyPatch(typeof(SoundEventListener), "OnCombatStart")]
internal static class AndroidReplayCombatMusicPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        if (!AndroidReplayPatchCounters.ManagedReplayActive)
            return true;
        AndroidReplayMusic.Session.OnReplayCombatStart();
        return false;
    }
}

// Both board loaders write IsCombatState() after awaiting materials. ReplayState
// returns false, bypassing BoardManager's already-true frame cache.
[HarmonyPatch(typeof(HeroBoardController), nameof(HeroBoardController.SetToCombat))]
internal static class AndroidReplayBoardFramePatch
{
    internal static bool InPvpReplay =>
        AndroidReplayPatchCounters.ManagedReplayActive
        && AppState.CurrentState?.TryCast<ReplayState>() != null
        && Data.SimPvpOpponent != null;

    [HarmonyPrefix]
    internal static void Prefix(ref bool __0)
    {
        if (!__0 && InPvpReplay)
            __0 = true;
    }
}

// Registration alone doesn't apply the cached mode while materials are pending.
[HarmonyPatch(typeof(HeroBoardController), nameof(HeroBoardController.OnEnable))]
internal static class AndroidReplayBoardEnablePatch
{
    [HarmonyPostfix]
    internal static void Postfix(HeroBoardController __instance)
    {
        if (AndroidReplayBoardFramePatch.InPvpReplay && __instance is { WasCollected: false })
            __instance.SetToCombat(true);
    }
}
