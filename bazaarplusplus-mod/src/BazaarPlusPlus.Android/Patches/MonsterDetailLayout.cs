#nullable enable
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Patches;

/// <summary>
/// Rebalances the monster ("野怪") detail view once the detail column is mirrored to the left edge.
/// </summary>
/// <remarks>
/// The game lays an encounter out for the native right-hand column: the portrait takes most of the
/// card and the item board below it is fitted to a narrow strip, anchored hard to the left. With the
/// column on the right that reads fine; mirrored to the left, the art and the board are the first
/// things the screen border cuts, and the board stays small while the portrait keeps its height.
/// So while the column is drawn on the left: the portrait of the raised encounter is scaled back, the
/// item board is grown until it fills the column, and both are pushed back inside the left border by
/// the overhang that was measured, not by a guessed constant.
/// </remarks>
/// <remarks>
/// The board is found twice over, on purpose. The owning <see cref="CardTooltipController"/> is the
/// precise answer, but which controller instance draws the raised encounter is a runtime detail: it
/// depends on whether the long press uses the primary or the secondary column, and on whether the
/// controller has been rebuilt since. A build that only recognises the controller route silently
/// does nothing when that guess is wrong, which is indistinguishable from a patch that never loaded.
/// So when no controller names a column on the left half, the monster board is looked for directly:
/// an active <see cref="MonsterBoardTooltip"/> drawn on the left half *is* the mirrored encounter,
/// whatever instance owns it.
/// </remarks>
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
        public Vector3 PositionHome;

        // What this pass last wrote. A node whose current value differs from it was moved by the
        // game since (the column was re-laid out), so that value becomes the new rest position
        // instead of being treated as our own offset.
        public Vector3 AppliedPosition;
        public bool Applied;
    }

    private static readonly Dictionary<IntPtr, Tracked> Boards = new();
    internal static bool HasChanges => Boards.Count != 0;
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

    /// <summary>Puts every scaled and shifted node back where the game left it.</summary>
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
                state.Node.localPosition = state.PositionHome;
                state.Applied = false;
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
        if (!TooltipPositionPatch.TryScreenRect(boardNode, canvas, out var boardRect))
        {
            return;
        }

        // The board root is full-screen (its own edge is off-screen and its anchors stretch it), so
        // moving it never moves the art inside. The content the player sees (portrait + sockets +
        // health) hangs under a single "MainSize" node; move that instead, so the whole monster view
        // comes along.
        var content = ContentRoot(board, boardNode);
        if (content == null)
        {
            return;
        }

        var state = Track(Boards, content);
        // Measure the content's left edge (sockets / carpet), not the full-screen root's, then move
        // the content by exactly the amount that puts that edge clear of the column. Incremental and
        // self-stabilising: once the content clears the column the delta is zero and the write stops,
        // and if the game snaps the content back the next pass re-measures and corrects again.
        var contentMinX = ContentMinX(board, canvas, boardRect.xMin);
        var targetMinX = column.xMax + ColumnClearGapPixels;
        var delta = targetMinX - contentMinX;
        if (Mathf.Abs(delta) > MinUsefulPixels)
        {
            ShiftBy(content, state, delta);
            state.Applied = true;
        }
    }

    /// <summary>
    /// The leftmost screen edge of the content the player calls the "阵容": the sockets and the
    /// carpet they sit on. The board root itself is full-screen and its edge is off-screen, so the
    /// shift must be solved against this content, not the root.
    /// </summary>
    private static float ContentMinX(MonsterBoardTooltip board, Canvas? canvas, float fallback)
    {
        // The board root is full-screen with an off-screen left edge, so it must not seed the minimum:
        // seeded with the root's edge, every socket and the carpet read larger and the content edge is
        // never returned. Seed with +inf so the first real measurement wins, and only fall back when
        // nothing measured at all.
        var min = float.MaxValue;
        var found = false;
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
                        found = true;
                    }
                }
            }
            var carpet = board._carpetImage;
            if (carpet != null && carpet.rectTransform != null)
            {
                if (TooltipPositionPatch.TryScreenRect(carpet.rectTransform, canvas, out var cr))
                {
                    min = Mathf.Min(min, cr.xMin);
                    found = true;
                }
            }
        }
        catch (System.Exception)
        {
            // An unreadable part falls back to the board edge.
        }
        return found ? min : fallback;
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

    private static Tracked Track(Dictionary<IntPtr, Tracked> tracked, RectTransform node)
    {
        if (!tracked.TryGetValue(node.Pointer, out var state))
        {
            state = new Tracked
            {
                Node = node,
                PositionHome = node.localPosition,
                AppliedPosition = node.localPosition,
            };
            tracked[node.Pointer] = state;
            return state;
        }
        // The game re-lays the column out on every long press; when it does, the node lands somewhere
        // this pass did not put it. That position is the new native rest, not a stale offset.
        try
        {
            if (state.Applied && (node.localPosition - state.AppliedPosition).sqrMagnitude > 1e-4f)
            {
                state.PositionHome = node.localPosition;
                state.AppliedPosition = node.localPosition;
            }
        }
        catch (System.Exception)
        {
            // A node torn down between frames keeps whatever rest position it had.
        }
        return state;
    }

    private static void ShiftBy(RectTransform node, Tracked state, float pixels)
    {
        // A layout group would overwrite the position on its next rebuild, so the shift is skipped
        // there instead of being applied for one frame and lost.
        var parent = node.parent;
        if (parent != null && parent.GetComponent<LayoutGroup>() != null)
        {
            return;
        }
        var scale = parent != null ? parent.lossyScale.x : 0f;
        if (Mathf.Abs(scale) < 1e-5f)
            return;
        node.localPosition += Vector3.right * (pixels / scale);
        state.AppliedPosition = node.localPosition;
    }
}
