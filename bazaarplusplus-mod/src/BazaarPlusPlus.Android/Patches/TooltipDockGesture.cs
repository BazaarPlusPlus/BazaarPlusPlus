#nullable enable
using BazaarPlusPlus.Mobile.Previews;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;

namespace BazaarPlusPlus.Android.Patches;

internal static partial class TooltipPositionPatch
{
    // How far outside the column's own rect a press still counts as being on the panel, in screen
    // pixels. The frame, the shadow and the padding around the scrolled content all draw beyond it.
    private const float ColumnSlackPixels = 14f;

    private static TooltipTap _tap;

    private static void SampleTap()
    {
        var pointer = UnityEngine.InputSystem.Pointer.current;
        if (pointer == null || (!pointer.press.isPressed && !pointer.press.wasReleasedThisFrame))
            return;
        if (TryPress(out var press))
            _tap.Record(press.x, UnityEngine.Time.unscaledTime);
    }

    /// <summary>
    /// Whether the pointer is on a mirrored column, or null when this column is not mirrored and the
    /// game's own answer therefore still holds.
    /// </summary>
    /// <remarks>
    /// The column is moved after the game placed it, so the game's hover test -- the one that decides
    /// whether a press starts a drag on the panel or dismisses it -- answers for the edge the game
    /// chose, not for where the panel is. On a mirrored column that answer is wrong, and the wrong
    /// "no" is the one the player feels: pressing the panel to scroll it closes the panel instead.
    /// Answering from the live rect is the only measurement that agrees with what is on screen.
    /// </remarks>
    internal static bool? PointerOverDockedColumn(IntPtr controllerPointer)
    {
        try
        {
            if (controllerPointer == IntPtr.Zero)
                return null;
            if (!_docks.TryGetValue(controllerPointer, out var dock) || !IsInteractive(dock))
                return null;
            if (!TryPress(out var pointer))
                return null;
            return HitsColumn(dock.LiveRect, pointer);
        }
        catch (System.Exception)
        {
            // A column torn down mid-frame has no rect to answer with; keep the game's answer.
            return null;
        }
    }

    /// <summary>
    /// Where the player's finger is, in screen pixels -- the stand-in anchor for every placement
    /// the game does not hand a card to.
    /// </summary>
    /// <remarks>
    /// <c>PositionTooltip</c> passes the tapped card, but the card-to-card transition and
    /// <c>LatePositionAdjust</c> reuse the column without one, and the remembered card expires three
    /// seconds after the last placement. With no anchor at all, the auto preset could only ever keep
    /// the panel on the right, which is what "auto never switches" looks like to the player. The
    /// finger is already on the card they pressed and stays there while they read, so it answers the
    /// same question -- does the panel cover what the player is pointing at -- without the game's help.
    /// </remarks>
    private static bool TryPress(out Vector2 position)
    {
        position = default;
        try
        {
            var pointer = UnityEngine.InputSystem.Pointer.current;
            if (pointer == null)
                return false;
            var read = pointer.position.ReadValue();
            // A point outside the screen is a stale or uninitialised device, not a press.
            if (
                float.IsNaN(read.x)
                || float.IsNaN(read.y)
                || read.x <= 0f
                || read.x >= Screen.width
            )
                return false;
            position = read;
            return true;
        }
        catch (System.Exception)
        {
            // No input device yet (the first frames of a scene load): treat it as no anchor.
            return false;
        }
    }

    /// <summary>
    /// True while a finger is physically down anywhere on the screen.
    /// </summary>
    /// <remarks>
    /// The pointer position alone cannot tell a finger resting on the panel from one that has been
    /// lifted there: the Input System keeps reporting the last position after a touch ends. That is
    /// the whole "the panel jumps back to the right after I let go" failure -- the lifted finger is
    /// still a valid position, so it was still used as the anchor, and a finger on the mirrored
    /// left edge always answers "the anchor is on the left, keep the column right".
    /// </remarks>
    private static bool PressHeld()
    {
        try
        {
            var pointer = UnityEngine.InputSystem.Pointer.current;
            if (pointer != null)
                return pointer.press?.isPressed ?? false;
            // No generic pointer on this build: fall back to the primary touch itself.
            var touch = UnityEngine.InputSystem.Touchscreen.current;
            return touch != null && touch.primaryTouch.press.isPressed;
        }
        catch (System.Exception)
        {
            // No input device yet, or one that has no primary button: nothing is being pressed.
            return false;
        }
    }

    private static bool IsInteractive(Dock dock) =>
        dock.Left
        && dock.LiveKnown
        && !dock.Closing
        && dock.Node != null
        && dock.Node.gameObject.activeInHierarchy;

    /// <summary>
    /// True when a screen point counts as being on this column. The live rect is a little too tight
    /// to be the whole truth: the panel's frame, its shadow and the vertical padding around the
    /// content all draw past it, and a finger that lands there is still pressing the panel -- the
    /// difference decides between "starts a scroll drag" and "dismisses the tooltip".
    /// </summary>
    private static bool HitsColumn(in Rect rect, Vector2 point) =>
        point.x >= rect.xMin - ColumnSlackPixels
        && point.x <= rect.xMax + ColumnSlackPixels
        && point.y >= rect.yMin - ColumnSlackPixels
        && point.y <= rect.yMax + ColumnSlackPixels;

    /// <summary>
    /// True while a press is down on a column that the dock has mirrored.
    /// </summary>
    /// <remarks>
    /// The game hides the tooltip on a primary action it considers outside the panel, and it decides
    /// that from the edge it placed the column on. A mirrored column is no longer there, so opening a
    /// scroll or tapping a tag inside it reads as a tap outside and the panel is torn down under the
    /// finger. This is the same question the hover hook answers, exposed for the hide path, which
    /// does not ask <c>IsPointerOverTooltip</c> at all.
    /// </remarks>
    internal static bool PressOnMirroredColumn()
    {
        try
        {
            if (!PressHeld() || !TryPress(out var press))
                return false;
            foreach (var dock in _docks.Values)
            {
                if (IsInteractive(dock) && HitsColumn(dock.LiveRect, press))
                    return true;
            }
        }
        catch (System.Exception)
        {
            // A column torn down mid-frame answers for nothing; the game's own hide goes ahead.
        }
        return false;
    }

    private static bool IsLocked(CardTooltipController controller)
    {
        try
        {
            return controller.isLocked;
        }
        catch (System.Exception)
        {
            // A controller torn down mid-frame has no lock state to read.
            return false;
        }
    }

    /// <summary>
    /// The screen rectangle of the card the panel describes, read from the card's own view.
    /// </summary>
    /// <remarks>
    /// This is the only anchor that keeps up with the game. A long press lifts the card out of the
    /// hand and parks it in the left inspect slot, while the transform handed to
    /// <c>PositionTooltip</c> and the finger still resting on the hand both keep pointing at the
    /// hand. Reading the live card is what lets the rule answer "which side is the card on now"
    /// instead of "which side was it on", and the stale answer is how a mirrored column ended up on
    /// top of the card the player had just picked up.
    /// </remarks>
    /// <remarks>
    /// A view that is switched off is not something the player can be reading, and a hidden view
    /// keeps the rect it was last laid out at. Reporting "no card" lets the game's own anchor and
    /// then the finger answer instead of a stale rectangle.
    /// </remarks>
    private static bool TryCardRect(
        CardTooltipController controller,
        Canvas? canvas,
        out Rect bounds
    )
    {
        bounds = default;
        try
        {
            var card = controller.CurrentCard;
            if (card == null)
                return false;
            var cardController = Il2CppTheBazaar.Data.CardAndSkillLookup?.GetCardController(card);
            if (cardController == null || (UnityEngine.Object)cardController == null)
                return false;
            var rect = cardController.transform.TryCast<RectTransform>();
            if (rect == null || !rect.gameObject.activeInHierarchy)
                return false;
            return TryScreenRect(rect, canvas, out bounds) && !IsParked(bounds);
        }
        catch (System.Exception)
        {
            // The card was torn down between this frame's placement and this read.
            return false;
        }
    }
}
