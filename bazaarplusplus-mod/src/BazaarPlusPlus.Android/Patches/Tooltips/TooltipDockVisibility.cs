#nullable enable
using BazaarPlusPlus.Mobile.Previews;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;

namespace BazaarPlusPlus.Android.Patches;

internal static partial class TooltipPositionPatch
{
    // The mobile tween can move the Scroll View after LateUpdate. Correct it before
    // layout builds the meshes, and again if the layout itself moved the column.
    private static Canvas.WillRenderCanvases? _beforeRender;
    private static Canvas.WillRenderCanvases? _checkClock;
    private static CardTooltipController? _guarded;

    private static void BeforeRender()
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled || _guarded is null || _docking)
            return;
        try
        {
            var controller = _guarded;
            if (
                controller == null
                || !_docks.TryGetValue(controller.Pointer, out var dock)
                || (
                    !dock.Closing
                    && !TouchTooltipPosition.DocksLeft(_preset, dock.OpeningX, Screen.width)
                )
            )
            {
                _guarded = null;
                return;
            }
            var node = dock.Node;
            if (node == null || !node.gameObject.activeInHierarchy)
                return;
            var canvas = CanvasOf(controller);
            if (
                !TryScreenRect(node, canvas, out var rect)
                || IsParked(rect)
                || rect.center.x <= Screen.width * 0.5f
            )
                return;
            if (dock.Closing && !dock.Left)
                return;
            Apply(controller, TooltipDockDetours.Anchor);
        }
        catch (System.Exception exception)
        {
            _guarded = null;
            ReportOnce("tooltip_position_render", exception);
        }
    }

    // The native column parks at Screen.width, not beyond the protruding clock.
    // Keep the clock in layout and gate only its drawing, including on the exit frame.
    private static Dock? _clockDock;

    private static void WatchClock(CardTooltipController controller, Dock dock)
    {
        if (_clockDock != dock && _clockDock?.ClockGate != null)
            _clockDock.ClockGate.alpha = 1f;
        _clockDock = null;
        var clock = controller.cooldownClock;
        if (clock == null || clock.transform.TryCast<RectTransform>() is not { } rect)
            return;
        if (dock.Clock == null || dock.Clock.Pointer != rect.Pointer || dock.ClockGate == null)
        {
            if (dock.ClockGate != null)
                dock.ClockGate.alpha = 1f;
            dock.ClockGate =
                rect.gameObject.GetComponent<CanvasGroup>()
                ?? rect.gameObject.AddComponent<CanvasGroup>();
            dock.Clock = rect;
        }
        _clockDock = dock;
    }

    private static void RestoreClock(Dock? dock)
    {
        try
        {
            if (dock?.ClockGate != null)
                dock.ClockGate.alpha = 1f;
        }
        catch (System.Exception)
        {
            // Unity may have destroyed the gate during a scene change.
        }
    }

    private static void ReleaseGuard()
    {
        _guarded = null;
        RestoreClock(_clockDock);
        _clockDock = null;
    }

    private static void CheckClock()
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        var dock = _clockDock;
        try
        {
            if (dock == null || dock.ClockGate == null)
                return;
            var visible = true;
            if (dock.Node != null && dock.Clock != null && dock.Clock.gameObject.activeInHierarchy)
            {
                var canvas = CanvasOf(dock.Node);
                if (
                    TryScreenRect(dock.Node, canvas, out var column)
                    && TryScreenRect(dock.Clock, canvas, out var clock)
                )
                {
                    visible =
                        !IsParked(column)
                        && TouchTooltipPosition.ClockReady(
                            dock.Left || (!dock.Closing && _guarded != null),
                            column.center.x,
                            clock.xMin,
                            clock.xMax,
                            Screen.width
                        );
                }
            }
            var alpha = visible ? 1f : 0f;
            if (dock.ClockGate.alpha != alpha)
                dock.ClockGate.alpha = alpha;
        }
        catch (System.Exception exception)
        {
            _clockDock = null;
            RestoreClock(dock);
            ReportOnce("tooltip_clock", exception);
        }
    }
}
