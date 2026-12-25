#nullable enable
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Mobile.Previews;
using BazaarPlusPlus.Mobile.Previews;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;

// The game has more than one CardTooltipController: the primary card panel and the
// secondary detail column. Both use the same positioning entry points.

namespace BazaarPlusPlus.Android.Patches;

/// <summary>
/// Re-docks the game-native card/event detail column. Android always pins this single-column panel
/// to the right edge, so with four or more encounter choices it covers the choices the player still
/// has to tap. When the tapped card sits on the right half of the screen (or the panel as the game
/// placed it already covers that card) the panel is mirrored to the left edge with the same margin.
/// Nothing else about the panel changes: content, clamping and dismissal stay with the game.
/// </summary>
/// <remarks>
/// The panel the player sees is <em>not</em> the controller's own rect. On mobile the column is a
/// container the controller wraps around the tooltip (<c>MobileSecondaryTooltipContainer</c>), and
/// the controller rect is only the tooltip content inside its scroll view. Moving the content is
/// what made the earlier builds look broken: the background stayed on the right while the text slid
/// out of the masked viewport. <see cref="Column"/> therefore walks up from the content to the
/// column that actually carries the background frame.
/// </remarks>
internal static partial class TooltipPositionPatch
{
    private static long _dockMoves;
    private static long _checkedFrames;
    private static int _errorReports;

    // The preset is cached: ISetting<T>.Value takes the store lock on every read, so reading it per
    // frame (and again per native placement) would put the config lock on the frame path. The cache
    // is refreshed when the row changes and on every slow poll.
    private static TooltipPositionPreset _preset = TooltipPositionPreset.Auto;
    private static bool _presetKnown;

    // Which frames are worth a full check. See TooltipDockPace.
    private static TooltipDockPace _pace;
    private static MirrorLayoutPace _mirror;

    // Set by Tick, consumed by LateTick so the second pass only happens on a frame that ran at all.
    private static bool _ranThisFrame;

    // Where each column rests when the game is done with it. Restoring this is what makes a switch
    // back to "right" work; keeping it also means repeated passes write the same absolute position
    // instead of accumulating offsets.
    private static readonly System.Collections.Generic.Dictionary<IntPtr, Dock> _docks = new();

    // The game may position the same rect from inside the dock's own call path; the guard keeps a
    // nested call from re-entering while a move is in flight.
    [System.ThreadStatic]
    private static bool _docking;

    /// <summary>How many times the column was actually mirrored. Exposed through the probe summary.</summary>
    public static long DockMoves => System.Threading.Interlocked.Read(ref _dockMoves);

    /// <summary>
    /// How many frames ran a full check. Against the frame count this is the real cost of the
    /// safety net: it should stay near four per second once a panel has settled.
    /// </summary>
    public static long CheckedFrames => System.Threading.Interlocked.Read(ref _checkedFrames);

    /// <summary>Opens the per-frame follow-up window. The native detours call this on every placement.</summary>
    public static void ArmSettle() => _pace.Arm();

    // A show is the only time a touch can identify an encounter. Later touches scroll or
    // dismiss the column. Neither is a new target, even if CurrentCard is null throughout.
    internal static void BeginShow(
        CardTooltipController controller,
        Transform? parent,
        bool screenSpace,
        CardTooltipController? primary
    )
    {
        try
        {
            if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
                return;
            if (NativeLeftLayout())
                return;
            var dock = DockOf(controller);
            ClearStaleLock(controller, dock);
            dock.Closing = false;

            // CardPreviewBase passes its transform and the locked primary when a
            // monster item or skill opens a second column. Keep the encounter's
            // side even when consecutive taps straddle the screen centre.
            if (
                primary != null
                && parent != null
                && primary._monsterBoardTooltip is { } board
                && board.gameObject.activeInHierarchy
                && parent.IsChildOf(board.transform)
                && _docks.TryGetValue(primary.Pointer, out var owner)
            )
            {
                dock.OpeningX = TooltipTap.BoardSelection(
                    owner.LockedX,
                    owner.OpeningX,
                    owner.Left,
                    Screen.width
                );
            }
            else
            {
                SampleTap();
                dock.OpeningX = TooltipTap.Resolve(
                    dock.LockedX,
                    _tap.Recent(UnityEngine.Time.unscaledTime)
                );
                if (
                    double.IsNaN(dock.LockedX)
                    && parent != null
                    && !screenSpace
                    && Camera.main is { } camera
                )
                {
                    var projected = camera.WorldToScreenPoint(parent.position);
                    if (projected.z > 0f)
                        dock.OpeningX = TooltipTap.SelectionX(
                            dock.OpeningX,
                            projected.x,
                            Screen.width
                        );
                }
            }

            // The secondary column has its own slide-in and cooldown clock.
            // Only the selection is inherited, not the primary's render guard.
            ArmSettle();
            if (!_presetKnown && !ReadPreset())
                return;
            if (_preset == TooltipPositionPreset.Right)
            {
                ReleaseGuard();
                RestoreClock(dock);
                return;
            }

            if (controller.IsPositioningSecondaryTooltip)
                return;
            if (_beforeRender == null)
            {
                Canvas.WillRenderCanvases callback = (System.Action)BeforeRender;
                Canvas.preWillRenderCanvases += callback;
                Canvas.willRenderCanvases += callback;
                _beforeRender = callback;
                Canvas.WillRenderCanvases check = (System.Action)CheckClock;
                Canvas.willRenderCanvases += check;
                _checkClock = check;
            }
            _guarded = TouchTooltipPosition.DocksLeft(_preset, dock.OpeningX, Screen.width)
                ? controller
                : null;
            WatchClock(controller, dock);
            CheckClock();
        }
        catch (System.Exception exception)
        {
            ReportOnce("tooltip_position_show", exception);
        }
    }

    internal static void BeginClose(CardTooltipController controller)
    {
        if (_docks.TryGetValue(controller.Pointer, out var dock))
        {
            dock.Closing = true;
            dock.OpeningX = double.NaN;
            ArmSettle();
        }
    }

    internal static void EndClose(CardTooltipController controller)
    {
        if (!_docks.TryGetValue(controller.Pointer, out var dock))
            return;
        ClearStaleLock(controller, dock);
        if (!dock.Closing)
            return;
        if (_guarded?.Pointer == controller.Pointer)
            _guarded = null;
        if (_clockDock == dock)
        {
            CheckClock();
            _clockDock = null;
        }
        // Ignore late layout callbacks on the hidden controller until its next show.
        dock.LiveKnown = dock.Left = false;
    }

    /// <summary>
    /// True while any column is held on the left. The native HUD reads this: an open detail column
    /// otherwise counts as "inspecting a card", which hides BPP's touch icons and combat clock.
    /// </summary>
    internal static bool AnyDockedLeft()
    {
        try
        {
            foreach (var dock in _docks.Values)
            {
                if (dock.Left && dock.Node != null && dock.Node.gameObject.activeInHierarchy)
                    return true;
            }
        }
        catch (System.Exception)
        {
            // A column destroyed between frames is not docked any more.
        }
        return false;
    }

    // The game swaps both tooltip prefabs for its left-side setting. They
    // already include a repositioned board and lock target.
    private static bool NativeLeftLayout() =>
        Il2CppTheBazaar.Data.TooltipParentComponent?._loadedLeftSideMobileTooltip == true;

    internal static bool TryLeftColumn(CardTooltipController controller, out float right)
    {
        right = 0;
        if (!_docks.TryGetValue(controller.Pointer, out var dock) || !IsInteractive(dock))
            return false;
        var node = dock.Node!;
        if (
            !TryScreenRect(node, CanvasOf(node), out var rect)
            || !MonsterBoardLayout.IsLeftColumn(Screen.width, rect.xMin, rect.xMax)
        )
            return false;
        right = rect.xMax;
        return true;
    }

    private sealed class Dock
    {
        public RectTransform? Node;
        public RectTransform? Clock;
        public CanvasGroup? ClockGate;

        /// <summary>Where the column rests when the game is done with it, in its parent's space.</summary>
        public Vector3 Home;
        public bool HomeKnown;

        /// <summary>Local offset that mirrors the column to the left, solved from measured response.</summary>
        public Vector3 Offset;
        public float SolvedFor;
        public bool Solved;
        public int Retries;

        // The measured response, kept so a later correction (the content finishing its layout, the
        // ring appearing a frame late) can be turned into local units without probing again.
        public float ProbeAX;
        public float ProbeAY;
        public float ProbeBX;
        public float ProbeBY;
        public float Step;
        public bool Probed;

        /// <summary>How many screen pixels the column was pushed back inside the left border.</summary>
        public float Inset;
        public int Fixups;

        public bool Left;
        public bool Closing;
        public double OpeningX = double.NaN;

        /// <summary>Where this column actually was on screen on the last pass, in screen pixels.</summary>
        public Rect LiveRect;
        public bool LiveKnown;

        public double LockedX = double.NaN;
        public float FlightStart;
        public float FlightDuration;
        public Vector3 FlightOrigin;
        public bool FlightLeft;
    }

    /// <summary>
    /// Reapplies the dock to a tooltip that is already on screen. Used by BPP paths that
    /// reposition the tooltip through KeepTooltipWithinBounds instead of PositionTooltip.
    /// </summary>
    public static void ApplyOffset(CardTooltipController? controller) =>
        Apply(controller, TooltipDockDetours.Anchor, false);

    /// <summary>Re-docks both tooltip columns after the setting changed while a panel is open.</summary>
    public static void Refresh()
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            // The row changed, so the cache is stale by definition; refresh it before re-reading.
            ReadPreset();
            var host = Il2CppTheBazaar.Data.TooltipParentComponent;
            if (host == null)
                return;
            Reapply(host.CardTooltipController);
            Reapply(host.SecondaryCardTooltipController);
        }
        catch (System.Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_position_refresh", exception);
        }
    }

    private static void Reapply(CardTooltipController? controller)
    {
        if (controller == null)
            return;
        // The native dock is recomputed from the current card, so reset it before re-docking.
        // Without this a switch from "left" back to "right" would keep the old left position.
        try
        {
            controller.KeepTooltipWithinBounds();
        }
        catch (System.Exception)
        {
            // A hidden or mid-refresh panel has nothing to clamp; the dock below still applies.
        }
        Apply(controller, TooltipDockDetours.Anchor, false);
    }

    /// <summary>
    /// Update-side frame hook. The native detours already re-dock the column after the game places
    /// it, so this only follows a placement for a few frames and then drops to a slow poll; most
    /// frames leave here after one cached-enum compare, with no config lock and no native call.
    /// </summary>
    public static void Tick()
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            _ranThisFrame = false;
            SampleTap();
            if (!_pace.Advance(TooltipDockDetours.Intercepting, out var poll))
                return;

            // The slow poll also refreshes the cached preset, so an edit to BazaarPlusPlus.cfg
            // made outside the settings row still lands within a quarter of a second.
            if (poll || !_presetKnown)
            {
                if (!ReadPreset())
                    return;
            }
            if (_preset == TooltipPositionPreset.Right)
            {
                // Nothing to hold, but a panel that is already mirrored has to go back.
                RestoreAll();
                _pace.Disarm();
                return;
            }
            if (!RunPass())
            {
                _pace.Disarm();
                return;
            }
            // LateUpdate gets the last word on this frame, after the game has placed the column.
            _ranThisFrame = true;
        }
        catch (System.Exception exception)
        {
            ReportOnce("tooltip_position_tick", exception);
        }
    }

    /// <summary>
    /// LateUpdate-side hook: the same pass again, after the game's own Update has run. Writing here
    /// makes this the last writer of the frame, which is what a position override needs; doing it
    /// only from Update is the classic way a write silently loses to the game's own placement.
    /// </summary>
    public static void LateTick()
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            if (_ranThisFrame)
            {
                _ranThisFrame = false;
                RunPass();
            }
            // CheckClock runs at willRenderCanvases, after the final dock write.
            var left = AnyDockedLeft();
            if (!left)
                _mirror = default;
            // Keep ticking on close so each layout can finish its restore grace period.
            var measure = !left || MeasureMirror();
            if (measure && (MonsterDetailLayout.HasChanges || left))
                MonsterDetailLayout.Tick();
            // The lock panel (level / enchantment pickers) is placed by the game after the column, so
            // it needs the same last word to stay out from under it.
            if (measure && (_raised != null || CardLockVariantDock.HasChanges || left))
                CardLockVariantDock.Tick();
            CenterRaisedCard();
        }
        catch (System.Exception exception)
        {
            ReportOnce("tooltip_position_late", exception);
        }
    }

    private static bool MeasureMirror()
    {
        var host = Il2CppTheBazaar.Data.TooltipParentComponent;
        if (host == null)
            return true;
        var input = new MirrorInput(
            ColumnInput(host.CardTooltipController),
            ColumnInput(host.SecondaryCardTooltipController),
            _raised?.Pointer ?? 0,
            CardLockVariantPanel.Active?.Pointer ?? 0,
            Screen.width,
            Screen.height
        );
        return _mirror.Measure(input, _pace.Settling);
    }

    private static MirrorColumn ColumnInput(CardTooltipController? controller)
    {
        if (
            controller == null
            || !_docks.TryGetValue(controller.Pointer, out var dock)
            || !dock.Left
        )
            return default;
        var rect = dock.LiveRect;
        return new(
            controller.Pointer,
            controller.CurrentCard?.Pointer ?? 0,
            rect.x,
            rect.y,
            rect.width,
            rect.height,
            dock.Closing
        );
    }

    /// <summary>Docks both columns once. False when the tooltip host is not up yet.</summary>
    private static bool RunPass()
    {
        var host = Il2CppTheBazaar.Data.TooltipParentComponent;
        if (host == null)
        {
            return false;
        }
        System.Threading.Interlocked.Increment(ref _checkedFrames);
        var anchor = TooltipDockDetours.Anchor;
        ApplyVisible(host.CardTooltipController, anchor);
        ApplyVisible(host.SecondaryCardTooltipController, anchor);
        return true;
    }

    /// <summary>Reads the setting once and caches it. False when the feature host is not up yet.</summary>
    private static bool ReadPreset()
    {
        var features = AndroidPatchHost.Features;
        if (features == null)
            return false;
        _preset = features.TooltipPosition.Value;
        _presetKnown = true;
        if (_preset == TooltipPositionPreset.Right)
            ReleaseGuard();
        return true;
    }

    private static void ApplyVisible(CardTooltipController? controller, Transform? anchor)
    {
        if (controller == null)
        {
            return;
        }
        if (!controller.gameObject.activeInHierarchy)
        {
            return;
        }
        Apply(controller, anchor, false);
    }

    /// <param name="controller">The tooltip column to dock. Null is a no-op.</param>
    /// <param name="anchor">The tapped card, or null when the caller has no card for this frame.</param>
    /// <param name="nativePlacement">
    /// True only when the game has just positioned this column. That is the one moment the column is
    /// known to be at rest on its native edge, so it is the moment a new home position is captured.
    /// </param>
    internal static void Apply(
        CardTooltipController? controller,
        Transform? anchor,
        bool nativePlacement = true
    )
    {
        if (_docking)
            return;
        _docking = true;
        try
        {
            ApplyCore(controller, anchor, nativePlacement);
        }
        catch (System.Exception exception)
        {
            ReportOnce("tooltip_position", exception);
        }
        finally
        {
            _docking = false;
        }
    }

    // A per-frame caller repeats the same failure every frame; only the first few are worth logging.
    private static void ReportOnce(string probe, System.Exception exception)
    {
        if (System.Threading.Interlocked.Increment(ref _errorReports) <= 8)
            AndroidPatchHost.ReportProbeError(probe, exception);
    }

    // LatePositionAdjust runs even on the main menu. Once a close completes we
    // have nothing to measure until a new show, even if the controller stays active.
    internal static bool NeedsLatePlacement(IntPtr pointer) =>
        _docks.TryGetValue(pointer, out var dock) && (!dock.Closing || dock.Left);

    private static void ApplyCore(
        CardTooltipController? controller,
        Transform? anchor,
        bool nativePlacement
    )
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled || controller == null)
            return;
        if (NativeLeftLayout())
            return;
        // Native placements can arrive before the first tick; read once, then reuse.
        if (!_presetKnown && !ReadPreset())
            return;

        var dock = DockOf(controller);
        if (dock.Closing && !dock.Left)
            return;
        var canvas = CanvasOf(controller);
        var node = Column(controller, canvas, dock);
        if (node == null)
        {
            return;
        }
        if (!TryScreenRect(node, canvas, out var rect))
        {
            return;
        }
        if (IsParked(rect))
        {
            dock.LiveKnown = false;
            if (!dock.Closing)
                dock.Left = false;
            return;
        }
        if (dock.Closing)
        {
            // Never run Auto on a dismiss. Native right needs no write; keep a mirrored
            // column where it was if the game re-lays it out during the fade.
            if (dock.Left && dock.Solved && dock.HomeKnown)
                node.localPosition = dock.Home + dock.Offset;
            return;
        }
        // The live rect is the only honest description of where this column is once it is mirrored,
        // and the game's own "is the pointer on the tooltip" answer is not: the panel is no longer
        // where the game put it. Kept on every pass so the interaction hooks can answer from it.
        dock.LiveRect = rect;
        dock.LiveKnown = true;

        if (_preset == TooltipPositionPreset.Right)
        {
            Restore(dock, node);
            return;
        }
        // A captured selection is stable until the next show. Avoid resolving the
        // live card, its view and world corners on every native layout callback.
        var anchorCenterX = dock.OpeningX;
        if (double.IsNaN(anchorCenterX))
        {
            if (TryCardRect(controller, canvas, out var cardRect))
                anchorCenterX = cardRect.center.x;
            else if (anchor != null && TryScreenRect(anchor, canvas, out var anchorRect))
                anchorCenterX = anchorRect.center.x;
        }
        if (dock.Left && PressHeld() && TryPress(out var press) && HitsColumn(rect, press))
        {
            if (nativePlacement)
            {
                // The game has just placed the column, possibly for a different card or because its
                // content grew. Mirror that placement the same way an ordinary pass would: the side
                // is what the press is holding, and the position still has to follow the panel.
                DockLeft(dock, node, canvas, true);
                return;
            }
            if (dock.Solved)
                node.localPosition = dock.Home + dock.Offset;
            return;
        }

        if (double.IsNaN(anchorCenterX) && _preset == TooltipPositionPreset.Auto)
        {
            if (dock.Left)
                DockLeft(dock, node, canvas, nativePlacement);
            return;
        }

        if (!TouchTooltipPosition.DocksLeft(_preset, anchorCenterX, Screen.width))
        {
            Restore(dock, node);
            return;
        }

        if (
            double.IsNaN(anchorCenterX)
            && !AndroidNativeHud.IsInspectingCard
            && controller.CurrentTooltipData == null
        )
            return;
        DockLeft(dock, node, canvas, nativePlacement);
    }

    internal static void Reset()
    {
        var beforeRender = _beforeRender;
        var checkClock = _checkClock;
        _beforeRender = null;
        _checkClock = null;
        try
        {
            if (beforeRender != null)
            {
                Canvas.preWillRenderCanvases -= beforeRender;
                Canvas.willRenderCanvases -= beforeRender;
            }
            if (checkClock != null)
                Canvas.willRenderCanvases -= checkClock;
        }
        catch (System.Exception)
        {
            // Unity may already be tearing down Canvas callbacks on shutdown.
        }
        ReleaseGuard();
        foreach (var dock in _docks.Values)
            RestoreClock(dock);
        RestoreAll();
        _mirror = default;
        MonsterDetailLayout.Reset();
        CardLockVariantDock.Reset();
        TooltipDockDetours.ClearAnchor();
        _docks.Clear();
        _raised = null;
        _monsterFlight = false;
        _presetKnown = false;
        _ranThisFrame = false;
        _pace.Disarm();
    }

    private static void RestoreAll()
    {
        foreach (var entry in _docks)
        {
            var dock = entry.Value;
            var node = dock.Node;
            if (node == null)
                continue;
            try
            {
                Restore(dock, node);
            }
            catch (System.Exception)
            {
                // A column destroyed between frames has nothing left to restore.
            }
        }
    }

    private static Dock DockOf(CardTooltipController controller)
    {
        var pointer = controller.Pointer;
        if (_docks.TryGetValue(pointer, out var dock))
            return dock;
        // Pointers are recycled; a handful of live controllers is all this ever holds.
        if (_docks.Count > 16)
            _docks.Clear();
        dock = new Dock();
        _docks[pointer] = dock;
        return dock;
    }
}

internal readonly record struct MirrorColumn(
    nint Owner,
    nint Card,
    float X,
    float Y,
    float Width,
    float Height,
    bool Closing
);

internal readonly record struct MirrorInput(
    MirrorColumn Primary,
    MirrorColumn Secondary,
    nint Raised,
    nint Panel,
    int Width,
    int Height
);

internal struct MirrorLayoutPace
{
    private MirrorInput? _previous;
    private int _frames;

    public bool Measure(MirrorInput input, bool settling)
    {
        // Descendants can finish layout without changing the outer rect. Keep the slow poll.
        if (!settling && _previous == input && ++_frames < TooltipDockPace.PollEveryFrames)
            return false;
        _previous = input;
        _frames = 0;
        return true;
    }
}
