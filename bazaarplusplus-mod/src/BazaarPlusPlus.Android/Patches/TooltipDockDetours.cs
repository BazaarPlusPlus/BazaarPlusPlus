#nullable enable
using System.Runtime.InteropServices;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.Runtime;
using Il2CppInterop.Runtime.Startup;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;

namespace BazaarPlusPlus.Android.Patches;

// A Harmony patch on an IL2CPP method only intercepts calls that come back through the generated
// managed stub. The game's own AOT code calls the native body directly, so the earlier position
// patches never ran. These detours sit on the native entry points instead, and each one re-docks
// the column after the game finished placing it.
internal static unsafe class TooltipDockDetours
{
    // CardTooltipController.PositionTooltip(Transform parent, Vector3 offset, bool parentInScreenSpace)
    // Vector3 is a three-float HFA, so ARM64 passes it in three float registers and the delegate
    // has to declare it as the struct itself. bool travels as one byte.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ControllerPositionNative(
        IntPtr controller,
        IntPtr parent,
        Vector3 offset,
        byte parentInScreenSpace,
        IntPtr method
    );

    // MobileTooltipPositioningStrategy.PositionTooltip(
    //     CardTooltipController controller, Transform parent, Vector3 offset, bool parentInScreenSpace)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void StrategyPositionNative(
        IntPtr receiver,
        IntPtr controller,
        IntPtr parent,
        Vector3 offset,
        byte parentInScreenSpace,
        IntPtr method
    );

    // MobileTooltipPositioningStrategy.PositionSecondaryTooltip(
    //     CardTooltipController controller, CardTooltipController primaryController)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SecondaryNative(
        IntPtr receiver,
        IntPtr controller,
        IntPtr primary,
        IntPtr method
    );

    // MobileTooltipPositioningStrategy.LatePositionAdjust(CardTooltipController controller)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void LateAdjustNative(IntPtr receiver, IntPtr controller, IntPtr method);

    // CardTooltipController.IsPointerOverTooltip() returning bool. The result travels in the low byte
    // of the return register, so it is read as a byte and never as a four-byte BOOL.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte IsOverTooltipNative(IntPtr controller, IntPtr method);

    // Static, so the delegates the native code calls stay alive for the process.
    private static readonly ControllerPositionNative ControllerReplacement = OnControllerPosition;
    private static readonly StrategyPositionNative StrategyReplacement = OnStrategyPosition;
    private static readonly SecondaryNative SecondaryReplacement = OnSecondaryPosition;
    private static readonly LateAdjustNative LateReplacement = OnLatePositionAdjust;
    private static readonly IsOverTooltipNative IsOverReplacement = OnIsPointerOverTooltip;

    private static readonly List<IDetour> Detours = new();
    private static readonly List<string> Installed = new();

    private static ControllerPositionNative? _controllerPosition;
    private static StrategyPositionNative? _strategyPosition;
    private static SecondaryNative? _secondaryPosition;
    private static LateAdjustNative? _lateAdjust;
    private static IsOverTooltipNative? _isOverTooltip;

    // The card that opened the panel. The position hooks receive it, the later hooks do not.
    private static IntPtr _anchor;

    // How long the remembered card stays usable. Without an expiry the pointer outlives the card
    // object, and every later read of a destroyed transform throws.
    private const float AnchorLifetimeSeconds = 3f;
    private static float _anchorAt;
    private static Transform? _anchorTransform;

    /// <summary>
    /// The card the current panel belongs to, or null when none was seen recently. Reused by the
    /// late hooks and by the per-frame safety net, neither of which receives it.
    /// </summary>
    public static Transform? Anchor
    {
        get
        {
            if (_anchorTransform == null || Time.unscaledTime - _anchorAt > AnchorLifetimeSeconds)
            {
                ClearAnchor();
                return null;
            }
            return _anchorTransform;
        }
    }

    private static long _positionHits;
    private static long _secondaryHits;
    private static long _lateHits;
    private static long _pointerHits;

    // Answers this hook replaced with "yes". Zero after pressing a mirrored panel means the game did
    // not ask this question on that path, so a different test is dismissing the tooltip.
    private static long _hoverOverrides;

    /// <summary>How many placement entry points this build was expected to expose.</summary>
    private const int ExpectedHooks = 5;

    /// <summary>
    /// True when every placement entry point was found and hooked, so the detours are the ones that
    /// write the position and the per-frame safety net can drop to a slow poll.
    /// </summary>
    public static bool AllInstalled => Installed.Count >= ExpectedHooks;

    /// <summary>Total placements seen by the hooks, across every entry point.</summary>
    public static long HitCount =>
        Interlocked.Read(ref _positionHits)
        + Interlocked.Read(ref _secondaryHits)
        + Interlocked.Read(ref _lateHits);

    /// <summary>
    /// True only when the hooks are installed <em>and</em> have actually fired. An installed detour
    /// that never runs intercepts nothing, so that case must keep the per-frame safety net.
    /// </summary>
    public static bool Intercepting => AllInstalled && HitCount > 0;

    public static BppLogField[] Summary() =>
        [
            ("tooltip_dock_position_hits", Interlocked.Read(ref _positionHits)),
            ("tooltip_dock_secondary_hits", Interlocked.Read(ref _secondaryHits)),
            ("tooltip_dock_late_hits", Interlocked.Read(ref _lateHits)),
            ("tooltip_dock_pointer_hits", Interlocked.Read(ref _pointerHits)),
            ("tooltip_dock_hover_overrides", Interlocked.Read(ref _hoverOverrides)),
            ("tooltip_dock_moves", TooltipPositionPatch.DockMoves),
            ("tooltip_dock_checked_frames", TooltipPositionPatch.CheckedFrames),
            ("tooltip_dock_anchor_known", _anchor == IntPtr.Zero ? 0 : 1),
            ("tooltip_dock_hooks", Installed.Count),
        ];

    public static IReadOnlyList<string> InstalledTargets() => Installed;

    /// <summary>
    /// Installs every hook it can find. A missing target is reported and skipped so one absent
    /// method never blocks the others.
    /// </summary>
    public static void Install()
    {
        if (_controllerPosition == null)
        {
            var target = Body(
                Il2CppClassPointerStore<CardTooltipController>.NativeClassPtr,
                "PositionTooltip",
                3,
                "CardTooltipController.PositionTooltip"
            );
            if (target != null)
            {
                var detour = Il2CppInteropRuntime.Instance.DetourProvider.Create(
                    target.Value,
                    ControllerReplacement
                );
                detour.Apply();
                Detours.Add(detour);
                _controllerPosition =
                    detour.GenerateTrampoline<ControllerPositionNative>()
                    ?? throw new InvalidOperationException(
                        "The CardTooltipController.PositionTooltip detour has no trampoline."
                    );
                Installed.Add("CardTooltipController.PositionTooltip");
            }
        }

        if (_strategyPosition == null)
        {
            var target = Body(
                Il2CppClassPointerStore<MobileTooltipPositioningStrategy>.NativeClassPtr,
                "PositionTooltip",
                4,
                "MobileTooltipPositioningStrategy.PositionTooltip"
            );
            if (target != null)
            {
                var detour = Il2CppInteropRuntime.Instance.DetourProvider.Create(
                    target.Value,
                    StrategyReplacement
                );
                detour.Apply();
                Detours.Add(detour);
                _strategyPosition =
                    detour.GenerateTrampoline<StrategyPositionNative>()
                    ?? throw new InvalidOperationException(
                        "The MobileTooltipPositioningStrategy.PositionTooltip detour has no trampoline."
                    );
                Installed.Add("MobileTooltipPositioningStrategy.PositionTooltip");
            }
        }

        if (_secondaryPosition == null)
        {
            var target = Body(
                Il2CppClassPointerStore<MobileTooltipPositioningStrategy>.NativeClassPtr,
                "PositionSecondaryTooltip",
                2,
                "MobileTooltipPositioningStrategy.PositionSecondaryTooltip"
            );
            if (target != null)
            {
                var detour = Il2CppInteropRuntime.Instance.DetourProvider.Create(
                    target.Value,
                    SecondaryReplacement
                );
                detour.Apply();
                Detours.Add(detour);
                _secondaryPosition =
                    detour.GenerateTrampoline<SecondaryNative>()
                    ?? throw new InvalidOperationException(
                        "The PositionSecondaryTooltip detour has no trampoline."
                    );
                Installed.Add("MobileTooltipPositioningStrategy.PositionSecondaryTooltip");
            }
        }

        if (_lateAdjust == null)
        {
            var target = Body(
                Il2CppClassPointerStore<MobileTooltipPositioningStrategy>.NativeClassPtr,
                "LatePositionAdjust",
                1,
                "MobileTooltipPositioningStrategy.LatePositionAdjust"
            );
            if (target != null)
            {
                var detour = Il2CppInteropRuntime.Instance.DetourProvider.Create(
                    target.Value,
                    LateReplacement
                );
                detour.Apply();
                Detours.Add(detour);
                _lateAdjust =
                    detour.GenerateTrampoline<LateAdjustNative>()
                    ?? throw new InvalidOperationException(
                        "The LatePositionAdjust detour has no trampoline."
                    );
                Installed.Add("MobileTooltipPositioningStrategy.LatePositionAdjust");
            }
        }

        if (_isOverTooltip == null)
        {
            var target = Body(
                Il2CppClassPointerStore<CardTooltipController>.NativeClassPtr,
                "IsPointerOverTooltip",
                0,
                "CardTooltipController.IsPointerOverTooltip"
            );
            if (target != null)
            {
                var detour = Il2CppInteropRuntime.Instance.DetourProvider.Create(
                    target.Value,
                    IsOverReplacement
                );
                detour.Apply();
                Detours.Add(detour);
                _isOverTooltip =
                    detour.GenerateTrampoline<IsOverTooltipNative>()
                    ?? throw new InvalidOperationException(
                        "The CardTooltipController.IsPointerOverTooltip detour has no trampoline."
                    );
                Installed.Add("CardTooltipController.IsPointerOverTooltip");
            }
        }
    }

    /// <summary>Resolves a native method body, reporting instead of throwing when it is absent.</summary>
    private static IntPtr? Body(
        IntPtr nativeClass,
        string methodName,
        int parameterCount,
        string description
    )
    {
        try
        {
            var definition = IL2CPP.il2cpp_class_get_method_from_name(
                nativeClass,
                methodName,
                parameterCount
            );
            if (definition == IntPtr.Zero)
            {
                AndroidPatchHost.ReportProbeError(
                    "tooltip_dock_missing",
                    new MissingMethodException(description)
                );
                return null;
            }
            var entry = UnityVersionHandler.Wrap((Il2CppMethodInfo*)definition).MethodPointer;
            if (entry != IntPtr.Zero)
                return entry;
            AndroidPatchHost.ReportProbeError(
                "tooltip_dock_no_body",
                new InvalidOperationException(description + " has no native body.")
            );
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_dock_resolve", exception);
        }
        return null;
    }

    // No managed exception may escape a native callback.
    private static void OnControllerPosition(
        IntPtr controller,
        IntPtr parent,
        Vector3 offset,
        byte parentInScreenSpace,
        IntPtr method
    )
    {
        try
        {
            _controllerPosition?.Invoke(controller, parent, offset, parentInScreenSpace, method);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_dock_original", exception);
        }
        Interlocked.Increment(ref _positionHits);
        if (parent != IntPtr.Zero)
            Remember(parent);
        Dock(controller, parent == IntPtr.Zero ? null : Anchor);
    }

    private static void OnStrategyPosition(
        IntPtr receiver,
        IntPtr controller,
        IntPtr parent,
        Vector3 offset,
        byte parentInScreenSpace,
        IntPtr method
    )
    {
        try
        {
            _strategyPosition?.Invoke(
                receiver,
                controller,
                parent,
                offset,
                parentInScreenSpace,
                method
            );
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_dock_original", exception);
        }
        Interlocked.Increment(ref _positionHits);
        if (parent != IntPtr.Zero)
            Remember(parent);
        Dock(controller, parent == IntPtr.Zero ? null : Anchor);
    }

    private static void OnSecondaryPosition(
        IntPtr receiver,
        IntPtr controller,
        IntPtr primary,
        IntPtr method
    )
    {
        try
        {
            _secondaryPosition?.Invoke(receiver, controller, primary, method);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_dock_original", exception);
        }
        Interlocked.Increment(ref _secondaryHits);
        // Only the column being placed is docked here; the primary has its own hook.
        Dock(controller, Anchor);
    }

    private static void OnLatePositionAdjust(IntPtr receiver, IntPtr controller, IntPtr method)
    {
        try
        {
            _lateAdjust?.Invoke(receiver, controller, method);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_dock_original", exception);
        }
        Interlocked.Increment(ref _lateHits);
        if (TooltipPositionPatch.NeedsLatePlacement(controller))
            Dock(controller, Anchor, false);
    }

    // The game's hover test is what decides whether a press on the panel starts a drag (scrolling the
    // detail text) or dismisses it. It answers for the edge the game placed, and a mirrored column is
    // no longer there, so pressing the panel reads as "outside" and closes it. A true answer is kept
    // as it is; only the wrong "no" is replaced by the live rect.
    private static byte OnIsPointerOverTooltip(IntPtr controller, IntPtr method)
    {
        byte original = 0;
        try
        {
            original = _isOverTooltip?.Invoke(controller, method) ?? 0;
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_dock_original", exception);
        }
        Interlocked.Increment(ref _pointerHits);
        if (original != 0)
            return original;
        try
        {
            if (TooltipPositionPatch.PointerOverDockedColumn(controller) != true)
                return 0;
            Interlocked.Increment(ref _hoverOverrides);
            return 1;
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_dock_pointer", exception);
            return 0;
        }
    }

    private static void Remember(IntPtr parent)
    {
        try
        {
            _anchorTransform = new Transform(parent);
            _anchor = parent;
            _anchorAt = Time.unscaledTime;
        }
        catch (Exception exception)
        {
            ClearAnchor();
            AndroidPatchHost.ReportProbeError("tooltip_dock_anchor", exception);
        }
    }

    internal static void ClearAnchor()
    {
        _anchor = IntPtr.Zero;
        _anchorTransform = null;
        _anchorAt = 0f;
    }

    private static void Dock(IntPtr controllerPointer, Transform? anchor, bool placement = true)
    {
        // A placement just happened, so the frames right after it are worth checking frame by frame:
        // the game usually re-lays this column out once or twice more while it opens.
        // LatePositionAdjust also runs when idle. It must not keep the settle window open.
        if (placement)
            TooltipPositionPatch.ArmSettle();
        if (controllerPointer == IntPtr.Zero)
            return;
        try
        {
            TooltipPositionPatch.Apply(
                new CardTooltipController(controllerPointer),
                anchor,
                placement
            );
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("tooltip_dock_apply", exception);
        }
    }
}
