#nullable enable
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;

namespace BazaarPlusPlus.Android.Game;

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

    public static (int Width, int Height) AlignSystemSize(
        int systemWidth,
        int systemHeight,
        int currentWidth,
        int currentHeight
    )
    {
        if (systemWidth <= 0 || systemHeight <= 0)
            return (currentWidth, currentHeight);
        return currentWidth >= currentHeight
            ? (Math.Max(systemWidth, systemHeight), Math.Min(systemWidth, systemHeight))
            : (Math.Min(systemWidth, systemHeight), Math.Max(systemWidth, systemHeight));
    }

    public static bool Matches(int widthA, int heightA, int widthB, int heightB) =>
        Math.Abs(widthA - widthB) <= DimensionTolerancePx
        && Math.Abs(heightA - heightB) <= DimensionTolerancePx;

    public static float ComputeScaleRatio(int width, int height, int nativeWidth, int nativeHeight)
    {
        if (width <= 0 || height <= 0 || nativeWidth <= 0 || nativeHeight <= 0)
            return 1f;
        if (width == nativeWidth && height == nativeHeight)
            return 1f;
        var ratio = Math.Min((float)width / nativeWidth, (float)height / nativeHeight);
        if (!float.IsFinite(ratio) || ratio <= 0f)
            return 1f;
        return Math.Clamp(ratio, MinScaleRatio, 1f);
    }
}

internal sealed class AndroidBackbufferState(
    long maxPixels = AndroidBackbufferPolicy.DefaultMaxBackbufferPixels
)
{
    private readonly long _maxPixels =
        maxPixels > 0 ? maxPixels : AndroidBackbufferPolicy.DefaultMaxBackbufferPixels;
    private int _nativeWidth;
    private int _nativeHeight;
    private int _nativeSystemWidth;
    private int _nativeSystemHeight;
    private int _lastAppliedWidth;
    private int _lastAppliedHeight;
    private int _priorAppliedWidth;
    private int _priorAppliedHeight;
    private bool _hasFixedSurface;
    private bool _observedApplied;
    private int _attemptsForNative;
    private float _scaleRatio = 1f;

    public float ScaleRatio => _scaleRatio;

    public bool IsAwaitingConfirmation => _lastAppliedWidth > 0 && !_observedApplied;

    public AndroidBackbufferDecision Evaluate(
        int currentWidth,
        int currentHeight,
        int systemWidth,
        int systemHeight
    )
    {
        if (currentWidth <= 0 || currentHeight <= 0)
            return new(false, 0, 0, _nativeWidth, _nativeHeight, _scaleRatio);

        var hasValidSystem = systemWidth > 0 && systemHeight > 0;
        var (sysAlignedW, sysAlignedH) = hasValidSystem
            ? AndroidBackbufferPolicy.AlignSystemSize(
                systemWidth,
                systemHeight,
                currentWidth,
                currentHeight
            )
            : (_nativeSystemWidth, _nativeSystemHeight);

        var matchesApplied =
            _lastAppliedWidth > 0
            && AndroidBackbufferPolicy.Matches(
                currentWidth,
                currentHeight,
                _lastAppliedWidth,
                _lastAppliedHeight
            );
        var matchesAppliedRotated =
            _lastAppliedWidth > 0
            && AndroidBackbufferPolicy.Matches(
                currentWidth,
                currentHeight,
                _lastAppliedHeight,
                _lastAppliedWidth
            );
        var matchesPriorApplied =
            _priorAppliedWidth > 0
            && AndroidBackbufferPolicy.Matches(
                currentWidth,
                currentHeight,
                _priorAppliedWidth,
                _priorAppliedHeight
            );

        if (_nativeWidth <= 0 || _nativeHeight <= 0)
        {
            AdoptFreshNative(
                currentWidth,
                currentHeight,
                sysAlignedW,
                sysAlignedH,
                clearFixed: true
            );
        }
        else if (
            hasValidSystem
            && _nativeSystemWidth > 0
            && _nativeSystemHeight > 0
            && (sysAlignedW != _nativeSystemWidth || sysAlignedH != _nativeSystemHeight)
        )
        {
            var isPureRotation =
                sysAlignedW == _nativeSystemHeight && sysAlignedH == _nativeSystemWidth;
            if (isPureRotation && matchesAppliedRotated)
            {
                // Preserve exact windowed/inset aspect ratio across 90-degree rotation.
                (_nativeWidth, _nativeHeight) = (_nativeHeight, _nativeWidth);
                _nativeSystemWidth = sysAlignedW;
                _nativeSystemHeight = sysAlignedH;
                _priorAppliedWidth = 0;
                _priorAppliedHeight = 0;
                _lastAppliedWidth = currentWidth;
                _lastAppliedHeight = currentHeight;
                _hasFixedSurface = true;
                _observedApplied = true;
                _attemptsForNative = 0;
            }
            else if (
                _hasFixedSurface && (matchesApplied || matchesAppliedRotated || matchesPriorApplied)
            )
            {
                // Physical display changed (fold/unfold) while SurfaceHolder remained pinned to our fixed size.
                var pinnedW = matchesApplied ? _lastAppliedWidth : currentWidth;
                var pinnedH = matchesApplied ? _lastAppliedHeight : currentHeight;
                _nativeWidth = sysAlignedW;
                _nativeHeight = sysAlignedH;
                _nativeSystemWidth = sysAlignedW;
                _nativeSystemHeight = sysAlignedH;
                _priorAppliedWidth = pinnedW;
                _priorAppliedHeight = pinnedH;
                _lastAppliedWidth = 0;
                _lastAppliedHeight = 0;
                _observedApplied = false;
                _attemptsForNative = 0;
            }
            else
            {
                // Platform resized the window to the new display geometry.
                AdoptFreshNative(
                    currentWidth,
                    currentHeight,
                    sysAlignedW,
                    sysAlignedH,
                    clearFixed: true
                );
            }
        }
        else
        {
            if (hasValidSystem && (_nativeSystemWidth <= 0 || _nativeSystemHeight <= 0))
            {
                _nativeSystemWidth = sysAlignedW;
                _nativeSystemHeight = sysAlignedH;
            }

            if (matchesApplied)
            {
                _observedApplied = true;
                _hasFixedSurface = true;
                _priorAppliedWidth = 0;
                _priorAppliedHeight = 0;
            }
            else if (
                !AndroidBackbufferPolicy.Matches(
                    currentWidth,
                    currentHeight,
                    _nativeWidth,
                    _nativeHeight
                ) && !matchesPriorApplied
            )
            {
                // Window resized externally on the same display (split-screen, freeform, inset change).
                AdoptFreshNative(
                    currentWidth,
                    currentHeight,
                    _nativeSystemWidth,
                    _nativeSystemHeight,
                    clearFixed: true
                );
            }
        }

        var (targetW, targetH) = AndroidBackbufferPolicy.ComputeTargetSize(
            _nativeWidth,
            _nativeHeight,
            _maxPixels
        );
        var targetNeedsScaling = targetW != _nativeWidth || targetH != _nativeHeight;
        var withinBudget = !targetNeedsScaling || (long)currentWidth * currentHeight <= _maxPixels;
        var alreadyAtTarget =
            (currentWidth == targetW && currentHeight == targetH)
            || (
                matchesApplied
                && AndroidBackbufferPolicy.Matches(currentWidth, currentHeight, targetW, targetH)
                && withinBudget
            );

        if (alreadyAtTarget)
        {
            if (targetNeedsScaling || matchesApplied)
            {
                _lastAppliedWidth = currentWidth;
                _lastAppliedHeight = currentHeight;
                _observedApplied = true;
                _priorAppliedWidth = 0;
                _priorAppliedHeight = 0;
            }
            _scaleRatio = AndroidBackbufferPolicy.ComputeScaleRatio(
                currentWidth,
                currentHeight,
                _nativeWidth,
                _nativeHeight
            );
            return new(false, targetW, targetH, _nativeWidth, _nativeHeight, _scaleRatio);
        }

        var canAttempt =
            _lastAppliedWidth != targetW
            || _lastAppliedHeight != targetH
            || (
                _observedApplied && _attemptsForNative < AndroidBackbufferPolicy.MaxReapplyAttempts
            );

        // Always report the actual live ratio until Screen.width/height reflects SetResolution.
        _scaleRatio = AndroidBackbufferPolicy.ComputeScaleRatio(
            currentWidth,
            currentHeight,
            _nativeWidth,
            _nativeHeight
        );

        if (!canAttempt)
            return new(false, targetW, targetH, _nativeWidth, _nativeHeight, _scaleRatio);

        _lastAppliedWidth = targetW;
        _lastAppliedHeight = targetH;
        _observedApplied = false;
        _hasFixedSurface = true;
        _attemptsForNative++;
        return new(true, targetW, targetH, _nativeWidth, _nativeHeight, _scaleRatio);
    }

    private void AdoptFreshNative(
        int width,
        int height,
        int sysWidth,
        int sysHeight,
        bool clearFixed
    )
    {
        _nativeWidth = width;
        _nativeHeight = height;
        _nativeSystemWidth = sysWidth;
        _nativeSystemHeight = sysHeight;
        _lastAppliedWidth = 0;
        _lastAppliedHeight = 0;
        _priorAppliedWidth = 0;
        _priorAppliedHeight = 0;
        _observedApplied = false;
        _attemptsForNative = 0;
        if (clearFixed)
            _hasFixedSurface = false;
    }

    public void MarkApplyFailed(int currentWidth, int currentHeight)
    {
        _observedApplied = false;
        _hasFixedSurface = _priorAppliedWidth > 0;
        _scaleRatio = AndroidBackbufferPolicy.ComputeScaleRatio(
            currentWidth,
            currentHeight,
            _nativeWidth,
            _nativeHeight
        );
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
        if (
            !_hasFixedSurface
            || currentWidth <= 0
            || currentHeight <= 0
            || _nativeWidth <= 0
            || _nativeHeight <= 0
            || _lastAppliedWidth <= 0
        )
            return false;

        if ((currentWidth >= currentHeight) != (_nativeWidth >= _nativeHeight))
            return false;

        if (
            !AndroidBackbufferPolicy.Matches(
                currentWidth,
                currentHeight,
                _lastAppliedWidth,
                _lastAppliedHeight
            ) || (currentWidth == _nativeWidth && currentHeight == _nativeHeight)
        )
            return false;

        if (_nativeSystemWidth > 0 && _nativeSystemHeight > 0)
        {
            if (systemWidth <= 0 || systemHeight <= 0)
                return false;
            var (sysAlignedW, sysAlignedH) = AndroidBackbufferPolicy.AlignSystemSize(
                systemWidth,
                systemHeight,
                currentWidth,
                currentHeight
            );
            if (sysAlignedW != _nativeSystemWidth || sysAlignedH != _nativeSystemHeight)
                return false;
        }

        restoreWidth = _nativeWidth;
        restoreHeight = _nativeHeight;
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
        if (_disposed)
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
            try
            {
                Screen.SetResolution(
                    decision.TargetWidth,
                    decision.TargetHeight,
                    Screen.fullScreenMode
                );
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
        _scaleRatio = 1f;
        Interlocked.CompareExchange(ref _active, null, this);
    }
}
