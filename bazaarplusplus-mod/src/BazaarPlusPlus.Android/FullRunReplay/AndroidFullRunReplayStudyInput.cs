using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Mobile.FullRunReplay;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayStudyInput : IStudyTouchInput
{
    private readonly FullRunReplayStudyDragTracker tracker = new();
    public bool IsDragging => tracker.IsDragging;

    public void Cancel() => tracker.Cancel();

    public StudyPointerOutcome UpdateTouch(
        Func<Vector2, bool> overHud,
        float? playerBoardTopY,
        bool zh
    )
    {
        try
        {
            if (
                Touchscreen.current is { WasCollected: false } screen
                && screen.primaryTouch is { WasCollected: false } touch
                && touch.press is { WasCollected: false } press
                && touch.position is { WasCollected: false } position
            )
            {
                if (!press.wasPressedThisFrame && !tracker.HasTarget)
                    return default;
                var point = position.ReadValue();
                return tracker.Update(
                    press.wasPressedThisFrame,
                    press.isPressed,
                    press.wasReleasedThisFrame,
                    point.x,
                    point.y,
                    Screen.height,
                    playerBoardTopY,
                    zh,
                    () => Read(point, overHud),
                    () => Probe(point)
                );
            }
        }
        catch (Exception)
        { /* The touch device or board was collected mid-gesture. */
        }
        Cancel();
        return default;
    }

    private static bool Alive(UnityEngine.Object? value) =>
        value is { WasCollected: false } && value != null;

    private static StudyDragZoneProbe Probe(Vector2 point)
    {
        if (Camera.main is not { WasCollected: false } camera || camera == null)
            return default;
        var hits = Physics.RaycastAll(camera.ScreenPointToRay(point));
        if (hits is not { WasCollected: false })
            return default;
        bool pedestal = false,
            sell = false,
            storage = false;
        foreach (var hit in hits)
        {
            if (hit.collider is not { WasCollected: false } collider || collider == null)
                continue;
            pedestal |=
                !Data.IsStorageOpen && Alive(collider.GetComponentInParent<PedestalDropArea>());
            sell |= Alive(collider.GetComponentInParent<SellzoneSocketController>());
            storage |= Alive(collider.GetComponentInParent<StorageToy>());
        }
        return new(pedestal, sell, storage);
    }

    private static StudyPointerTarget? Read(Vector2 point, Func<Vector2, bool> overHud)
    {
        try
        {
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
                return new(StudyCardOrigin.ClickTarget, new(kind, null), null);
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
            var section = AndroidGameIds.Unboxed(() => card.Section);
            return FullRunReplayStudyClassifier.ClassifyTarget(
                id,
                AndroidFullRunReplayHost.TryResolveCardName(id),
                state.StateName.ToString(),
                encounter,
                skill,
                card.Owner is { WasCollected: false } owner
                    && owner.Pointer == player.Pointer
                    && section is EInventorySection.Hand or EInventorySection.Stash,
                activeSkill,
                section == EInventorySection.Stash
            );
        }
        catch (Exception)
        { /* A collected board or input device is no longer a candidate. */
        }
        return null;
    }
}
