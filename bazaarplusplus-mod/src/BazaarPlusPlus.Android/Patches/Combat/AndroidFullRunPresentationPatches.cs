using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.FullRunReplay;
using HarmonyLib;
using Il2Cpp;
using Il2CppDG.Tweening;
using Il2CppTheBazaar;
using Il2CppTheBazaar.Game.Cards.Animation;
using Il2CppTheBazaar.UI.EncounterPicker;
using UnityEngine;
using Controllers = Il2CppSystem.Collections.Generic.List<Il2Cpp.CardController>;
using ERunState = Il2CppBazaarGameShared.Domain.Runs.ERunState;
using NativeTask = Il2CppSystem.Threading.Tasks.Task;

namespace BazaarPlusPlus.Android.Patches;

internal static class AndroidFullRunPresentation
{
    internal static bool Active =>
        AndroidPatchHost.Mode == AndroidPatchMode.Enabled && FullRunReplayGuard.IsActive;
}

// UpdateBarDividers starts a standalone zero-duration fade before appending the fade-in
// to maxHealthSequence. A same-frame reset destroys its Image before DOTween's first tick.
// Finish only that initial write. Nested fades remain owned by the native sequence.
[HarmonyPatch(typeof(HealthBarController), "UpdateBarDividers")]
internal static class AndroidFullRunDividerPatch
{
    [HarmonyPrefix]
    private static void Prefix(HealthBarController __instance, out int __state) =>
        __state = AndroidFullRunPresentation.Active ? __instance.Dividers.Count : -1;

    [HarmonyPostfix]
    private static void Postfix(HealthBarController __instance, int __state)
    {
        if (__state < 0)
            return;
        var dividers = __instance.Dividers;
        for (var i = __state; i < dividers.Count; i++)
            if (dividers[i] is { WasCollected: false } divider && divider != null)
                DOTween.Kill(divider, true);
    }
}

[HarmonyPatch(typeof(BaseCardRevealAnimationDriver), "Play")]
internal static class AndroidFullRunRevealPatch
{
    [HarmonyPrefix]
    internal static bool Prefix(Controllers __0, bool __2, ref NativeTask __result)
    {
        if (!AndroidFullRunPresentation.Active || __2 || CanAnimate(__0))
            return true;
        // The board controller's finally still turns the cards face-up. Return before
        // Play detaches animators, raises art layers or allocates an empty PlayableGraph.
        __result = NativeTask.CompletedTask;
        return false;
    }

    internal static bool CanAnimate(Controllers cards)
    {
        Bounds bounds = default;
        for (var i = 0; i < cards.Count; i++)
        {
            // Match GetCardBounds, including its choice of the first active child.
            var card = cards[i];
            if (
                card is not { WasCollected: false }
                || card == null
                || card.GetComponentInChildren<Collider>() is not { WasCollected: false } collider
                || collider == null
            )
                return false;
            if (i == 0)
                bounds = collider.bounds;
            else
                bounds.Encapsulate(collider.bounds);
        }
        var size = bounds.size;
        return (size.x > 0 ? 1 : 0) + (size.y > 0 ? 1 : 0) + (size.z > 0 ? 1 : 0) >= 2;
    }
}

[HarmonyPatch(typeof(EncounterPickerMapController), "Hide")]
internal static class AndroidFullRunPickerPatch
{
    [HarmonyPrefix]
    internal static bool Prefix(EncounterPickerMapController __instance)
    {
        if (!AndroidFullRunPresentation.Active || __instance.isActiveAndEnabled)
            return true;
        // Combat has already disabled this map. It cannot become active to play its exit.
        __instance.shouldLoop = false;
        __instance.CancelHideToken();
        __instance.CompleteExit();
        return false;
    }
}

[HarmonyPatch(typeof(RewardController), "PlayDespawnAnimation")]
internal static class AndroidFullRunRewardPatch
{
    [HarmonyPostfix]
    private static void Postfix(RewardController __instance, NativeTask __result)
    {
        if (
            AndroidFullRunPresentation.Active
            && __result is { WasCollected: false, IsCompleted: false }
        )
        {
            using var scope = AndroidMainThread.Host.Enter();
            _ = FinishAsync(__instance, __result);
        }
    }

    private static Task FinishAsync(RewardController target, NativeTask pending) =>
        FullRunBoardPresentation.FinishAsync(
            () => AndroidMainThread.Host.DelayAsync(TimeSpan.FromMilliseconds(1000)),
            () =>
                AndroidFullRunPresentation.Active
                && pending is { WasCollected: false, IsCompleted: false }
                && target is { WasCollected: false }
                && target != null,
            () => target.OnDespawnComplete("Despawn_Complete")
        );
}

[HarmonyPatch(typeof(BoardStatePresentation), "CleanUp")]
internal static class AndroidFullRunCleanupPatch
{
    [HarmonyPostfix]
    private static void Postfix(BoardStatePresentation __instance, NativeTask __result)
    {
        if (
            AndroidFullRunPresentation.Active
            && __result is { WasCollected: false, IsCompleted: false }
        )
        {
            using var scope = AndroidMainThread.Host.Enter();
            _ = FinishAsync(__instance, __result);
        }
    }

    private static Task FinishAsync(BoardStatePresentation target, NativeTask pending) =>
        FullRunBoardPresentation.FinishAsync(
            () => AndroidMainThread.Host.DelayAsync(TimeSpan.FromMilliseconds(1500)),
            () =>
                AndroidFullRunPresentation.Active
                && pending is { WasCollected: false, IsCompleted: false }
                && target is { WasCollected: false }
                && target != null,
            () => target.CleanUpComplete()
        );
}

[HarmonyPatch(typeof(BoardManager), "UpdateEncounterVisualization")]
internal static class AndroidFullRunEncounterPatch
{
    [HarmonyPrefix]
    private static bool Prefix(BoardManager __instance, ref NativeTask __result)
    {
        if (
            !AndroidFullRunPresentation.Active
            || __instance is not { WasCollected: false }
            || __instance == null
            || Data.CardAndSkillLookup is not { WasCollected: false }
            || __instance.CurrentState
                is not (ERunState.Encounter or ERunState.Combat or ERunState.Loot)
                && AppState.CurrentState?.TryCast<ReplayState>() == null
            || (
                Data.CurrentEncounterController is { WasCollected: false } encounter
                && encounter != null
            )
            || AndroidGameIds.Unboxed(() => Data.CurrentEncounterId) is not { } id
        )
            return true;
        foreach (var card in Data.Entities.Values)
        {
            if (card is not { WasCollected: false } || card.TemplateId.ToString() != id.ToString())
                continue;
            if (
                !__instance.IsEncounterCard(card)
                || Data.CardAndSkillLookup.GetCardController(card)?.TryCast<EncounterController>()
                    != null
            )
                return true;
            // A transition can run before the selected card is bound. The native repair spawns
            // the missing controller and sets CurrentEncounterController before re-entry.
            __result = __instance.EnsureCurrentEncounterPortraitAsync();
            return false;
        }
        return true;
    }
}
