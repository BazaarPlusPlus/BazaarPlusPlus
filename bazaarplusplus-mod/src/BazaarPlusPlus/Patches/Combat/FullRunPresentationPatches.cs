#nullable enable
using DG.Tweening;
using HarmonyLib;
using TheBazaar;
using TheBazaar.Game.Cards.Animation;
using TheBazaar.UI.EncounterPicker;
using UnityEngine;
using Controllers = System.Collections.Generic.List<CardController>;
using ERunState = BazaarGameShared.Domain.Runs.ERunState;
using NativeTask = System.Threading.Tasks.Task;

namespace BazaarPlusPlus.Patches.Combat;

// UpdateBarDividers starts a standalone zero-duration fade before appending the fade-in
// to maxHealthSequence. A same-frame reset destroys its Image before DOTween's first tick.
// Finish only that initial write. Nested fades remain owned by the native sequence.
[HarmonyPatch(typeof(HealthBarController), "UpdateBarDividers")]
internal static class FullRunDividerPatch
{
    [HarmonyPrefix]
    private static void Prefix(HealthBarController __instance, out int __state) =>
        __state = BppPatchHost.FullRunReplayActive ? __instance.Dividers.Count : -1;

    [HarmonyPostfix]
    private static void Postfix(HealthBarController __instance, int __state)
    {
        if (__state < 0)
            return;
        var dividers = __instance.Dividers;
        for (var i = __state; i < dividers.Count; i++)
            if (dividers[i] != null)
                DOTween.Kill(dividers[i], true);
    }
}

[HarmonyPatch(typeof(BaseCardRevealAnimationDriver), "Play")]
internal static class FullRunRevealPatch
{
    [HarmonyPrefix]
    internal static bool Prefix(Controllers __0, bool __2, ref NativeTask __result)
    {
        if (!BppPatchHost.FullRunReplayActive || __2 || CanAnimate(__0))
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
                card == null
                || card.GetComponentInChildren<Collider>() is not { } collider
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
internal static class FullRunPickerPatch
{
    // 13176 has Hide and OnPickerIsExiting, but no separate cancellable exit.
    private static readonly System.Reflection.MethodInfo? CancelHide = AccessTools.DeclaredMethod(
        typeof(EncounterPickerMapController),
        "CancelHideToken"
    );
    private static readonly System.Reflection.MethodInfo? CompleteExit = AccessTools.DeclaredMethod(
        typeof(EncounterPickerMapController),
        "CompleteExit"
    );

    [HarmonyPrefix]
    internal static bool Prefix(EncounterPickerMapController __instance)
    {
        if (!BppPatchHost.FullRunReplayActive || __instance.isActiveAndEnabled)
            return true;
        // Combat has already disabled this map. It cannot become active to play its exit.
        __instance.shouldLoop = false;
        CancelHide?.Invoke(__instance, null);
        if (CompleteExit != null)
            CompleteExit.Invoke(__instance, null);
        else
            __instance.OnPickerIsExiting();
        return false;
    }
}

[HarmonyPatch(typeof(RewardController), "PlayDespawnAnimation")]
internal static class FullRunRewardPatch
{
    [HarmonyPostfix]
    private static void Postfix(RewardController __instance, NativeTask __result)
    {
        if (BppPatchHost.FullRunReplayActive && !__result.IsCompleted)
            _ = FinishAsync(__instance, __result);
    }

    private static async Task FinishAsync(RewardController reward, NativeTask pending)
    {
        // Let the native animator and reward loop shut down first. Never signal a
        // pooled controller after its original despawn has already finished.
        await Task.Delay(1000);
        if (BppPatchHost.FullRunReplayActive && !pending.IsCompleted && reward != null)
            reward.OnDespawnComplete("Despawn_Complete");
    }
}

[HarmonyPatch(typeof(BoardStatePresentation), "CleanUp")]
internal static class FullRunCleanupPatch
{
    [HarmonyPostfix]
    private static void Postfix(BoardStatePresentation __instance, NativeTask __result)
    {
        if (BppPatchHost.FullRunReplayActive && !__result.IsCompleted)
            _ = FinishAsync(__instance, __result);
    }

    private static async Task FinishAsync(BoardStatePresentation presentation, NativeTask pending)
    {
        // A replaced visual script can no longer send its Clean Up completion event.
        await Task.Delay(1500);
        if (BppPatchHost.FullRunReplayActive && !pending.IsCompleted && presentation != null)
            presentation.CleanUpComplete();
    }
}

[HarmonyPatch(typeof(BoardManager), "UpdateEncounterVisualization")]
internal static class FullRunEncounterPatch
{
    [HarmonyPrefix]
    private static bool Prefix(BoardManager __instance, ref NativeTask __result)
    {
        if (
            !BppPatchHost.FullRunReplayActive
            || __instance.CurrentState
                is not (ERunState.Encounter or ERunState.Combat or ERunState.Loot)
                && AppState.CurrentState is not ReplayState
            || Data.CurrentEncounterController != null
            || Data.CurrentEncounterId is not { } id
        )
            return true;
        foreach (var card in Data.Entities.Values)
        {
            if (card == null || card.TemplateId != id)
                continue;
            if (
                !__instance.IsEncounterCard(card)
                || Data.CardAndSkillLookup.GetCardController(card) as EncounterController != null
            )
                return true;
            // A transition can run before the selected card is bound. The native repair spawns
            // the missing controller and sets CurrentEncounterController before re-entry.
            if (
                AccessTools
                    .Method(typeof(BoardManager), "EnsureCurrentEncounterPortraitAsync")
                    ?.Invoke(__instance, null)
                is not Task restore
            )
                return true;
            __result = restore;
            return false;
        }
        return true;
    }
}
