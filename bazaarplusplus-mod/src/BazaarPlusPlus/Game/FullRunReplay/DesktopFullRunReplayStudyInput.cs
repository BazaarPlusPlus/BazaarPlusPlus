#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Mobile.FullRunReplay;
using TheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayStudyInput : IStudyTouchInput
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
        var touch = Touchscreen.current?.primaryTouch;
        if (touch == null)
        {
            Cancel();
            return default;
        }
        return Update(touch.press, touch.position.ReadValue(), overHud, playerBoardTopY, zh);
    }

    public StudyPointerOutcome UpdateMouse(
        Func<Vector2, bool> overHud,
        float? playerBoardTopY,
        bool zh
    )
    {
        var mouse = Mouse.current;
        if (
            mouse == null
            || TouchNativeHud.HasPopup
            || TouchNativeHud.Popups?.HandledInputThisFrame == true
        )
        {
            Cancel();
            return default;
        }
        return Update(mouse.leftButton, mouse.position.ReadValue(), overHud, playerBoardTopY, zh);
    }

    private StudyPointerOutcome Update(
        UnityEngine.InputSystem.Controls.ButtonControl press,
        Vector2 point,
        Func<Vector2, bool> overHud,
        float? playerBoardTopY,
        bool zh
    ) =>
        !press.wasPressedThisFrame && !tracker.HasTarget
            ? default
            : tracker.Update(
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

    private static StudyDragZoneProbe Probe(Vector2 point)
    {
        try
        {
            var camera = Camera.main;
            if (camera == null)
                return default;
            var hits = Physics.RaycastAll(camera.ScreenPointToRay(point));
            bool pedestal = false,
                sell = false,
                storage = false;
            foreach (var hit in hits)
            {
                var collider = hit.collider;
                if (collider == null)
                    continue;
                pedestal |=
                    !Data.IsStorageOpen
                    && collider.GetComponentInParent<PedestalDropArea>() != null;
                sell |= collider.GetComponentInParent<SellzoneSocketController>() != null;
                storage |= collider.GetComponentInParent<StorageToy>() != null;
            }
            return new(pedestal, sell, storage);
        }
        catch (Exception)
        {
            return default;
        }
    }

    private static StudyPointerTarget? Read(Vector2 point, Func<Vector2, bool> overHud)
    {
        try
        {
            if (overHud(point) || Camera.main == null)
                return null;
            var hits = Physics.RaycastAll(Camera.main.ScreenPointToRay(point));
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            var adapter = DesktopFullRunReplayHighlightAdapter.Instance;
            var reroll = adapter.ResolveReroll();
            var exit = adapter.ResolveExit();
            foreach (var hit in hits)
            {
                if (hit.collider == null)
                    continue;
                var button = hit.collider.GetComponentInParent<BoardButton>();
                if (button == null)
                    continue;
                if (button == reroll)
                    return new(
                        StudyCardOrigin.ClickTarget,
                        new(FullRunReplayStepKind.Reroll, null),
                        null
                    );
                if (button == exit)
                    return new(
                        StudyCardOrigin.ClickTarget,
                        new(FullRunReplayStepKind.ExitState, null),
                        null
                    );
            }
            foreach (var hit in hits)
            {
                if (hit.collider == null)
                    continue;
                var controller = hit.collider.GetComponentInParent<CardController>();
                if (
                    controller == null
                    || !controller.isActiveAndEnabled
                    || controller.CardData is not { } card
                )
                    continue;
                var player = Data.Run?.Player;
                var id = card.InstanceId.Value;
                var skill = controller is SkillController;
                var activeSkill =
                    skill && player?.Skills?.Any(s => s.InstanceId.Value == id) == true;
                if (controller is not (SkillController or EncounterController or ItemController))
                    continue;
                return FullRunReplayStudyClassifier.ClassifyTarget(
                    id,
                    DesktopFullRunReplayHost.TryResolveCardName(id),
                    Data.CurrentState?.StateName.ToString(),
                    controller is EncounterController,
                    skill,
                    player != null
                        && card.Owner == player
                        && card.Section is EInventorySection.Hand or EInventorySection.Stash,
                    activeSkill,
                    card.Section == EInventorySection.Stash
                );
            }
        }
        catch (Exception)
        { /* The board can disappear while resolving a collider. */
        }
        return null;
    }
}
