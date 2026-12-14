#nullable enable
using BazaarPlusPlus.Mobile.Previews;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Patches;

internal static partial class TooltipPositionPatch
{
    // The panel draws a little past its own frame -- the item cooldown ring and the frame edge hang
    // left of the column rect -- so a flush mirror loses them. The column is pushed back in by that
    // overhang, never by more than a small share of the screen, because one unrelated graphic that
    // hangs far outside the column must not drag the whole panel into the middle. The floor keeps a
    // sliver of margin even while the content is still being laid out and measuring nothing.
    private const float MaxInsetFraction = 0.12f;
    private const float MinLeftMarginFraction = 0.02f;
    private const float InsetPadding = 2f;
    private const int MaxOverflowDepth = 8;
    private const int MaxInsetFixups = 12;

    /// <summary>
    /// Mirrors the column across the screen centre, keeping the native margin.
    /// </summary>
    /// <remarks>
    /// The offset is measured, not computed from the screen geometry. Mapping two screen points onto
    /// the column's own plane only gives a horizontal screen shift while that plane is parallel to
    /// the screen; on a tilted or billboarded tooltip the resulting world vector slides the column
    /// diagonally, which is why an earlier build put the background frame below-right. So the column
    /// is probed twice, its real screen response is measured, the 2x2 system is solved for "target
    /// pixels left, zero pixels vertically", and the result is cached until the target or the native
    /// rest position changes. Everything is written in the column's parent space as an absolute
    /// value (home + offset), so the Update and LateUpdate passes of one frame cannot accumulate.
    /// </remarks>
    private static void DockLeft(
        Dock dock,
        RectTransform node,
        Canvas? canvas,
        bool nativePlacement
    )
    {
        // Do not restore the native position just to measure an already mirrored column.
        // A tween that moved it back to the right must still supply a new home below.
        if (
            dock.Left
            && dock.HomeKnown
            && dock.Solved
            && dock.LiveRect.center.x <= Screen.width * 0.5f
            && (node.localPosition - (dock.Home + dock.Offset)).sqrMagnitude < 1e-4f
        )
        {
            RefineInset(dock, node, canvas, dock.SolvedFor);
            return;
        }
        // Strategy and controller callbacks may nest: the outer one can already see our
        // mirrored result. It must never overwrite the saved right-side home with that.
        if (
            !dock.HomeKnown
            || (nativePlacement && (!dock.Left || dock.LiveRect.center.x > Screen.width * 0.5f))
        )
        {
            var home = node.localPosition;
            // Re-solving costs two probes, so the cached offset survives native placements that land
            // in the same place -- which is all of them once the game has settled.
            if (!dock.HomeKnown || (home - dock.Home).sqrMagnitude > 1e-4f)
            {
                dock.Solved = false;
                // A new native rest position means a different card, so its overhang is measured
                // from scratch instead of inheriting the previous card's inset.
                dock.Fixups = 0;
            }
            dock.Home = home;
            dock.HomeKnown = true;
        }
        // A layout group would put the column back on the next rebuild, and it would also make the
        // probe read someone else's position; excluding it first keeps both honest.
        IgnoreLayout(node);

        // Read the native position directly when the game has just supplied it.
        var homeRect = dock.LiveRect;
        if (
            (node.localPosition - dock.Home).sqrMagnitude > 1e-4f
            && !Measure(node, canvas, dock.Home, out homeRect)
        )
        {
            return;
        }
        // Already on the left half: the game placed it there itself, nothing to mirror.
        if (homeRect.center.x <= Screen.width * 0.5f)
        {
            dock.Left = true;
            dock.LiveRect = homeRect;
            return;
        }
        var targetDx = (float)
            TouchTooltipPosition.MirrorDelta(Screen.width, homeRect.xMin, homeRect.xMax);
        if (Mathf.Abs(targetDx) < 1f)
        {
            return;
        }

        var retargeted = dock.Solved && Mathf.Abs(dock.SolvedFor - targetDx) > 0.5f;
        if (!dock.Solved || retargeted)
        {
            if (!Solve(node, canvas, dock, homeRect, targetDx))
            {
                RestoreToHome(node, dock);
                return;
            }
            dock.Solved = true;
            dock.SolvedFor = targetDx;
            if (retargeted)
                dock.Retries = 0;
        }

        node.localPosition = dock.Home + dock.Offset;
        dock.Left = true;
        System.Threading.Interlocked.Increment(ref _dockMoves);
        RefineInset(dock, node, canvas, targetDx);
        Verify(dock, node, canvas, homeRect, targetDx);
        // The rect this pass started from was the native one: the column had not been mirrored yet.
        // Leaving that stale value behind means the very first press on a freshly mirrored panel is
        // measured against the edge the game chose, which is the edge the panel is no longer on.
        if (TryScreenRect(node, canvas, out var mirrored))
            dock.LiveRect = mirrored;
    }

    /// <summary>
    /// Corrects the left inset against what the column actually looks like now.
    /// </summary>
    /// <remarks>
    /// The solve runs on the frame the panel is placed, which can be before the card's content has
    /// been laid out: the cooldown ring is instantiated a frame later, measures nothing at that
    /// moment, and the resulting zero inset is then cached -- which is exactly how a ring ends up
    /// cut in half. So every pass measures the overhang again and, when it grew, spends the same
    /// measured response on the difference. It converges in a frame or two and stops as soon as
    /// nothing hangs over the border.
    /// </remarks>
    private static void RefineInset(Dock dock, RectTransform node, Canvas? canvas, float targetDx)
    {
        if (!dock.Probed || dock.Fixups >= MaxInsetFixups)
            return;
        if (!TryScreenRect(node, canvas, out var rect))
            return;
        var overflow = OverflowLeftPixels(node, canvas, rect);
        // The clock sits outside the masked content bounds. Measure it separately.
        if (
            dock.Clock != null
            && dock.Clock.gameObject.activeInHierarchy
            && TryScreenRect(dock.Clock, canvas, out var ball)
            && ball.xMax > 0f
        )
            overflow = Mathf.Max(overflow, -ball.xMin);
        if (overflow <= 1.5f)
            return;

        var wanted = (float)
            TouchTooltipPosition.DockInsetPixels(
                dock.Inset + overflow + InsetPadding,
                Screen.width,
                MinLeftMarginFraction,
                MaxInsetFraction
            );
        if (wanted <= dock.Inset + 0.5f)
        {
            // Already at the ceiling: further passes would only burn frames.
            dock.Fixups = MaxInsetFixups;
            return;
        }
        if (!OffsetFor(dock, targetDx + wanted, out var offset))
        {
            dock.Fixups = MaxInsetFixups;
            return;
        }
        node.localPosition = dock.Home + offset;
        dock.Offset = offset;
        dock.Inset = wanted;
        dock.Fixups++;
    }

    /// <summary>
    /// True when the column sits entirely outside the screen. The game parks it just past the right
    /// edge while loading and uses the same trick to hide it in play, so a parked column is not a
    /// panel the player can see: it must never be mirrored into view.
    /// </summary>
    private static bool IsParked(in Rect rect) => rect.xMin >= Screen.width - 2f || rect.xMax <= 2f;

    /// <summary>Puts a mirrored column back where the game had it.</summary>
    private static void Restore(Dock dock, RectTransform node)
    {
        // Writing home back is a no-op when the game has just placed the column natively, so this
        // is safe on the native path too, and it is the only thing that makes "right" recover from
        // "left" while a panel is still open.
        if (dock.Left && dock.HomeKnown)
            RestoreToHome(node, dock);
        dock.Left = false;
    }

    private static void RestoreToHome(RectTransform node, Dock dock)
    {
        try
        {
            node.localPosition = dock.Home;
        }
        catch (System.Exception)
        {
            // A column destroyed between frames has nothing left to restore.
        }
    }

    /// <summary>
    /// The local displacement that moves the column by <paramref name="targetPixels"/> sideways with
    /// no vertical component, using the response measured when the column was first solved.
    /// </summary>
    private static bool OffsetFor(Dock dock, float targetPixels, out Vector3 offset)
    {
        offset = default;
        if (!dock.Probed || dock.Step <= 0f)
            return false;
        var (a, b) = TouchTooltipPosition.SolveProbes(
            dock.ProbeAX,
            dock.ProbeAY,
            dock.ProbeBX,
            dock.ProbeBY,
            targetPixels
        );
        var local = new Vector3((float)(a * dock.Step), (float)(b * dock.Step), 0f);
        if (!float.IsFinite(local.x) || !float.IsFinite(local.y))
            return false;
        if (local.sqrMagnitude < 1e-6f)
            return false;
        offset = local;
        return true;
    }

    /// <summary>
    /// Writes the column to a local position and reads back where it ended up on screen.
    /// </summary>
    private static bool Measure(
        RectTransform node,
        Canvas? canvas,
        Vector3 localPosition,
        out Rect rect
    )
    {
        rect = default;
        try
        {
            node.localPosition = localPosition;
        }
        catch (System.Exception)
        {
            return false;
        }
        return TryScreenRect(node, canvas, out rect);
    }

    /// <summary>
    /// Measures how the column responds to a local displacement, then solves for the one that moves
    /// its centre exactly <paramref name="targetDx"/> pixels sideways and nothing vertically.
    /// </summary>
    private static bool Solve(
        RectTransform node,
        Canvas? canvas,
        Dock dock,
        Rect homeRect,
        float targetDx
    )
    {
        try
        {
            var step = ProbeStep(canvas, node);
            if (!Measure(node, canvas, dock.Home + new Vector3(step, 0f, 0f), out var right))
                return false;
            var probeAX = right.center.x - homeRect.center.x;
            var probeAY = right.center.y - homeRect.center.y;

            if (!Measure(node, canvas, dock.Home + new Vector3(0f, step, 0f), out var up))
                return false;
            var probeBX = up.center.x - homeRect.center.x;
            var probeBY = up.center.y - homeRect.center.y;

            var (a, b) = TouchTooltipPosition.SolveProbes(
                probeAX,
                probeAY,
                probeBX,
                probeBY,
                targetDx
            );
            var offset = new Vector3((float)(a * step), (float)(b * step), 0f);
            if (!float.IsFinite(offset.x) || !float.IsFinite(offset.y))
                return false;
            if (offset.sqrMagnitude < 1e-6f)
                return false;

            dock.ProbeAX = probeAX;
            dock.ProbeAY = probeAY;
            dock.ProbeBX = probeBX;
            dock.ProbeBY = probeBY;
            dock.Step = step;
            dock.Probed = true;

            // A mirrored column sits at the native margin, and the native margin can be zero: the
            // item's cooldown ring and the frame edge hang a few pixels left of the panel itself, so
            // a flush column loses them off screen. Push it back in by exactly that overhang, using
            // the same measured response to turn pixels into local units.
            dock.Inset = 0f;
            dock.Fixups = 0;
            if (Measure(node, canvas, dock.Home + offset, out var mirrored))
            {
                var overflow = OverflowLeftPixels(node, canvas, mirrored);
                var inset = (float)
                    TouchTooltipPosition.DockInsetPixels(
                        overflow + InsetPadding,
                        Screen.width,
                        MinLeftMarginFraction,
                        MaxInsetFraction
                    );
                if (inset > 0.5f && OffsetFor(dock, targetDx + inset, out var pushed))
                {
                    // Measure the pushed column once, so a ring that reports late still leaves a
                    // state the per-frame correction can build on.
                    node.localPosition = dock.Home + pushed;
                    offset = pushed;
                    dock.Inset = inset;
                }
            }

            dock.Offset = offset;
            return true;
        }
        catch (System.Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// How many pixels of the column's own drawing sit left of the screen edge.
    /// </summary>
    /// <remarks>
    /// Only graphics that belong to this column count: a masked subtree is clipped by its mask and
    /// can never be lost off screen, and a graphic much wider than the column is a background wash
    /// rather than part of the card.
    /// </remarks>
    private static float OverflowLeftPixels(RectTransform node, Canvas? canvas, Rect nodeRect)
    {
        var left = nodeRect.xMin;
        WalkDrawing(node, canvas, nodeRect.width, ref left, 0, float.NegativeInfinity);
        return left < 0f ? -left : 0f;
    }

    private static void WalkDrawing(
        RectTransform node,
        Canvas? canvas,
        float columnWidth,
        ref float left,
        int depth,
        float clipLeft
    )
    {
        if (depth > MaxOverflowDepth)
            return;
        try
        {
            // A mask clips its subtree rather than letting it hang out, so what a masked child can
            // still lose off screen is bounded by the mask's own left edge -- not by the column's.
            // The subtree is therefore still walked, with that edge folded into the measurement;
            // skipping it outright is how a ring that lives inside a viewport stops being counted.
            if (
                depth > 0
                && (node.GetComponent<Mask>() != null || node.GetComponent<RectMask2D>() != null)
            )
            {
                if (TryScreenRect(node, canvas, out var maskRect) && maskRect.xMin > clipLeft)
                    clipLeft = maskRect.xMin;
            }
            if (node.GetComponent<Graphic>() != null && TryScreenRect(node, canvas, out var rect))
            {
                if (rect.width <= columnWidth * 1.2f)
                {
                    var effective = rect.xMin > clipLeft ? rect.xMin : clipLeft;
                    if (effective < left)
                        left = effective;
                }
            }
            var count = node.childCount;
            for (var index = 0; index < count; index++)
            {
                if (node.GetChild(index)?.TryCast<RectTransform>() is not { } child)
                    continue;
                if (!child.gameObject.activeInHierarchy)
                    continue;
                WalkDrawing(child, canvas, columnWidth, ref left, depth + 1, clipLeft);
            }
        }
        catch (System.Exception)
        {
            // A hierarchy that changes under the walk just measures less of the column.
        }
    }

    /// <summary>
    /// How far to displace the column for a probe, in its parent's units. About 60 pixels on screen:
    /// large enough for the measurement to beat rounding, small enough to stay in the linear range.
    /// </summary>
    private static float ProbeStep(Canvas? canvas, RectTransform node)
    {
        var scale = 1f;
        var lossy = 1f;
        try
        {
            if (canvas != null)
                scale = Mathf.Max(1f, canvas.scaleFactor);
        }
        catch (System.Exception)
        {
            // A canvas without a readable scale factor is still measured against 1:1 pixels.
        }
        try
        {
            lossy = Mathf.Max(1e-3f, Mathf.Abs(node.lossyScale.x));
        }
        catch (System.Exception)
        {
            // Same fallback as above.
        }
        var step = 60f / (scale * lossy);
        return float.IsFinite(step) && step > 0f ? step : 60f;
    }

    /// <summary>
    /// Reads back the move once per column and re-solves if the measured result missed, so a wrong
    /// offset self-corrects instead of staying wrong for the rest of the run.
    /// </summary>
    private static void Verify(
        Dock dock,
        RectTransform node,
        Canvas? canvas,
        Rect homeRect,
        float targetDx
    )
    {
        try
        {
            if (!TryScreenRect(node, canvas, out var landed))
                return;
            var achieved = landed.center.x - homeRect.center.x;
            var drift = landed.center.y - homeRect.center.y;
            // The column is mirrored by the target, then pushed back in by the overhang it lost.
            var expected = targetDx + dock.Inset;

            // A miss means something clamped or overrode the write. Re-solve a couple of times, then
            // leave the panel alone rather than fight it every frame.
            if (Mathf.Abs(achieved - expected) > 8f || Mathf.Abs(drift) > 8f)
            {
                if (dock.Retries < 2)
                {
                    dock.Retries++;
                    dock.Solved = false;
                }
            }
        }
        catch (System.Exception)
        {
            // Verification is diagnostics: it must never be the reason a move fails.
        }
    }
}
