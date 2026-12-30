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

        var scale = Math.Sqrt((double)maxPixels / nativePixels);
        var targetW = Math.Clamp(((int)Math.Round(nativeWidth * scale)) & ~1, 2, nativeWidth);
        var targetH = Math.Clamp(((int)Math.Round(nativeHeight * scale)) & ~1, 2, nativeHeight);

        var aspect = (double)nativeHeight / nativeWidth;
        while ((long)targetW * targetH > maxPixels && (targetW > 2 || targetH > 2))
        {
            if (targetW >= targetH && targetW > 2)
            {
                targetW -= 2;
                var scaledH = Math.Clamp(((int)Math.Round(targetW * aspect)) & ~1, 2, nativeHeight);
                targetH = Math.Min(targetH, scaledH);
            }
            else if (targetH > 2)
            {
                targetH -= 2;
                var scaledW = Math.Clamp(((int)Math.Round(targetH / aspect)) & ~1, 2, nativeWidth);
                targetW = Math.Min(targetW, scaledW);
            }
            else
            {
                break;
            }
        }

        return (targetW, targetH);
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
        if (Matches(width, height, nativeWidth, nativeHeight))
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
    private bool _appliedByUs;
    private bool _observedApplied;
    private int _attemptsForNative;
    private float _scaleRatio = 1f;

    public float ScaleRatio => _scaleRatio;

    public AndroidBackbufferDecision Evaluate(
        int currentWidth,
        int currentHeight,
        int systemWidth,
        int systemHeight
    )
    {
        if (currentWidth <= 0 || currentHeight <= 0)
            return new(false, 0, 0, _nativeWidth, _nativeHeight, _scaleRatio);

        var (sysAlignedW, sysAlignedH) = AndroidBackbufferPolicy.AlignSystemSize(
            systemWidth,
            systemHeight,
            currentWidth,
            currentHeight
        );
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
        if (matchesApplied)
            _observedApplied = true;

        if (!_appliedByUs)
        {
            var sameNative =
                _nativeWidth > 0
                && AndroidBackbufferPolicy.Matches(
                    currentWidth,
                    currentHeight,
                    _nativeWidth,
                    _nativeHeight
                )
                && sysAlignedW == _nativeSystemWidth
                && sysAlignedH == _nativeSystemHeight;
            if (!sameNative)
            {
                _nativeWidth = currentWidth;
                _nativeHeight = currentHeight;
                _nativeSystemWidth = sysAlignedW;
                _nativeSystemHeight = sysAlignedH;
                _lastAppliedWidth = 0;
                _lastAppliedHeight = 0;
                _observedApplied = false;
                _attemptsForNative = 0;
            }
        }
        else if (sysAlignedW != _nativeSystemWidth || sysAlignedH != _nativeSystemHeight)
        {
            // Display geometry changed (fold/unfold, orientation, or external display).
            if (matchesApplied || matchesAppliedRotated)
            {
                _nativeWidth = sysAlignedW;
                _nativeHeight = sysAlignedH;
            }
            else
            {
                _nativeWidth = currentWidth;
                _nativeHeight = currentHeight;
                _appliedByUs = false;
            }
            _nativeSystemWidth = sysAlignedW;
            _nativeSystemHeight = sysAlignedH;
            _lastAppliedWidth = 0;
            _lastAppliedHeight = 0;
            _observedApplied = false;
            _attemptsForNative = 0;
        }
        else if (
            !matchesApplied
            && !AndroidBackbufferPolicy.Matches(
                currentWidth,
                currentHeight,
                _nativeWidth,
                _nativeHeight
            )
        )
        {
            // Window resized externally on the same display (split-screen, freeform, inset change).
            _nativeWidth = currentWidth;
            _nativeHeight = currentHeight;
            _appliedByUs = false;
            _lastAppliedWidth = 0;
            _lastAppliedHeight = 0;
            _observedApplied = false;
            _attemptsForNative = 0;
        }

        var (targetW, targetH) = AndroidBackbufferPolicy.ComputeTargetSize(
            _nativeWidth,
            _nativeHeight,
            _maxPixels
        );
        var targetIsScaled = !AndroidBackbufferPolicy.Matches(
            targetW,
            targetH,
            _nativeWidth,
            _nativeHeight
        );
        var alreadyAtTarget = AndroidBackbufferPolicy.Matches(
            currentWidth,
            currentHeight,
            targetW,
            targetH
        );

        if (alreadyAtTarget)
        {
            _appliedByUs = targetIsScaled;
            if (targetIsScaled)
            {
                _lastAppliedWidth = targetW;
                _lastAppliedHeight = targetH;
                _observedApplied = true;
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

        if (!canAttempt)
        {
            _appliedByUs = false;
            _scaleRatio = AndroidBackbufferPolicy.ComputeScaleRatio(
                currentWidth,
                currentHeight,
                _nativeWidth,
                _nativeHeight
            );
            return new(false, targetW, targetH, _nativeWidth, _nativeHeight, _scaleRatio);
        }

        _lastAppliedWidth = targetW;
        _lastAppliedHeight = targetH;
        _observedApplied = false;
        _attemptsForNative++;
        _appliedByUs = targetIsScaled;
        _scaleRatio = AndroidBackbufferPolicy.ComputeScaleRatio(
            targetW,
            targetH,
            _nativeWidth,
            _nativeHeight
        );
        return new(true, targetW, targetH, _nativeWidth, _nativeHeight, _scaleRatio);
    }

    public void MarkApplyFailed(int currentWidth, int currentHeight)
    {
        _appliedByUs = false;
        _observedApplied = false;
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
        out int restoreWidth,
        out int restoreHeight
    )
    {
        if (
            _appliedByUs
            && _nativeWidth > 0
            && _nativeHeight > 0
            && _lastAppliedWidth > 0
            && AndroidBackbufferPolicy.Matches(
                currentWidth,
                currentHeight,
                _lastAppliedWidth,
                _lastAppliedHeight
            )
            && !AndroidBackbufferPolicy.Matches(
                currentWidth,
                currentHeight,
                _nativeWidth,
                _nativeHeight
            )
        )
        {
            restoreWidth = _nativeWidth;
            restoreHeight = _nativeHeight;
            return true;
        }
        restoreWidth = 0;
        restoreHeight = 0;
        return false;
    }
}

internal sealed class AndroidBackbufferScale : IDisposable
{
    private const float CheckIntervalSeconds = 1f;
    private static volatile float _currentScaleRatio = 1f;

    private readonly AndroidBackbufferState _state = new();
    private bool _hasTicked;
    private float _lastTick;
    private float _nextTick;
    private bool _loggedSettled;

    public AndroidBackbufferScale()
    {
        _currentScaleRatio = 1f;
    }

    public static float CurrentScaleRatio => _currentScaleRatio;

    public void Tick(float now)
    {
        if (_hasTicked && now < _nextTick && now >= _lastTick)
            return;
        _hasTicked = true;
        _lastTick = now;
        _nextTick = now + CheckIntervalSeconds;

        var curW = Screen.width;
        var curH = Screen.height;
        if (curW <= 0 || curH <= 0)
            return;

        var display = Display.main;
        var hasDisplay = display is { WasCollected: false } && display != null;
        var sysW = hasDisplay ? display!.systemWidth : 0;
        var sysH = hasDisplay ? display!.systemHeight : 0;

        var decision = _state.Evaluate(curW, curH, sysW, sysH);
        _currentScaleRatio = decision.ScaleRatio;

        if (decision.ShouldApply)
        {
            try
            {
                Screen.SetResolution(
                    decision.TargetWidth,
                    decision.TargetHeight,
                    Screen.fullScreenMode
                );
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
                _state.MarkApplyFailed(curW, curH);
                _currentScaleRatio = _state.ScaleRatio;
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
        else if (!_loggedSettled)
        {
            _loggedSettled = true;
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.graphics.backbuffer_scale"),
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

    public void Dispose()
    {
        try
        {
            if (
                _state.TryGetRestoreSize(
                    Screen.width,
                    Screen.height,
                    out var restoreW,
                    out var restoreH
                )
            )
                Screen.SetResolution(restoreW, restoreH, Screen.fullScreenMode);
        }
        catch (Exception) { }
        _currentScaleRatio = 1f;
    }
}
