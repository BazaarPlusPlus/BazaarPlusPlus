#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.GameInterop.Touch;
using TheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal static class DesktopFullRunReplayStudyInput
{
    public static FullRunReplayStudyGuess? Touch(Func<Vector2, bool> overHud)
    {
        var touch = Touchscreen.current?.primaryTouch;
        return touch?.press.wasReleasedThisFrame == true
            ? Read(touch.position.ReadValue(), overHud)
            : null;
    }

    public static FullRunReplayStudyGuess? Click(Func<Vector2, bool> overHud)
    {
        var mouse = Mouse.current;
        return
            mouse?.leftButton.wasPressedThisFrame == true
            && !TouchNativeHud.HasPopup
            && TouchNativeHud.Popups?.HandledInputThisFrame != true
            ? Read(mouse.position.ReadValue(), overHud)
            : null;
    }

    private static FullRunReplayStudyGuess? Read(Vector2 point, Func<Vector2, bool> overHud)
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
                    return new(FullRunReplayStepKind.Reroll, null);
                if (button == exit)
                    return new(FullRunReplayStepKind.ExitState, null);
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
                return FullRunReplayStudyClassifier.Classify(
                    id,
                    DesktopFullRunReplayHost.TryResolveCardName(id),
                    Data.CurrentState?.StateName.ToString(),
                    controller is EncounterController,
                    skill,
                    player != null
                        && card.Owner == player
                        && card.Section is EInventorySection.Hand or EInventorySection.Stash,
                    activeSkill
                );
            }
        }
        catch (Exception)
        { /* The board can disappear while resolving a collider. */
        }
        return null;
    }
}
