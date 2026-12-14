#nullable enable
using BazaarPlusPlus.Mobile.Previews;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Patches;

/// <summary>
/// Rebalances the monster ("野怪") detail view once the detail column is mirrored to the left edge.
/// </summary>
internal static class MonsterDetailLayout
{
    private const float MinUsefulPixels = 1f;

    /// <summary>
    /// How long the docked detail may go missing before the layout is restored. The tooltip animates
    /// and the controller re-links its board across a long press, so a single frame (or a couple of
    /// scans) where FindDockedLeft comes up empty is normal. Restoring on that instant was the
    /// "board flashes back to its old place for a frame" the player saw; only a persistent miss means
    /// the detail actually closed.
    /// </summary>
    private const float RestoreGraceSeconds = 0.6f;

    /// <summary>Clear space left between the board's left edge and the detail column's right edge.</summary>
    private const float ColumnClearGapPixels = 12f;

    private sealed class Tracked
    {
        public RectTransform Node = null!;
        public MonsterBoardShift Shift;
    }

    private static readonly Dictionary<IntPtr, Tracked> Boards = new();
    internal static bool HasChanges => Boards.Count != 0;

    // The right-hand encounter board occupies the clock's corner. Check the live board,
    // not the saved offsets: those survive a close for the animation grace period.
    internal static bool CoversClock()
    {
        if (!TooltipPositionPatch.AnyDockedLeft())
            return false;
        var host = Il2CppTheBazaar.Data.TooltipParentComponent;
        return host != null
            && (
                Visible(host.CardTooltipController) || Visible(host.SecondaryCardTooltipController)
            );

        static bool Visible(CardTooltipController? controller)
        {
            var board = controller != null ? controller._monsterBoardTooltip : null;
            return board != null && board.gameObject.activeInHierarchy;
        }
    }

    private static int _errorReports;
    private static float _lastDockedAt;

    /// <summary>
    /// Called from the tooltip late pass: after the game has laid the column out for this frame.
    /// </summary>
    public static void Tick()
    {
        try
        {
            var now = Time.unscaledTime;

            // No throttle: the move must land on the very first frame and hold through the game's
            // open animation. A throttled scan lets the game's per-frame re-layout drag the content
            // back between scans, which reads as a slide from the old spot to the new one. Running
            // every frame pins the content to the solved position, so it appears already there; the
            // early-out below is O(1) host-field reads, so per-frame stays cheap.
            if (!FindDockedLeft(out _, out var column, out var board))
            {
                // A one- or two-frame miss while the tooltip animates is not a close: hold the layout
                // and only restore once the detail has stayed gone for the grace window.
                if (now - _lastDockedAt > RestoreGraceSeconds)
                    RestoreAll();
                return;
            }

            _lastDockedAt = now;
            ApplyBoard(board, column);
        }
        catch (System.Exception exception)
        {
            if (System.Threading.Interlocked.Increment(ref _errorReports) <= 5)
                AndroidPatchHost.ReportProbeError("monster_detail_layout", exception);
        }
    }

    /// <summary>Undo only our own horizontal displacement.</summary>
    public static void RestoreAll()
    {
        if (Boards.Count == 0)
            return;
        Restore(Boards);
    }

    private static void Restore(Dictionary<IntPtr, Tracked> tracked)
    {
        foreach (var state in tracked.Values)
        {
            try
            {
                if (state.Node == null)
                    continue;
                var current = state.Node.localPosition;
                if (!state.Shift.Owns(current.x))
                    continue;
                current.x = state.Shift.HomeX;
                state.Node.localPosition = current;
            }
            catch (System.Exception)
            {
                // A node destroyed with its tooltip has nothing left to restore.
            }
        }
        tracked.Clear();
    }

    /// <summary>
    /// Finds the open monster detail while it is drawn on the left half of the screen.
    /// </summary>
    /// <remarks>
    /// The dock's own bookkeeping is deliberately not consulted: what matters here is where the
    /// column actually is this frame, because the game re-places the tooltip on a long press.
    /// </remarks>
    private static bool FindDockedLeft(
        out CardTooltipController? controller,
        out Rect column,
        out MonsterBoardTooltip board
    )
    {
        controller = null;
        column = default;
        board = null!;
        var screenWidth = (float)Screen.width;

        // The roster only rebalances while a detail column is actually docked on the left. The
        // board's own content is natively laid out on the left half even when the column is on the
        // right (or parked off-screen while loading), so scanning for "a board on the left half"
        // alone would shift it every frame for no reason -- the "roster jumps right while the info
        // bar is not on the left" misalignment. The tooltip dock is the one true source of that.
        if (!TooltipPositionPatch.AnyDockedLeft())
            return false;

        // Route one: the controller that owns a column on the left half, and the board it names.
        foreach (var candidate in Controllers())
        {
            try
            {
                var rect = candidate != null ? candidate.rectTransform : null;
                if (rect == null || !rect.gameObject.activeInHierarchy)
                    continue;
                var canvas = TooltipPositionPatch.CanvasOf(rect.transform);
                if (!TooltipPositionPatch.TryScreenRect(rect, canvas, out var bounds))
                    continue;
                // A column fills a side of the screen; a tooltip anchored on the board does not.
                if (bounds.width < screenWidth * 0.2f || bounds.width > screenWidth * 0.99f)
                    continue;
                if (bounds.center.x >= screenWidth * 0.5f)
                    continue;
                var owned = candidate!._monsterBoardTooltip;
                if (owned == null || !owned.gameObject.activeInHierarchy)
                    continue;
                controller = candidate;
                column = bounds;
                board = owned;
                return true;
            }
            catch (System.Exception)
            {
                // A controller torn down between frames is simply not the open one.
            }
        }

        // Route two: no controller matched, but a monster board is drawn on the left half. Its own
        // parent is the column it has to fit, so the growth and the border correction still measure
        // against something real instead of a guessed screen fraction.
        foreach (var candidate in BoardsInScene())
        {
            try
            {
                var node = candidate.transform.TryCast<RectTransform>();
                if (node == null || !node.gameObject.activeInHierarchy)
                    continue;
                var canvas = TooltipPositionPatch.CanvasOf(node);
                if (!TooltipPositionPatch.TryScreenRect(node, canvas, out var bounds))
                    continue;
                // The board is full-screen, so its centre is always at (or past) the midline and a
                // centre test would never match it once it has been nudged right. Its left edge is
                // what places the content on the mirrored side, so that edge is the test.
                if (bounds.xMin >= screenWidth * 0.5f)
                    continue;
                if (bounds.width < screenWidth * 0.05f)
                    continue;
                column = ColumnOf(node, bounds);
                board = candidate;
                return true;
            }
            catch (System.Exception)
            {
                // A board torn down between frames is not the open one.
            }
        }
        return false;
    }

    /// <summary>The rect the board has to fit, measured from its parent when that parent is bigger.</summary>
    private static Rect ColumnOf(RectTransform node, Rect board)
    {
        try
        {
            var parent = node.parent;
            var rect = parent != null ? parent.TryCast<RectTransform>() : null;
            if (rect != null)
            {
                var canvas = TooltipPositionPatch.CanvasOf(rect.transform);
                if (
                    TooltipPositionPatch.TryScreenRect(rect, canvas, out var bounds)
                    && bounds.width > board.width
                    && bounds.width <= Screen.width * 0.99f
                )
                    return bounds;
            }
        }
        catch (System.Exception)
        {
            // An unreadable parent falls through to the screen-fraction column.
        }
        return new Rect(0f, 0f, Screen.width * 0.45f, Screen.height);
    }

    private static IReadOnlyList<CardTooltipController> Controllers() =>
        TooltipSceneRegistry.Controllers();

    private static readonly List<MonsterBoardTooltip> _boards = new(2);

    /// <summary>
    /// The monster boards owned by the host's columns. A board lives on its owning controller, so
    /// reading it off the host is O(1) and is exactly the set the old scene scan would have found.
    /// </summary>
    private static IReadOnlyList<MonsterBoardTooltip> BoardsInScene()
    {
        _boards.Clear();
        try
        {
            var host = Il2CppTheBazaar.Data.TooltipParentComponent;
            if (host != null)
            {
                CollectBoard(host.CardTooltipController);
                CollectBoard(host.SecondaryCardTooltipController);
            }
        }
        catch (System.Exception)
        {
            // Same as above: no host, no boards, no scan.
        }
        return _boards;
    }

    private static void CollectBoard(CardTooltipController? controller)
    {
        var board = controller?._monsterBoardTooltip;
        if (board != null && !_boards.Contains(board))
            _boards.Add(board);
    }

    private static void ApplyBoard(MonsterBoardTooltip board, Rect column)
    {
        var boardNode = board.transform.TryCast<RectTransform>();
        if (boardNode == null)
        {
            return;
        }
        var canvas = TooltipPositionPatch.CanvasOf(boardNode.transform);
        // The board root is full-screen (its own edge is off-screen and its anchors stretch it), so
        // moving it never moves the art inside. The content the player sees (portrait + sockets +
        // health) hangs under a single "MainSize" node; move that instead, so the whole monster view
        // comes along.
        var content = ContentRoot(board, boardNode);
        if (content == null)
        {
            return;
        }

        // A full-screen root does not move with MainSize. Using its edge during loading
        // would add the same displacement every frame until the sockets appear.
        var contentMinX = ContentMinX(board, canvas);
        var delta = column.xMax + ColumnClearGapPixels - contentMinX;
        if (float.IsFinite(delta) && Mathf.Abs(delta) > MinUsefulPixels)
            ShiftBy(content, canvas, delta);
    }

    /// <summary>
    /// The leftmost screen edge of the content the player calls the "阵容": the sockets and the
    /// carpet they sit on. The board root itself is full-screen and its edge is off-screen, so the
    /// shift must be solved against this content, not the root.
    /// </summary>
    private static float ContentMinX(MonsterBoardTooltip board, Canvas? canvas)
    {
        // The board root is full-screen with an off-screen left edge, so it must not seed the minimum:
        // seeded with the root's edge, every socket and the carpet read larger and the content edge is
        // never returned. Leave the result non-finite until a child can be measured.
        var min = float.PositiveInfinity;
        try
        {
            var sockets = board._sockets;
            if (sockets != null)
            {
                foreach (var socket in sockets)
                {
                    if (socket == null)
                        continue;
                    if (TooltipPositionPatch.TryScreenRect(socket, canvas, out var r))
                    {
                        min = Mathf.Min(min, r.xMin);
                    }
                }
            }
            var carpet = board._carpetImage;
            if (carpet != null && carpet.rectTransform != null)
            {
                if (TooltipPositionPatch.TryScreenRect(carpet.rectTransform, canvas, out var cr))
                {
                    min = Mathf.Min(min, cr.xMin);
                }
            }
        }
        catch (System.Exception)
        {
            // Keep any valid child measurements.
        }
        return min;
    }

    /// <summary>
    /// The single node under the full-screen board root that carries the visible content (the portrait,
    /// the sockets, the health bar). Moving the board root itself does nothing because it is a
    /// full-screen stretch anchor; moving this node carries the whole monster view.
    /// </summary>
    private static RectTransform? ContentRoot(MonsterBoardTooltip board, RectTransform boardNode)
    {
        try
        {
            var carpet = board._carpetImage;
            if (
                carpet != null
                && carpet.rectTransform != null
                && carpet.rectTransform.parent != null
            )
            {
                var parent = carpet.rectTransform.parent.TryCast<RectTransform>();
                if (parent != null)
                    return parent;
            }
            foreach (var node in boardNode.GetComponentsInChildren<RectTransform>(true))
            {
                if (node != null && node.name == "MainSize")
                    return node;
            }
        }
        catch (System.Exception)
        {
            // An unreadable board keeps whatever the caller measured.
        }
        return null;
    }

    internal static void Reset()
    {
        RestoreAll();
        _boards.Clear();
        _lastDockedAt = 0f;
    }

    private static void ShiftBy(RectTransform node, Canvas? canvas, float pixels)
    {
        var parent = node.parent;
        if (parent == null || parent.GetComponent<LayoutGroup>() != null)
            return;
        if (!TooltipPositionPatch.TryScreenDeltaToLocal(node, canvas, pixels, 0f, out var delta))
            return;
        var position = node.localPosition;
        var nextX = position.x + delta.x;
        if (!float.IsFinite(nextX))
            return;
        if (!Boards.TryGetValue(node.Pointer, out var state) || state.Node == null)
            Boards[node.Pointer] = state = new Tracked { Node = node };
        var shift = state.Shift.Move(position.x, nextX);
        position.x = nextX;
        node.localPosition = position;
        state.Shift = shift;
    }
}
