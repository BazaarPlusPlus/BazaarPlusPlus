#nullable enable
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;

namespace BazaarPlusPlus.Android.Game;

internal readonly record struct PixelSize(int Width, int Height)
{
    public static PixelSize Invalid => default;

    public bool IsValid => Width > 0 && Height > 0;

    public long Area => (long)Width * Height;

    public PixelSize Transposed => new(Height, Width);

    public bool SameOrientation(PixelSize other) =>
        (Width >= Height) == (other.Width >= other.Height);

    public bool MatchesApprox(PixelSize other) =>
        IsValid
        && other.IsValid
        && Math.Abs(Width - other.Width) <= AndroidBackbufferPolicy.DimensionTolerancePx
        && Math.Abs(Height - other.Height) <= AndroidBackbufferPolicy.DimensionTolerancePx;
}

internal readonly record struct AndroidBackbufferDecision(
    bool ShouldApply,
    int TargetWidth,
    int TargetHeight,
    int NativeWidth,
    int NativeHeight,
    float ScaleRatio
);

internal static class AndroidBackbufferPolicy
{
    public const long DefaultMaxBackbufferPixels = 3_570_000;
    public const float MinScaleRatio = 0.25f;
    public const int DimensionTolerancePx = 2;
    public const int MaxReapplyAttempts = 3;

    public static (int Width, int Height) ComputeTargetSize(
        int nativeWidth,
        int nativeHeight,
        long maxPixels = DefaultMaxBackbufferPixels
    )
    {
        if (nativeWidth <= 0 || nativeHeight <= 0)
            return (Math.Max(0, nativeWidth), Math.Max(0, nativeHeight));
        if (maxPixels <= 0)
            return (nativeWidth, nativeHeight);

        var nativePixels = (long)nativeWidth * nativeHeight;
        if (nativePixels <= maxPixels)
            return (nativeWidth, nativeHeight);

        var minW = Math.Min(2, nativeWidth);
        var minH = Math.Min(2, nativeHeight);
        if (maxPixels <= (long)minW * minH)
            return (minW, minH);

        var scale = Math.Sqrt((double)maxPixels / nativePixels);
        var targetW = QuantizeDimension(nativeWidth * scale, minW, nativeWidth);
        var targetH = QuantizeDimension(nativeHeight * scale, minH, nativeHeight);

        var aspect = (double)nativeHeight / nativeWidth;
        while ((long)targetW * targetH > maxPixels && (targetW > minW || targetH > minH))
        {
            if (targetW >= targetH && targetW > minW)
            {
                targetW = Math.Max(minW, targetW - 2);
                var scaledH = QuantizeDimension(targetW * aspect, minH, nativeHeight);
                targetH = Math.Min(targetH, scaledH);
            }
            else if (targetH > minH)
            {
                targetH = Math.Max(minH, targetH - 2);
                var scaledW = QuantizeDimension(targetH / aspect, minW, nativeWidth);
                targetW = Math.Min(targetW, scaledW);
            }
            else
            {
                break;
            }
        }

        return (targetW, targetH);
    }

    private static int QuantizeDimension(double value, int min, int max)
    {
        var rounded = (int)Math.Round(value);
        var aligned = min >= 2 ? (rounded & ~1) : rounded;
        return Math.Clamp(aligned, min, max);
    }

    public static PixelSize AlignSystemSize(PixelSize system, PixelSize current)
    {
        if (!system.IsValid)
            return PixelSize.Invalid;
        return current.Width >= current.Height
            ? new(Math.Max(system.Width, system.Height), Math.Min(system.Width, system.Height))
            : new(Math.Min(system.Width, system.Height), Math.Max(system.Width, system.Height));
    }

    public static float ComputeScaleRatio(PixelSize current, PixelSize native)
    {
        if (!current.IsValid || !native.IsValid)
            return 1f;
        if (current == native)
            return 1f;
        var ratio = Math.Min(
            (float)current.Width / native.Width,
            (float)current.Height / native.Height
        );
        if (!float.IsFinite(ratio) || ratio <= 0f)
            return 1f;
        return Math.Clamp(ratio, MinScaleRatio, 1f);
    }
}

internal sealed class AndroidBackbufferState(
    long maxPixels = AndroidBackbufferPolicy.DefaultMaxBackbufferPixels
)
{
    private const int SupersededRequestWindowTicks = 3;

    private readonly long _maxPixels =
        maxPixels > 0 ? maxPixels : AndroidBackbufferPolicy.DefaultMaxBackbufferPixels;
    private PixelSize _native;
    private PixelSize _display;
    private PixelSize _requested;
    private PixelSize _observed;
    private PixelSize _priorSurface;
    private PixelSize _supersededRequest;
    private int _supersededTicksLeft;
    private bool _hasFixedSurface;
    private int _attemptsForNative;
    private float _scaleRatio = 1f;

    public float ScaleRatio => _scaleRatio;

    public bool IsAwaitingConfirmation => _requested.IsValid && !_observed.IsValid;

    public AndroidBackbufferDecision Evaluate(
        int currentWidth,
        int currentHeight,
        int systemWidth,
        int systemHeight
    )
    {
        var current = new PixelSize(currentWidth, currentHeight);
        if (!current.IsValid)
            return new(false, 0, 0, _native.Width, _native.Height, _scaleRatio);

        var alignedDisplay = AndroidBackbufferPolicy.AlignSystemSize(
            new(systemWidth, systemHeight),
            current
        );
        // Never mutate geometry baselines or issue SetResolution while Display is unavailable.
        if (!alignedDisplay.IsValid)
        {
            var ratioBase =
                _native.IsValid
                && _requested.IsValid
                && current.MatchesApprox(_requested.Transposed)
                    ? _native.Transposed
                    : _native;
            _scaleRatio = ratioBase.IsValid
                ? AndroidBackbufferPolicy.ComputeScaleRatio(current, ratioBase)
                : 1f;
            return new(false, 0, 0, _native.Width, _native.Height, _scaleRatio);
        }

        var matchesRequested = _requested.IsValid && current.MatchesApprox(_requested);
        var matchesRequestedRotated =
            _requested.IsValid && current.MatchesApprox(_requested.Transposed);
        var matchesPrior = _priorSurface.IsValid && current.MatchesApprox(_priorSurface);
        var matchesSuperseded =
            _supersededTicksLeft > 0
            && _supersededRequest.IsValid
            && current.MatchesApprox(_supersededRequest);

        if (_supersededTicksLeft > 0)
        {
            _supersededTicksLeft--;
            if (_supersededTicksLeft == 0)
                _supersededRequest = PixelSize.Invalid;
        }

        var supersededHit = false;

        if (!_native.IsValid)
        {
            AdoptFreshNative(current, alignedDisplay, clearFixed: true);
        }
        else if (alignedDisplay != _display)
        {
            var unconfirmedRequest =
                _requested.IsValid
                && !_observed.IsValid
                && !matchesRequested
                && !matchesRequestedRotated
                    ? _requested
                    : PixelSize.Invalid;
            var isPureRotation = alignedDisplay == _display.Transposed;
            if (isPureRotation && matchesRequestedRotated)
            {
                // Preserve exact windowed/inset aspect ratio across 90-degree rotation.
                _native = _native.Transposed;
                _display = alignedDisplay;
                _requested = _requested.Transposed;
                _observed = current;
                _priorSurface = PixelSize.Invalid;
                _supersededRequest = PixelSize.Invalid;
                _supersededTicksLeft = 0;
                _hasFixedSurface = true;
                _attemptsForNative = 0;
            }
            else if (
                _hasFixedSurface && (matchesRequested || matchesRequestedRotated || matchesPrior)
            )
            {
                // Physical display changed (fold/unfold) while SurfaceHolder remained pinned to our fixed size.
                _native = alignedDisplay;
                _display = alignedDisplay;
                _priorSurface = current;
                _requested = PixelSize.Invalid;
                _observed = PixelSize.Invalid;
                _attemptsForNative = 0;
                if (unconfirmedRequest.IsValid)
                {
                    _supersededRequest = unconfirmedRequest;
                    _supersededTicksLeft = SupersededRequestWindowTicks;
                }
            }
            else
            {
                AdoptFreshNative(current, alignedDisplay, clearFixed: true);
                if (unconfirmedRequest.IsValid)
                {
                    _supersededRequest = unconfirmedRequest;
                    _supersededTicksLeft = SupersededRequestWindowTicks;
                }
            }
        }
        else if (matchesRequested)
        {
            _observed = current;
            _hasFixedSurface = true;
            _priorSurface = PixelSize.Invalid;
        }
        else if (matchesSuperseded)
        {
            // A late readback from a superseded display-switch request arrived; discard it and re-converge on _native.
            _supersededRequest = PixelSize.Invalid;
            _supersededTicksLeft = 0;
            _observed = PixelSize.Invalid;
            _priorSurface = current;
            supersededHit = true;
        }
        else if (!_hasFixedSurface)
        {
            if (current != _native)
                AdoptFreshNative(current, alignedDisplay, clearFixed: true);
        }
        else if (!matchesPrior && current != _native && !current.MatchesApprox(_native))
        {
            // Window resized externally on the same display (split-screen, freeform, inset change).
            AdoptFreshNative(current, alignedDisplay, clearFixed: true);
        }

        var (targetW, targetH) = AndroidBackbufferPolicy.ComputeTargetSize(
            _native.Width,
            _native.Height,
            _maxPixels
        );
        var target = new PixelSize(targetW, targetH);
        var targetNeedsScaling = target != _native;
        var withinBudget = !targetNeedsScaling || current.Area <= _maxPixels;
        var alreadyAtTarget =
            current == target
            || (matchesRequested && current.MatchesApprox(target) && withinBudget);

        if (alreadyAtTarget)
        {
            if (targetNeedsScaling || matchesRequested)
            {
                _requested = target;
                _observed = current;
                _hasFixedSurface = true;
                _priorSurface = PixelSize.Invalid;
            }
            else if (
                _hasFixedSurface
                && _priorSurface.IsValid
                && current == target
                && !_requested.IsValid
            )
            {
                // Returning to a display whose target already matches our still-pinned surface (e.g. T/N -> T/C -> T/N).
                _requested = target;
                _observed = current;
                _priorSurface = PixelSize.Invalid;
            }
            _scaleRatio = AndroidBackbufferPolicy.ComputeScaleRatio(current, _native);
            return new(
                false,
                target.Width,
                target.Height,
                _native.Width,
                _native.Height,
                _scaleRatio
            );
        }

        var canAttempt =
            _attemptsForNative < AndroidBackbufferPolicy.MaxReapplyAttempts
            && (supersededHit || _requested != target || _observed.IsValid);

        // Always report the actual live ratio until Screen.width/height reflects SetResolution.
        _scaleRatio = AndroidBackbufferPolicy.ComputeScaleRatio(current, _native);

        if (!canAttempt)
            return new(
                false,
                target.Width,
                target.Height,
                _native.Width,
                _native.Height,
                _scaleRatio
            );

        _priorSurface = current;
        _requested = target;
        _observed = PixelSize.Invalid;
        _hasFixedSurface = true;
        _attemptsForNative++;
        return new(true, target.Width, target.Height, _native.Width, _native.Height, _scaleRatio);
    }

    private void AdoptFreshNative(PixelSize size, PixelSize display, bool clearFixed)
    {
        _native = size;
        _display = display;
        _requested = PixelSize.Invalid;
        _observed = PixelSize.Invalid;
        _priorSurface = PixelSize.Invalid;
        _supersededRequest = PixelSize.Invalid;
        _supersededTicksLeft = 0;
        _attemptsForNative = 0;
        if (clearFixed)
            _hasFixedSurface = false;
    }

    public void MarkApplyFailed(int currentWidth, int currentHeight)
    {
        var current = new PixelSize(currentWidth, currentHeight);
        _observed = PixelSize.Invalid;
        _hasFixedSurface = _priorSurface.IsValid && _priorSurface != _native;
        _scaleRatio = _native.IsValid
            ? AndroidBackbufferPolicy.ComputeScaleRatio(current, _native)
            : 1f;
    }

    public bool TryGetRestoreSize(
        int currentWidth,
        int currentHeight,
        int systemWidth,
        int systemHeight,
        out int restoreWidth,
        out int restoreHeight
    )
    {
        restoreWidth = 0;
        restoreHeight = 0;
        var current = new PixelSize(currentWidth, currentHeight);
        if (
            !_hasFixedSurface
            || !current.IsValid
            || !_native.IsValid
            || !_display.IsValid
            || !_requested.IsValid
        )
            return false;

        if (!current.SameOrientation(_native) || current == _native)
            return false;

        var matchesOurs =
            (_observed.IsValid && current.MatchesApprox(_observed))
            || current.MatchesApprox(_requested);
        if (!matchesOurs)
            return false;

        var alignedDisplay = AndroidBackbufferPolicy.AlignSystemSize(
            new(systemWidth, systemHeight),
            current
        );
        if (!alignedDisplay.IsValid || alignedDisplay != _display)
            return false;

        restoreWidth = _native.Width;
        restoreHeight = _native.Height;
        return true;
    }
}

internal sealed class AndroidBackbufferScale : IDisposable
{
    private const float CheckIntervalSeconds = 1f;
    private const int RapidConfirmFrames = 3;
    private static volatile AndroidBackbufferScale? _active;

    private readonly AndroidBackbufferState _state = new();
    private volatile float _scaleRatio = 1f;
    private bool _hasTicked;
    private float _lastTick;
    private float _nextTick;
    private int _rapidConfirmRemaining;
    private bool _loggedSettled;
    private bool _disposed;

    public AndroidBackbufferScale()
    {
        _active = this;
    }

    public static float CurrentScaleRatio => _active?._scaleRatio ?? 1f;

    public void Tick(float now)
    {
        if (_disposed || !ReferenceEquals(_active, this))
            return;
        if (_rapidConfirmRemaining <= 0 && _hasTicked && now < _nextTick && now >= _lastTick)
            return;
        if (_rapidConfirmRemaining > 0)
            _rapidConfirmRemaining--;
        _hasTicked = true;
        _lastTick = now;
        _nextTick = now + CheckIntervalSeconds;

        int curW;
        int curH;
        int sysW;
        int sysH;
        try
        {
            curW = Screen.width;
            curH = Screen.height;
            if (curW <= 0 || curH <= 0)
                return;

            var display = Display.main;
            var hasDisplay = display is { WasCollected: false } && display != null;
            sysW = hasDisplay ? display!.systemWidth : 0;
            sysH = hasDisplay ? display!.systemHeight : 0;
        }
        catch (Exception)
        {
            return;
        }

        var decision = _state.Evaluate(curW, curH, sysW, sysH);
        _scaleRatio = decision.ScaleRatio;

        if (decision.ShouldApply)
        {
            var applied = false;
            try
            {
                Screen.SetResolution(
                    decision.TargetWidth,
                    decision.TargetHeight,
                    Screen.fullScreenMode
                );
                applied = true;
            }
            catch (Exception ex)
            {
                _rapidConfirmRemaining = 0;
                _state.MarkApplyFailed(curW, curH);
                _scaleRatio = _state.ScaleRatio;
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Android,
                        "android.graphics.backbuffer_scale"
                    ),
                    ("action", "set_resolution_failed"),
                    ("target_w", decision.TargetWidth),
                    ("target_h", decision.TargetHeight),
                    ("error", ex.Message)
                );
            }
            if (applied)
            {
                _rapidConfirmRemaining = RapidConfirmFrames;
                _loggedSettled = false;
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Android,
                        "android.graphics.backbuffer_scale"
                    ),
                    ("action", "set_resolution"),
                    ("sys_w", sysW),
                    ("sys_h", sysH),
                    ("before_w", curW),
                    ("before_h", curH),
                    ("native_w", decision.NativeWidth),
                    ("native_h", decision.NativeHeight),
                    ("target_w", decision.TargetWidth),
                    ("target_h", decision.TargetHeight),
                    ("ratio", Math.Round(decision.ScaleRatio, 4)),
                    ("dpi", Math.Round(Screen.dpi, 1))
                );
            }
        }
        else if (!_state.IsAwaitingConfirmation)
        {
            _rapidConfirmRemaining = 0;
            if (!_loggedSettled)
            {
                _loggedSettled = true;
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Android,
                        "android.graphics.backbuffer_scale"
                    ),
                    ("action", "settled"),
                    ("sys_w", sysW),
                    ("sys_h", sysH),
                    ("screen_w", curW),
                    ("screen_h", curH),
                    ("native_w", decision.NativeWidth),
                    ("native_h", decision.NativeHeight),
                    ("ratio", Math.Round(decision.ScaleRatio, 4)),
                    ("dpi", Math.Round(Screen.dpi, 1))
                );
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var wasActive = ReferenceEquals(Interlocked.CompareExchange(ref _active, null, this), this);
        if (wasActive)
        {
            try
            {
                var display = Display.main;
                var hasDisplay = display is { WasCollected: false } && display != null;
                var sysW = hasDisplay ? display!.systemWidth : 0;
                var sysH = hasDisplay ? display!.systemHeight : 0;
                if (
                    _state.TryGetRestoreSize(
                        Screen.width,
                        Screen.height,
                        sysW,
                        sysH,
                        out var restoreW,
                        out var restoreH
                    )
                )
                    Screen.SetResolution(restoreW, restoreH, Screen.fullScreenMode);
            }
            catch (Exception) { }
        }
        _scaleRatio = 1f;
    }
}
