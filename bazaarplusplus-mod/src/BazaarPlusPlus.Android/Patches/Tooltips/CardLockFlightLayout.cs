#nullable enable
using BazaarPlusPlus.Mobile.Previews;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;

namespace BazaarPlusPlus.Android.Patches;

internal static partial class TooltipPositionPatch
{
    private static bool CanFly(Il2Cpp.CardController card) =>
        card.IsCardVisible
        && card.TryCast<Il2Cpp.SkillController>() == null
        && card.TryCast<Il2Cpp.RewardController>() == null;

    // A variant refresh can show the same tooltip again with the pointer on a picker.
    // Hold the original selection while the game still considers the tooltip locked.
    internal static void BeginLock(CardTooltipController controller, out Vector3? originalOffset)
    {
        originalOffset = null;
        try
        {
            if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled || NativeLeftLayout())
                return;
            var dock = DockOf(controller);
            if (!double.IsNaN(dock.LockedX) || controller.IsPositioningSecondaryTooltip)
                return;
            SampleTap();
            var x = TooltipTap.Resolve(dock.OpeningX, _tap.Recent(UnityEngine.Time.unscaledTime));
            if (double.IsNaN(x))
                x = dock.Left ? Screen.width * 0.75 : Screen.width * 0.25;
            dock.LockedX = dock.OpeningX = x;
            ArmSettle();
            if (!_presetKnown && !ReadPreset())
                return;
            var card =
                controller.CurrentCard == null
                    ? null
                    : Il2CppTheBazaar.Data.CardAndSkillLookup?.GetCardController(
                        controller.CurrentCard
                    );
            if (card == null || !CanFly(card))
                return;
            var left = TouchTooltipPosition.DocksLeft(_preset, x, Screen.width);
            // The mobile lock animates a world-space card, not the UI CardLockPosition.
            var offset = controller.mobileLockWorldOffset;
            originalOffset = offset;
            if (left)
                offset.x = Mathf.Abs(offset.x);
            controller.mobileLockWorldOffset = offset;
            _raised = controller;
            _monsterFlight = false;
            dock.FlightStart = UnityEngine.Time.unscaledTime;
            dock.FlightDuration = Mathf.Max(0f, controller.LockAnimationTime);
            dock.FlightOrigin = new Vector3(float.NaN, 0f, 0f);
            dock.FlightLeft = left;
            var camera = Camera.main;
            if (camera != null)
            {
                _monsterFlight =
                    card.TryCast<Il2Cpp.EncounterController>() != null
                    && controller._monsterBoardRenderer != null
                    && controller._monsterBoardRenderer.ShouldShow();
                var root = card.GetTransformToMove() ?? card.transform;
                dock.FlightOrigin = camera.WorldToScreenPoint(root.position);
            }
        }
        catch (System.Exception exception)
        {
            ReportOnce("tooltip_lock_position", exception);
        }
    }

    internal static void EndLock(CardTooltipController controller)
    {
        if (_docks.TryGetValue(controller.Pointer, out var dock))
            dock.LockedX = double.NaN;
        if (_raised?.Pointer == controller.Pointer)
        {
            _raised = null;
            _monsterFlight = false;
        }
    }

    private static void ClearStaleLock(CardTooltipController controller, Dock dock)
    {
        if (
            (!double.IsNaN(dock.LockedX) || _raised?.Pointer == controller.Pointer)
            && !IsLocked(controller)
        )
            EndLock(controller);
    }

    private static CardTooltipController? _raised;
    private static bool _monsterFlight;

    // The native lock computes the destination depth synchronously from this height.
    // Do not rescale the live encounter transform or its return animation.
    internal static float BeginPortraitZoom(CardTooltipController controller)
    {
        if (
            !_monsterFlight
            || _raised?.Pointer != controller.Pointer
            || AndroidPatchHost.Mode != AndroidPatchMode.Enabled
        )
            return 0f;
        var height = controller.mobileLockedScreenHeight;
        if (!(height > 0f))
            return 0f;
        controller.mobileLockedScreenHeight = height * 0.78f;
        return height;
    }

    private static void CenterRaisedCard()
    {
        var controller = _raised;
        if (
            controller == null
            || !_docks.TryGetValue(controller.Pointer, out var dock)
            || dock.Closing
            || !IsLocked(controller)
            || controller.CurrentCard == null
        )
            return;
        var camera = Camera.main;
        var card = Il2CppTheBazaar.Data.CardAndSkillLookup?.GetCardController(
            controller.CurrentCard
        );
        if (camera == null || card == null || !CanFly(card) || !card.gameObject.activeInHierarchy)
            return;
        var transform = card.GetTransformToMove() ?? card.transform;
        var point = camera.WorldToScreenPoint(transform.position);
        if (!(point.z > 0f) || !float.IsFinite(point.x))
            return;
        // Use the full column width even during the native slide-in. Its animated
        // x position is not the edge of the final free area.
        var column = dock.LiveRect;
        if (
            !dock.LiveKnown
            && (dock.Node == null || !TryScreenRect(dock.Node, CanvasOf(controller), out column))
        )
            return;
        var left = dock.FlightLeft;
        var inset = left ? Mathf.Max(dock.Inset, Screen.width * MinLeftMarginFraction) : 0f;
        var center = TouchTooltipPosition.LockCenter(left, Screen.width, column.width, inset);
        if (!double.IsFinite(center))
            return;
        var targetY = Screen.height * 0.5f;
        if (_monsterFlight)
        {
            var portrait = TouchTooltipPosition.MonsterCenter(
                center,
                Screen.width - column.width - inset,
                Screen.height
            );
            center = portrait.X;
            targetY = (float)portrait.Y;
        }
        if (!float.IsFinite(dock.FlightOrigin.x))
            dock.FlightOrigin = point;
        var elapsed = UnityEngine.Time.unscaledTime - dock.FlightStart;
        var x = (float)
            TouchTooltipPosition.FlightPosition(
                dock.FlightOrigin.x,
                center,
                elapsed,
                dock.FlightDuration
            );
        // Both axes share one screen-space progress; preserve the native depth and scale.
        var y = (float)
            TouchTooltipPosition.FlightPosition(
                dock.FlightOrigin.y,
                targetY,
                elapsed,
                dock.FlightDuration
            );
        if (Mathf.Abs(point.x - x) > 0.1f || Mathf.Abs(point.y - y) > 0.1f)
            transform.position = camera.ScreenToWorldPoint(new Vector3(x, y, point.z));
    }
}
