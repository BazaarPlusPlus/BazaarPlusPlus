#nullable enable
namespace BazaarPlusPlus.Core.Ui;

public sealed class ScreenFillCanvasCadence
{
    public const int SteadyIntervalFrames = 30;
    public const float SettleDurationSeconds = 2f;
    public const float SettleIntervalSeconds = 0.15f;

    private bool _initialized;
    private int _width;
    private int _height;
    private int _steadyFrames;
    private bool _forceImmediate;
    private float _lastNow = float.NegativeInfinity;
    private float _settleUntil = float.NegativeInfinity;
    private float _nextSettleScan = float.NegativeInfinity;

    public void NotifyTransition(float now)
    {
        _forceImmediate = true;
        _steadyFrames = 0;
        if (!float.IsFinite(now))
            return;
        if (now < _lastNow)
        {
            _settleUntil = float.NegativeInfinity;
            _nextSettleScan = float.NegativeInfinity;
        }
        _lastNow = now;
        _settleUntil = Math.Max(_settleUntil, now + SettleDurationSeconds);
        _nextSettleScan = now;
    }

    public bool ShouldApply(int width, int height, float now, out bool resetHostProbe)
    {
        resetHostProbe = false;
        if (width <= 0 || height <= 0)
            return false;

        var finiteNow = float.IsFinite(now);
        if (finiteNow)
        {
            if (now < _lastNow)
            {
                _settleUntil = float.NegativeInfinity;
                _nextSettleScan = float.NegativeInfinity;
            }
            _lastNow = now;
        }

        if (!_initialized || width != _width || height != _height)
        {
            _initialized = true;
            _width = width;
            _height = height;
            NotifyTransition(now);
        }

        if (_forceImmediate)
        {
            _forceImmediate = false;
            _steadyFrames = 0;
            if (finiteNow)
                _nextSettleScan = now + SettleIntervalSeconds;
            resetHostProbe = true;
            return true;
        }

        if (finiteNow && now <= _settleUntil)
        {
            if (now >= _nextSettleScan)
            {
                _steadyFrames = 0;
                _nextSettleScan = now + SettleIntervalSeconds;
                resetHostProbe = true;
                return true;
            }
            return false;
        }

        if (++_steadyFrames < SteadyIntervalFrames)
            return false;
        _steadyFrames = 0;
        return true;
    }
}
