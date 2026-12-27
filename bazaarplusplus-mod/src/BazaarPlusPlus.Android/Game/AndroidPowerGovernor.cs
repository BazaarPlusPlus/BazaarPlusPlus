using BazaarPlusPlus.Core.Performance;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTheBazaar;
using Il2CppTheBazaar.DataManagement;
using Il2CppTheBazaar.QualityFramework;
using Il2CppTheBazaar.Utilities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace BazaarPlusPlus.Android.Game;

internal sealed class AndroidPowerPolicy
{
    private float _lastActivity;
    private float _awakeSince;
    private float _lastInput = float.NegativeInfinity;
    private float _nextUnload;
    private bool _pendingUnload;
    private float _resultUntil;
    private bool _wasResult;
    private bool _panelOpen;
    private int _ownedInterval = 1;
    public bool Yielded { get; private set; }

    public void Wake(float now) => _lastActivity = _awakeSince = now;

    public void StateChanged(float now) => _lastActivity = now;

    public void Input(float now) => _lastInput = _lastActivity = _awakeSince = now;

    public bool Boost(float now) => MobilePowerPolicy.IsTouchBoostActive(now - _lastInput);

    public bool StayAwake(float now, bool saver, bool playback, Func<bool> downloading, bool always)
    {
        if (playback)
            _awakeSince = now;
        return MobilePowerPolicy.ShouldKeepAwake(
            now - _awakeSince,
            always,
            playback,
            downloading,
            saver
        );
    }

    public int Interval(
        float now,
        int fps,
        bool saver,
        bool playback,
        bool staticResult = false,
        bool panel = false
    )
    {
        if (staticResult && !_wasResult)
            _resultUntil = now + 20;
        _wasResult = staticResult;
        if (panel && !_panelOpen)
            _lastActivity = now;
        _panelOpen = panel;
        if (playback || (staticResult && now < _resultUntil))
            return 1;
        return MobilePowerPolicy.ScaledIdleFrameInterval(now - _lastActivity, fps, saver, panel);
    }

    public bool ShouldWrite(int current, int desired)
    {
        if (current == 1)
            _ownedInterval = 1;
        else if (current > 1 && current != _ownedInterval)
            Yielded = true;
        return !Yielded && current != desired;
    }

    public void Written(int interval) => _ownedInterval = interval;

    public static bool DeferBackground(bool saver, bool highThermal, bool playback) =>
        MobilePowerPolicy.ShouldDeferBackgroundWork(saver, highThermal, playback);

    public bool PrepareUnload(
        float now,
        bool signal,
        bool playback,
        bool end,
        bool panel,
        Action releaseCatalog
    )
    {
        if (signal)
        {
            _pendingUnload = true;
            releaseCatalog();
        }
        if (!_pendingUnload || playback || end || panel || now < _nextUnload)
            return false;
        // Collection may have been open when the signal arrived.
        if (!signal)
            releaseCatalog();
        return true;
    }

    public void Unloaded(float now)
    {
        _pendingUnload = false;
        _nextUnload = now + 30;
    }
}

internal sealed class AndroidPowerGovernor(Func<bool> keepAwake, Action releaseCatalog)
    : IDisposable
{
    private static Application.LowMemoryCallback? _callback;
    private static int _lowMemory;
    private readonly AndroidPowerPolicy _policy = new();
    private IntPtr _state;
    private IntPtr _powerSaveMethod;
    private bool _probeFailed;
    private float _nextProbe;
    private int? _thermal;
    private int? _lastWrittenSleepTimeout;

    public bool BatterySaver { get; private set; }
    public int ThermalCap { get; private set; }
    public bool HighThermal => _thermal >= MobilePowerPolicy.HighThermalTierThreshold;
    public bool ShouldDeferBackgroundWork { get; private set; }
    public bool Boost { get; private set; }

    public void Start()
    {
        Wake();
        _callback = DelegateSupport.ConvertDelegate<Application.LowMemoryCallback>(
            (Action)OnLowMemory
        );
        Application.lowMemory += _callback;
    }

    private static void OnLowMemory() => Interlocked.Exchange(ref _lowMemory, 1);

    public void Wake()
    {
        _policy.Wake(Time.unscaledTime);
        _nextProbe = 0;
        Render(1);
    }

    public void Tick(float now, bool panel, bool replay, bool combatPlayback)
    {
        var state = AppState.CurrentState;
        // Recap replays cannot rely on a matching pair of combat events.
        var playback =
            replay || combatPlayback || Data.IsInCombat || state?.TryCast<ReplayState>() != null;
        var end = state != null && DataExtensions.IsEndOfRunState(state);
        var pointer = Pointer.current;
        var keyboard = Keyboard.current;
        if (
            pointer != null
                && (
                    pointer.press.isPressed
                    || pointer.press.wasPressedThisFrame
                    || pointer.delta.ReadValue() != Vector2.zero
                )
            || keyboard != null
                && (keyboard.anyKey.isPressed || keyboard.anyKey.wasPressedThisFrame)
        )
            _policy.Input(now);
        if (_state != (state?.Pointer ?? IntPtr.Zero))
        {
            _state = state?.Pointer ?? IntPtr.Zero;
            _policy.StateChanged(now);
        }
        Boost = _policy.Boost(now);
        var probe = now >= _nextProbe;
        if (probe)
        {
            _nextProbe = now + 5;
            Probe();
        }
        ShouldDeferBackgroundWork = AndroidPowerPolicy.DeferBackground(
            BatterySaver,
            HighThermal,
            playback
        );
        Render(
            _policy.Interval(now, Application.targetFrameRate, BatterySaver, playback, end, panel)
        );
        if (
            _policy.PrepareUnload(
                now,
                Interlocked.Exchange(ref _lowMemory, 0) != 0,
                playback,
                end,
                panel,
                releaseCatalog
            )
        )
        {
            Resources.UnloadUnusedAssets();
            _policy.Unloaded(now);
        }

        var awake = _policy.StayAwake(now, BatterySaver, playback, Downloading, keepAwake());
        var timeout = awake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
        if (probe || timeout != _lastWrittenSleepTimeout)
        {
            Screen.sleepTimeout = timeout;
            _lastWrittenSleepTimeout = timeout;
        }
    }

    // Only queried when inactivity would otherwise allow automatic screen lock.
    private static bool Downloading() =>
        DataDownloader.DownloadSemaphore?.CurrentCount < DataDownloader.MaxConcurrentDownloads;

    private void Render(int desired)
    {
        if (_policy.Yielded)
            return;
        if (_policy.ShouldWrite(OnDemandRendering.renderFrameInterval, desired))
        {
            OnDemandRendering.renderFrameInterval = desired;
            _policy.Written(desired);
        }
        else if (_policy.Yielded)
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.power.idle_pacer_detected")
            );
    }

    private void Probe()
    {
        var raw = MobileThermalBridge.GetThermalState();
        if (raw != _thermal)
        {
            ThermalCap = raw > 0 ? MobilePerformancePolicy.ThermalFrameRateCap(raw) : 0;
            _thermal = raw;
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.power.thermal_state"),
                ("state", raw)
            );
        }
        if (_probeFailed)
            return;
        try
        {
            var manager = AndroidThermalBridge._powerManager;
            if (manager == null && AndroidThermalBridge.TryInitializePowerManager())
                manager = AndroidThermalBridge._powerManager;
            var handle = manager?.GetRawObject() ?? IntPtr.Zero;
            if (handle == IntPtr.Zero)
                throw new InvalidOperationException("PowerManager unavailable");
            if (_powerSaveMethod == IntPtr.Zero)
            {
                var type = AndroidJNISafe.GetObjectClass(handle);
                if (type == IntPtr.Zero)
                    throw new InvalidOperationException("PowerManager class unavailable");
                try
                {
                    _powerSaveMethod = AndroidJNISafe.GetMethodID(type, "isPowerSaveMode", "()Z");
                }
                finally
                {
                    AndroidJNISafe.DeleteLocalRef(type);
                }
                if (_powerSaveMethod == IntPtr.Zero)
                    throw new MissingMethodException("PowerManager.isPowerSaveMode");
            }
            BatterySaver = AndroidJNISafe.CallBooleanMethod(
                handle,
                _powerSaveMethod,
                new Il2CppStructArray<jvalue>(0L)
            );
        }
        catch (Exception error)
        {
            _probeFailed = true;
            BatterySaver = false;
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.power.saver_probe_failed"),
                error
            );
        }
    }

    public void Dispose()
    {
        Render(1);
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        if (_callback != null)
            Application.lowMemory -= _callback;
        _callback = null;
        Interlocked.Exchange(ref _lowMemory, 0);
    }
}
