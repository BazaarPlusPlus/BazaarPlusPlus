#nullable enable
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;

namespace BazaarPlusPlus.Android.Patches;

/// <summary>
/// Keeps the card lock panel (the level and enchantment pickers) out from under the detail column.
/// </summary>
/// <remarks>
/// A long press raises the card and opens the detail column plus <see cref="CardLockVariantPanel"/>.
/// The game puts that panel on the left, which is free space while the column is on the right; once
/// BPP mirrors the column to the left edge the two stack on top of each other and the pickers cannot
/// be tapped. The panel is moved right until it clears the column.
/// Every write is absolute from the position the panel had when it opened, and it is restored as soon
/// as the column is no longer on the left.
/// </remarks>
internal static class CardLockVariantDock
{
    private const float MinUsefulPixels = 1.5f;

    /// <summary>Clear space left between the panel and the detail column it is moved out from under.</summary>
    private const float ColumnGapPixels = 10f;

    /// <summary>
    /// How long the panel may look absent, or look like no column is on the left, before its rows are
    /// restored. Opening order is panel first, mirrored column second, so for the first frame or two
    /// the column is not on the left yet; restoring on that instant put the rows back on the native
    /// left edge for one frame and the next pass moved them out -- the "rows start at the far left and
    /// jump" the player sees.
    /// </summary>
    private const float RestoreGraceSeconds = 0.4f;

    private sealed class Tracked
    {
        public RectTransform Node = null!;
        public Vector3 Home;
    }

    /// <summary>The three named picker rows, found once per panel and reused while it lives.</summary>
    private sealed class RowTargets
    {
        public RectTransform? Tier;
        public RectTransform? Enchantment;
        public RectTransform? Reset;
        public RectTransform? Disclaimer;
        public bool Complete => Tier != null && Enchantment != null && Reset != null;
    }

    private static readonly Dictionary<IntPtr, Tracked> _tracked = new();
    private static readonly List<RectTransform> Targets = new(4);

    // Cache resolved rows so missing serialized references only need one subtree search.
    private static readonly Dictionary<IntPtr, RowTargets> _rows = new();
    internal static bool HasChanges => _tracked.Count != 0;
    private static int _errors;

    // Grace-window bookkeeping. A miss on this instant is the open animation, not a close.
    private static float _lastSeenAt;
    private static float _lastOnLeftAt;

    /// <summary>Called from the tooltip late pass, after the game has placed both the card and the panel.</summary>
    public static void Tick()
    {
        try
        {
            // No throttle: the pickers are moved on the very first frame and held there through the
            // open animation, so they appear at the shifted spot instead of sliding to it.
            var now = Time.unscaledTime;
            var panel = TooltipSceneRegistry.FindPanel();
            var root = panel != null ? panel._panelRoot : null;
            if (root == null || !root.gameObject.activeInHierarchy)
            {
                // Absent for a moment while the panel is still being instantiated is not a close.
                if (now - _lastSeenAt > RestoreGraceSeconds)
                    RestoreAll();
                return;
            }
            _lastSeenAt = now;
            if (!ColumnOnLeft(out var columnRect))
            {
                // The column is mirrored a frame or two after the panel opens; restoring during that
                // gap is what made the rows appear at the far left and then jump to the shifted spot.
                if (now - _lastOnLeftAt > RestoreGraceSeconds)
                    RestoreAll();
                return;
            }
            _lastOnLeftAt = now;
            Apply(panel!, root, columnRect);
        }
        catch (System.Exception exception)
        {
            if (System.Threading.Interlocked.Increment(ref _errors) <= 5)
                AndroidPatchHost.ReportProbeError("lock_variant_layout", exception);
        }
    }

    /// <summary>Puts the panel back where the game had it.</summary>
    public static void RestoreAll()
    {
        if (_tracked.Count == 0)
            return;
        Targets.Clear();
        foreach (var state in _tracked.Values)
        {
            try
            {
                if (state.Node != null)
                    state.Node.localPosition = state.Home;
            }
            catch (System.Exception)
            {
                // The panel went away with its tooltip.
            }
        }
        _tracked.Clear();
    }

    internal static void Reset()
    {
        RestoreAll();
        Targets.Clear();
        _rows.Clear();
        _lastSeenAt = _lastOnLeftAt = 0f;
    }

    private static void Apply(CardLockVariantPanel panel, RectTransform root, Rect columnRect)
    {
        var canvas = TooltipPositionPatch.CanvasOf(root.transform);
        // The pickers are concrete named rows under the root: each "Group" holds a label plus its
        // dropdown, and the reset button sits beside them. Move those rows together so the text moves
        // with its control. Collecting every Selectable instead pulled in the full-screen blocker and
        // the dropdown list items, which made the bounds full-screen and the shift drift a little more
        // right on every selection.
        var targets = Targets;
        targets.Clear();
        RowsOf(panel, root, targets);
        if (targets.Count == 0)
        {
            return;
        }

        var minX = float.MaxValue;
        var measured = false;
        foreach (var rt in targets)
        {
            if (
                !rt.gameObject.activeInHierarchy
                || !TooltipPositionPatch.TryScreenRect(rt, canvas, out var r)
            )
                continue;
            minX = Mathf.Min(minX, r.xMin);
            measured = true;
        }
        if (!measured)
        {
            return;
        }

        // Move the whole row right until its left edge clears the column, measured against the current
        // edge so a row already clear reports zero and never drifts.
        var targetMinX = columnRect.xMax + ColumnGapPixels;
        var delta = targetMinX - minX;
        if (Math.Abs(delta) < MinUsefulPixels)
            return;

        foreach (var rt in targets)
            ShiftNode(rt, canvas, delta, 0f);
    }

    /// <summary>
    /// Fills <paramref name="into"/> with the three named picker rows. The walk happens once per
    /// panel; the references are cached against the root pointer and reused until the panel is torn
    /// down (Unity null on a destroyed node) or rebuilt under a fresh pointer.
    /// </summary>
    private static void RowsOf(
        CardLockVariantPanel panel,
        RectTransform root,
        List<RectTransform> into
    )
    {
        if (
            _rows.TryGetValue(root.Pointer, out var rows)
            && rows.Complete
            && rows.Tier != null
            && rows.Enchantment != null
            && rows.Reset != null
        )
        {
            into.Add(rows.Tier);
            into.Add(rows.Enchantment);
            into.Add(rows.Reset);
            if (rows.Disclaimer != null)
                into.Add(rows.Disclaimer);
            return;
        }

        rows = new RowTargets
        {
            Tier =
                (
                    panel._tierGroupObject != null
                        ? panel._tierGroupObject.transform.TryCast<RectTransform>()
                        : null
                ) ?? TooltipSceneRegistry.FindNamed(root, "TierGroup"),
            Enchantment =
                (
                    panel._enchantmentGroupObject != null
                        ? panel._enchantmentGroupObject.transform.TryCast<RectTransform>()
                        : null
                ) ?? TooltipSceneRegistry.FindNamed(root, "EnchantmentGroup"),
            Reset =
                (
                    panel._resetButton != null
                        ? panel._resetButton.transform.TryCast<RectTransform>()
                        : null
                ) ?? TooltipSceneRegistry.FindNamed(root, "ResetButton"),
            Disclaimer = TooltipSceneRegistry.FindNamed(root, "DisclaimerText"),
        };
        // Cache only a complete row set; a partial panel is left uncached so the next scan finds the
        // rows that were still being laid out.
        if (rows.Complete)
        {
            if (_rows.Count >= 8)
                _rows.Clear();
            _rows[root.Pointer] = rows;
        }

        if (rows.Tier != null)
            into.Add(rows.Tier);
        if (rows.Enchantment != null)
            into.Add(rows.Enchantment);
        if (rows.Reset != null)
            into.Add(rows.Reset);
        if (rows.Disclaimer != null)
            into.Add(rows.Disclaimer);
    }

    private static void ShiftNode(RectTransform node, Canvas? canvas, float dx, float dy)
    {
        if (!TooltipPositionPatch.TryScreenDeltaToLocal(node, canvas, dx, dy, out var delta))
            return;
        TrackControl(node);
        node.localPosition += delta;
    }

    private static Tracked TrackControl(RectTransform node)
    {
        if (!_tracked.TryGetValue(node.Pointer, out var state))
        {
            state = new Tracked { Node = node, Home = node.localPosition };
            _tracked[node.Pointer] = state;
        }
        return state;
    }

    /// <summary>
    /// True while a detail column is drawn on the left half of the screen. Measured, not read from the
    /// dock's bookkeeping: the panel has to move whenever the column is on the left, whatever put it
    /// there.
    /// </summary>
    /// <remarks>
    /// The width test is a preference, not a requirement. A controller rect that is already on the
    /// left half is the column even when it measures narrower than a column usually does: this runs
    /// for every card, not just encounters, and a rect that fails the width test while sitting on the
    /// left is far more likely to be a differently layered column than a tooltip anchored on a card.
    /// Requiring the width is what makes a build do nothing at all on a layout it did not predict.
    /// </remarks>
    private static bool ColumnOnLeft(out Rect column)
    {
        column = default;
        Rect narrow = default;
        var hasNarrow = false;
        foreach (var controller in Controllers())
        {
            try
            {
                var rect = controller != null ? controller.rectTransform : null;
                if (rect == null || !rect.gameObject.activeInHierarchy)
                    continue;
                var canvas = TooltipPositionPatch.CanvasOf(rect.transform);
                if (!TooltipPositionPatch.TryScreenRect(rect, canvas, out var bounds))
                    continue;
                if (bounds.width > Screen.width * 0.99f)
                    continue;
                if (bounds.center.x >= Screen.width * 0.5f)
                    continue;
                if (bounds.width >= Screen.width * 0.12f)
                {
                    column = bounds;
                    return true;
                }
                if (!hasNarrow)
                {
                    narrow = bounds;
                    hasNarrow = true;
                }
            }
            catch (System.Exception)
            {
                // A controller torn down between frames is simply not the open one.
            }
        }
        if (hasNarrow)
        {
            column = narrow;
            return true;
        }
        return false;
    }

    private static IReadOnlyList<CardTooltipController> Controllers() =>
        TooltipSceneRegistry.Controllers();
}
