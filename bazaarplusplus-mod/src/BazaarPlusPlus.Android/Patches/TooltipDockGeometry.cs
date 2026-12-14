#nullable enable
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Patches;

internal static partial class TooltipPositionPatch
{
    // One buffer for every read: main thread only, and GetWorldCorners overwrites all four.
    private static Il2CppStructArray<Vector3>? _corners;

    /// <summary>
    /// The rect that carries the whole column, or null when no layer can be identified.
    /// </summary>
    /// <remarks>
    /// The deciding rule is not width, it is masking. A node that sits <em>inside</em> a
    /// <see cref="ScrollRect"/> is the scrolled content, so moving it slides the text out of the
    /// viewport while the background frame stays where it was -- exactly what happened while the
    /// dock moved the controller rect. Only a node with no <see cref="ScrollRect"/> above it, and
    /// narrower than the screen, can be the column root. When nothing qualifies the dock does
    /// nothing at all rather than risk tearing the panel apart.
    /// </remarks>
    private static RectTransform? Column(
        CardTooltipController controller,
        Canvas? canvas,
        Dock dock
    )
    {
        var start = controller.rectTransform;
        if (start == null)
            start = controller.TooltipRectTransform;
        if (start == null)
            return null;

        var limit = Screen.width * 0.99f;
        var host = Il2CppTheBazaar.Data.TooltipParentComponent;
        var hostPointer = host != null ? host.transform.Pointer : IntPtr.Zero;

        // The names the controller itself uses for its outermost layers, when they qualify.
        if (
            controller.HasMobileSecondaryTooltipContainer
            && IsColumn(
                controller.MobileSecondaryTooltipContainer,
                start,
                canvas,
                limit,
                hostPointer
            )
            && controller.MobileSecondaryTooltipContainer!.TryCast<RectTransform>() is { } container
        )
            return Reuse(dock, container);
        if (IsColumn(controller.CanvasContentRectTransform, start, canvas, limit, hostPointer))
            return Reuse(dock, controller.CanvasContentRectTransform);
        if (IsColumn(controller.ContentForWorldBounds, start, canvas, limit, hostPointer))
            return Reuse(dock, controller.ContentForWorldBounds);

        // Otherwise the outermost ancestor that is still this column rather than the screen or the
        // tooltip host root, which also holds the other tooltip.
        RectTransform? best = null;
        var current = start;
        while (current != null)
        {
            if (current.Pointer == hostPointer)
                break;
            if (IsColumn(current, start, canvas, limit, hostPointer))
                best = current;
            current = current.parent?.TryCast<RectTransform>();
        }
        if (best != null)
            return Reuse(dock, best);
        return null;
    }

    /// <summary>
    /// True when <paramref name="candidate"/> can be the column root: inside this tooltip, outside
    /// every scroll viewport, active, and narrower than the screen.
    /// </summary>
    private static bool IsColumn(
        Transform? candidate,
        Transform start,
        Canvas? canvas,
        float limit,
        IntPtr hostPointer
    )
    {
        if (candidate == null)
            return false;
        try
        {
            if (!candidate.gameObject.activeInHierarchy)
                return false;
        }
        catch (System.Exception)
        {
            return false;
        }
        try
        {
            // Either the content itself or an ancestor of it: both can be a column root.
            if (candidate.Pointer != start.Pointer && !start.IsChildOf(candidate))
                return false;
        }
        catch (System.Exception)
        {
            return false;
        }
        if (InsideScroll(candidate, hostPointer))
            return false;
        if (!TryScreenRect(candidate, canvas, out var rect))
            return false;
        return rect.width > 0f && rect.width <= limit;
    }

    /// <summary>
    /// True when a scroll view sits above <paramref name="candidate"/> inside this tooltip. Such a
    /// node is scrolled content: its position is recomputed from the viewport, and moving it only
    /// moves what is visible through the mask.
    /// </summary>
    private static bool InsideScroll(Transform candidate, IntPtr hostPointer)
    {
        try
        {
            var current = candidate.parent;
            for (var depth = 0; current != null && depth < 12; depth++)
            {
                if (current.Pointer == hostPointer)
                    return false;
                if (
                    current.TryCast<RectTransform>() is { } rect
                    && rect.GetComponent<ScrollRect>() != null
                )
                    return true;
                current = current.parent;
            }
        }
        catch (System.Exception)
        {
            // An unreadable chain is treated as "not a column" by the caller.
            return true;
        }
        return false;
    }

    /// <summary>Keeps the per-controller state attached to the rect that is actually moving.</summary>
    private static RectTransform Reuse(Dock dock, RectTransform node)
    {
        if (dock.Node == null || dock.Node.Pointer != node.Pointer)
        {
            dock.Node = node;
            dock.HomeKnown = false;
            dock.Left = false;
            dock.Solved = false;
            dock.Retries = 0;
        }
        return node;
    }

    /// <summary>
    /// A layout group recomputes anchoredPosition for its children on every rebuild, which would
    /// overwrite the move one frame later. Excluding the node is only needed when such a group is
    /// actually in charge of it.
    /// </summary>
    private static void IgnoreLayout(RectTransform node)
    {
        try
        {
            var parent = node.parent;
            if (parent == null || parent.GetComponent<LayoutGroup>() == null)
                return;
            var element =
                node.GetComponent<LayoutElement>() ?? node.gameObject.AddComponent<LayoutElement>();
            if (!element.ignoreLayout)
                element.ignoreLayout = true;
        }
        catch (System.Exception)
        {
            // A missing UI module is not worth failing the move over.
        }
    }

    private static Canvas? CanvasOf(CardTooltipController controller)
    {
        var canvas = controller.RootCanvasComponent;
        if (canvas != null)
            return canvas.rootCanvas;
        var own = controller.GetComponentInParent<Canvas>(true);
        return own != null ? own.rootCanvas : null;
    }

    private static Camera? ScreenCamera(Canvas? canvas) =>
        canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay
            ? null
            : canvas.worldCamera;

    internal static bool TryScreenDeltaToLocal(
        RectTransform node,
        Canvas? canvas,
        float dx,
        float dy,
        out Vector3 localDelta
    )
    {
        localDelta = default;
        var parent = node.parent;
        if (parent == null)
            return false;
        var rect = parent.TryCast<RectTransform>();
        if (rect != null)
        {
            var camera = ScreenCamera(canvas);
            var origin = RectTransformUtility.WorldToScreenPoint(camera, node.position);
            if (
                RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rect,
                    origin,
                    camera,
                    out var start
                )
                && RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rect,
                    origin + new Vector2(dx, dy),
                    camera,
                    out var end
                )
            )
            {
                localDelta = new Vector3(end.x - start.x, end.y - start.y, 0f);
                if (float.IsFinite(localDelta.x) && float.IsFinite(localDelta.y))
                    return true;
            }
        }

        var scale = parent.lossyScale;
        if (Mathf.Abs(scale.x) < 1e-5f || (dy != 0f && Mathf.Abs(scale.y) < 1e-5f))
            return false;
        localDelta = new Vector3(dx / scale.x, dy == 0f ? 0f : dy / scale.y, 0f);
        return float.IsFinite(localDelta.x) && float.IsFinite(localDelta.y);
    }

    /// <summary>The root canvas a node draws on, for pixels-per-unit conversion in other patches.</summary>
    internal static Canvas? CanvasOf(Transform node)
    {
        try
        {
            var own = node.GetComponentInParent<Canvas>(true);
            return own != null ? own.rootCanvas : null;
        }
        catch (System.Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The screen rectangle of a transform, in pixels. Shared with the other UI patches so every one
    /// of them measures the screen the same way (and reuses the same corner buffer).
    /// </summary>
    internal static bool TryScreenRect(Transform transform, Canvas? canvas, out Rect bounds)
    {
        bounds = default;
        if (transform == null)
            return false;
        if (transform.TryCast<RectTransform>() is { } rect)
            return TryScreenRect(rect, canvas, out bounds);
        var point = RectTransformUtility.WorldToScreenPoint(
            ScreenCamera(canvas),
            transform.position
        );
        bounds = new Rect(point.x, point.y, 0f, 0f);
        return true;
    }

    private static bool TryScreenRect(RectTransform rect, Canvas? canvas, out Rect bounds)
    {
        bounds = default;
        if (rect == null)
            return false;
        var corners = _corners ??= new Il2CppStructArray<Vector3>(4L);
        rect.GetWorldCorners(corners);
        var screenCamera = ScreenCamera(canvas);
        var min = RectTransformUtility.WorldToScreenPoint(screenCamera, corners[0]);
        var max = RectTransformUtility.WorldToScreenPoint(screenCamera, corners[2]);
        if (max.x - min.x <= 0f || max.y - min.y <= 0f)
            return false;
        bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        return true;
    }
}
