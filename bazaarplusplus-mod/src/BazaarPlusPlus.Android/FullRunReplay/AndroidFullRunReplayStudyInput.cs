using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.FullRunReplay;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal static class AndroidFullRunReplayStudyInput
{
    public static FullRunReplayStudyGuess? Touch(Func<Vector2, bool> overHud)
    {
        try
        {
            if (
                Touchscreen.current is not { WasCollected: false } screen
                || screen.primaryTouch is not { WasCollected: false } touch
                || touch.press is not { WasCollected: false, wasReleasedThisFrame: true }
                || touch.position is not { WasCollected: false } position
            )
                return null;
            var point = position.ReadValue();
            if (
                overHud(point)
                || Camera.main is not { WasCollected: false } camera
                || camera == null
            )
                return null;
            var hits = Physics.RaycastAll(camera.ScreenPointToRay(point));
            if (hits is not { WasCollected: false })
                return null;
            var adapter = AndroidFullRunReplayHighlightAdapter.Instance;
            var reroll = adapter.ResolveReroll();
            var exit = adapter.ResolveExit();
            FullRunReplayStepKind? buttonKind = null;
            var buttonDistance = float.PositiveInfinity;
            CardController? nearest = null;
            var distance = float.PositiveInfinity;
            foreach (var hit in hits)
            {
                if (
                    hit.distance >= buttonDistance
                    || hit.collider is not { WasCollected: false } collider
                    || collider == null
                )
                    continue;
                if (
                    collider.GetComponentInParent<BoardButton>() is { WasCollected: false } button
                    && button != null
                )
                {
                    if (button == reroll || button == exit)
                    {
                        buttonKind =
                            button == reroll
                                ? FullRunReplayStepKind.Reroll
                                : FullRunReplayStepKind.ExitState;
                        buttonDistance = hit.distance;
                    }
                    continue;
                }
                if (buttonKind != null || hit.distance >= distance)
                    continue;
                var controller = collider.GetComponentInParent<CardController>();
                if (
                    !adapter.IsCardAlive(controller)
                    || !controller.isActiveAndEnabled
                    || controller.CardData is not { WasCollected: false }
                )
                    continue;
                distance = hit.distance;
                nearest = controller;
            }
            if (buttonKind is { } kind)
                return new(kind, null);
            if (
                nearest is not { WasCollected: false }
                || nearest.CardData is not { WasCollected: false } card
                || Data.Run is not { WasCollected: false } run
                || run.Player is not { WasCollected: false } player
                || Data.CurrentState is not { WasCollected: false } state
            )
                return null;
            var id = card.InstanceId.ToString();
            var skill = nearest.TryCast<SkillController>() is { WasCollected: false };
            var activeSkill = false;
            if (skill && player.Skills is { WasCollected: false } skills)
                foreach (var owned in skills)
                    if (owned is { WasCollected: false } && owned.InstanceId.ToString() == id)
                    {
                        activeSkill = true;
                        break;
                    }
            var encounter = nearest.TryCast<EncounterController>() is { WasCollected: false };
            if (
                !skill
                && !encounter
                && nearest.TryCast<ItemController>() is not { WasCollected: false }
            )
                return null;
            return FullRunReplayStudyClassifier.Classify(
                id,
                AndroidFullRunReplayHost.TryResolveCardName(id),
                state.StateName.ToString(),
                encounter,
                skill,
                card.Owner is { WasCollected: false } owner
                    && owner.Pointer == player.Pointer
                    && AndroidGameIds.Unboxed(() => card.Section)
                        is EInventorySection.Hand
                            or EInventorySection.Stash,
                activeSkill
            );
        }
        catch (Exception)
        { /* A collected board or input device is no longer a candidate. */
        }
        return null;
    }
}
