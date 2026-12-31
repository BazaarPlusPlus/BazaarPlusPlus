using BazaarPlusPlus.Android.GameInterop;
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
    public const float BoardUpdatingCheckLeadSeconds = 1.5f;
    public const float SmoothBoardUpdatingCheckLeadSeconds = 14f;
    public const float SmoothStaticBoardUpdatingCheckLeadSeconds = 4f;

    private float _lastActivity;
    private float _awakeSince;
    private float _lastInput = float.NegativeInfinity;
    private float _nextUnload;
    private bool _pendingUnload;
    private float _resultUntil;
    private bool _wasResult;
    private bool _panelOpen;
    private int _ownedInterval = 1;
    private int _baselineInterval = 1;
    public bool ForeignPacerObserved { get; private set; }
    public int OwnedInterval => _ownedInterval;

    public void Wake(float now) => _lastActivity = _awakeSince = now;

    public void StateChanged(float now) => _lastActivity = now;

    public void Input(float now) => _lastInput = _lastActivity = _awakeSince = now;

    public bool Boost(float now) => MobilePowerPolicy.IsTouchBoostActive(now - _lastInput);

    public bool ShouldCheckBoardUpdating(
        float now,
        bool preserveSmoothness = false,
        bool saver = false,
        bool staticScreen = false
    )
    {
        var lead =
            preserveSmoothness && !saver
                ? (
                    staticScreen
                        ? SmoothStaticBoardUpdatingCheckLeadSeconds
                        : SmoothBoardUpdatingCheckLeadSeconds
                )
                : BoardUpdatingCheckLeadSeconds;
        return now - _lastActivity >= lead;
    }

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
        bool active,
        bool staticResult = false,
        bool panel = false,
        bool preserveSmoothness = false,
        bool staticScreen = false
    )
    {
        if (staticResult && !_wasResult)
            _resultUntil = now + 20;
        _wasResult = staticResult;
        if (panel && !_panelOpen)
            _lastActivity = now;
        _panelOpen = panel;
        if (active || (staticResult && now < _resultUntil))
            return 1;
        if (preserveSmoothness && !saver)
            return MobilePowerPolicy.TouchIdleFrameInterval(
                now - _lastActivity,
                fps,
                lowPowerMode: false,
                preserveSmoothness: true,
                staticScreen: staticScreen || staticResult || panel
            );
        return MobilePowerPolicy.ScaledIdleFrameInterval(now - _lastActivity, fps, saver, panel);
    }

    public bool ObserveExternalInterval(int current)
    {
        if (_ownedInterval > 1 && current != _ownedInterval)
        {
            _ownedInterval = 1;
            _baselineInterval = 1;
        }
        if (
            ForeignPacerObserved
            || current <= 1
            || (_ownedInterval > 1 && current == _ownedInterval)
        )
            return false;
        ForeignPacerObserved = true;
        return true;
    }

    private int ResolveForeign(int current) =>
        _ownedInterval > 1 && current == _ownedInterval ? _baselineInterval : current;

    // Immediate wake/reset on Update or Dispose: restore the pre-takeover baseline only when BPP
    // still holds the interval, never clobbering an external pacer that changed it.
    public int? ResolveWakeInterval(int current, int desired)
    {
        if (desired > 1)
            return null;
        var foreign = ResolveForeign(current);
        _ownedInterval = 1;
        _baselineInterval = 1;
        return current != foreign ? foreign : null;
    }

    // Runs in LateUpdate after PerformanceController.Update so gameplay board idle pacing and deep
    // idle survive native per-frame resets while preserving any deeper external pacer and allowing
    // BPP-owned intervals to step back down cleanly.
    public int? ResolveLateInterval(int current, int desired)
    {
        var foreign = ResolveForeign(current);
        if (desired <= 1)
        {
            _ownedInterval = 1;
            _baselineInterval = 1;
            return current != foreign ? foreign : null;
        }
        var target = Math.Max(foreign, desired);
        if (target <= foreign)
        {
            _ownedInterval = 1;
            _baselineInterval = 1;
            return current != foreign ? foreign : null;
        }
        _baselineInterval = foreign;
        _ownedInterval = target;
        return current != target ? target : null;
    }

    public static bool DeferBackground(bool saver, bool highThermal, bool playback) =>
        MobilePowerPolicy.ShouldDeferBackgroundWork(saver, highThermal, playback);

    public bool HasPendingUnload => _pendingUnload;

    public bool PrepareUnload(
        float now,
        bool signal,
        bool playback,
        bool end,
        bool panel,
        Action releaseCatalog,
        Func<bool>? isNativePopupOpen = null
    )
    {
        if (signal)
        {
            _pendingUnload = true;
            AndroidPowerGovernor.TryLowMemoryStep("release_catalog", releaseCatalog);
        }
        if (!_pendingUnload || playback || end || panel || now < _nextUnload)
            return false;
        if (AndroidPowerGovernor.TryReadNativePopupOpen(isNativePopupOpen))
            return false;
        // Collection may have been open when the signal arrived.
        if (!signal)
            AndroidPowerGovernor.TryLowMemoryStep("release_catalog", releaseCatalog);
        return true;
    }

    public void Unloaded(float now)
    {
        _pendingUnload = false;
        _nextUnload = now + 30;
    }

    public UnloadScope BeginUnload(float now) => new(this, now);

    internal readonly struct UnloadScope(AndroidPowerPolicy policy, float now) : IDisposable
    {
        public void Dispose() => policy.Unloaded(now);
    }
}

internal sealed class AndroidPowerGovernor(
    Func<bool> keepAwake,
    Action releaseCatalog,
    Func<string>? frameRateMode = null,
    Action? releaseIdleCards = null,
    Func<bool>? isNativePopupOpen = null
) : IDisposable
{
    private const float BoardUpdatingRetryDelaySeconds = 2f;

    private static Application.LowMemoryCallback? _callback;
    private static int _lowMemory;
    private readonly AndroidPowerPolicy _policy = new();
    private IntPtr _state;
    private bool _isStaticScreen;
    private bool _staticScreenChecked;
    private float _nextStaticScreenVerifyAt;
    private IntPtr _powerSaveMethod;
    private bool _probeFailed;
    private bool _boardUpdatingUnavailable;
    private bool _boardUpdatingErrorLogged;
    private float _boardUpdatingRetryAt;
    private float _nextProbe;
    private int? _thermal;
    private int? _lastWrittenSleepTimeout;
    private int _desiredInterval = 1;
    private bool _hasTickPlan;
    private bool _lastPanelOpen;

    public bool BatterySaver { get; private set; }
    public int ThermalCap { get; private set; }
    public float ThermalRenderScaleCap { get; private set; } = 1f;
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

    internal static bool TryReadNativePopupOpen(Func<bool>? isNativePopupOpen)
    {
        if (isNativePopupOpen == null)
            return false;
        try
        {
            return isNativePopupOpen();
        }
        catch (Exception exception)
        {
            LogLowMemoryStepFailure("native_popup_check", exception);
            return false;
        }
    }

    internal static bool TryHandleLowMemory(
        AndroidPowerPolicy policy,
        float now,
        bool signal,
        bool playback,
        bool end,
        bool panel,
        Func<bool>? isNativePopupOpen,
        Action releaseCatalog,
        Action? releaseIdleCards,
        Action unloadUnusedAssets,
        Action compactManagedHeap
    )
    {
        if (!signal && !policy.HasPendingUnload)
            return false;
        if (
            !policy.PrepareUnload(
                now,
                signal,
                playback,
                end,
                panel,
                releaseCatalog,
                isNativePopupOpen
            )
        )
            return false;
        using (policy.BeginUnload(now))
        {
            TryLowMemoryStep("release_idle_cards", releaseIdleCards);
            TryLowMemoryStep("unload_unused_assets", unloadUnusedAssets);
            TryLowMemoryStep("compact_managed_heap", compactManagedHeap);
        }
        return true;
    }

    internal static void TryLowMemoryStep(string step, Action? action)
    {
        if (action == null)
            return;
        try
        {
            action();
        }
        catch (Exception exception)
        {
            LogLowMemoryStepFailure(step, exception);
        }
    }

    private static void LogLowMemoryStepFailure(string step, Exception exception) =>
        BppLog.WarnEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.memory.low_memory_step_failed"),
            ("step", step),
            ("error", exception.GetType().Name)
        );

    private static void UnloadUnusedAssets() => Resources.UnloadUnusedAssets();

    private static void CompactLowMemoryManagedHeap() => CompactManagedHeap("low_memory");

    private static void CompactManagedHeap(string reason)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var beforeKb = GC.GetTotalMemory(forceFullCollection: false) / 1024;
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System
            .Runtime
            .GCLargeObjectHeapCompactionMode
            .CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var afterKb = GC.GetTotalMemory(forceFullCollection: false) / 1024;
        var elapsedMs = Math.Round(
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            1
        );
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.memory.gc_compacted"),
            ("reason", reason),
            ("before_kb", beforeKb),
            ("after_kb", afterKb),
            ("elapsed_ms", elapsedMs)
        );
    }

    private static void OnLowMemory() => Interlocked.Exchange(ref _lowMemory, 1);

    public void Wake()
    {
        _policy.Wake(Time.unscaledTime);
        _nextProbe = 0;
        _boardUpdatingRetryAt = 0;
        _staticScreenChecked = false;
        _nextStaticScreenVerifyAt = 0;
        _desiredInterval = 1;
        _hasTickPlan = false;
        ApplyWakeInterval(1);
    }

    public void Tick(float now, bool panel, bool replay, bool combatPlayback)
    {
        _hasTickPlan = false;
        _desiredInterval = 1;

        var state = AppState.CurrentState;
        // Recap replays cannot rely on a matching pair of combat events.
        var playback =
            replay || combatPlayback || Data.IsInCombat || state?.TryCast<ReplayState>() != null;
        var end = state != null && DataExtensions.IsEndOfRunState(state);
        var mode = frameRateMode?.Invoke() ?? "Game";
        var preserveSmoothness = AndroidFramePolicy.PreservesSmoothness(mode);
        if (
            HasFastInput()
            || (
                (
                    _policy.OwnedInterval > 1
                    || mode == "Auto"
                    || _policy.ShouldCheckBoardUpdating(
                        now,
                        preserveSmoothness,
                        BatterySaver,
                        panel || _isStaticScreen
                    )
                ) && HasMultiTouchInput()
            )
        )
            _policy.Input(now);
        var statePtr = state?.Pointer ?? IntPtr.Zero;
        if (_state != statePtr || !_staticScreenChecked)
        {
            var changed = _state != statePtr;
            _state = statePtr;
            _isStaticScreen = state != null && AndroidLobbyScene.IsActive();
            _staticScreenChecked = true;
            _nextStaticScreenVerifyAt = now + 2f;
            if (changed)
                _policy.StateChanged(now);
        }
        else if (
            !playback
            && state != null
            && !end
            && now >= _nextStaticScreenVerifyAt
            && _policy.ShouldCheckBoardUpdating(
                now,
                preserveSmoothness,
                BatterySaver,
                staticScreen: true
            )
        )
        {
            _nextStaticScreenVerifyAt = now + 2f;
            var liveStatic = AndroidLobbyScene.IsActive();
            if (liveStatic != _isStaticScreen)
            {
                _isStaticScreen = liveStatic;
                _policy.StateChanged(now);
            }
        }
        var boardUpdating =
            !playback
            && state != null
            && !end
            && !_isStaticScreen
            && _policy.ShouldCheckBoardUpdating(
                now,
                preserveSmoothness,
                BatterySaver,
                staticScreen: panel
            )
            && ReadBoardUpdating(now);
        if (boardUpdating)
            _policy.StateChanged(now);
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
        // Leave null-state boot/intro screens unthrottled and keep active board animations smooth.
        _desiredInterval = _policy.Interval(
            now,
            Application.targetFrameRate,
            BatterySaver,
            playback || state == null || boardUpdating,
            end,
            panel,
            preserveSmoothness,
            _isStaticScreen
        );
        _lastPanelOpen = panel;
        var currentInterval = OnDemandRendering.renderFrameInterval;
        if (_policy.ObserveExternalInterval(currentInterval))
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.power.idle_pacer_detected")
            );
        ApplyWakeInterval(_desiredInterval, currentInterval);

        TryHandleLowMemory(
            _policy,
            now,
            Interlocked.Exchange(ref _lowMemory, 0) != 0,
            playback,
            end,
            panel,
            isNativePopupOpen,
            releaseCatalog,
            releaseIdleCards,
            UnloadUnusedAssets,
            CompactLowMemoryManagedHeap
        );

        var awake = _policy.StayAwake(now, BatterySaver, playback, Downloading, keepAwake());
        var timeout = awake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
        if (probe || timeout != _lastWrittenSleepTimeout)
        {
            Screen.sleepTimeout = timeout;
            _lastWrittenSleepTimeout = timeout;
        }
        _hasTickPlan = true;
    }

    public void LateTick(float now, bool panel, bool replay, bool combatPlayback)
    {
        var desired = _hasTickPlan ? _desiredInterval : 1;
        _hasTickPlan = false;
        if (desired > 1)
        {
            var hasInput = HasFastInput() || HasMultiTouchInput();
            if (hasInput)
                _policy.Input(now);
            var state = AppState.CurrentState;
            var end = state != null && DataExtensions.IsEndOfRunState(state);
            var activeNow =
                hasInput
                || replay
                || combatPlayback
                || Data.IsInCombat
                || state == null
                || state.Pointer != _state
                || state.TryCast<ReplayState>() != null
                || (panel && !_lastPanelOpen)
                || (!end && !_isStaticScreen && ReadBoardUpdating(now));
            if (activeNow)
            {
                var statePtr = state?.Pointer ?? IntPtr.Zero;
                if (statePtr != _state)
                {
                    _state = statePtr;
                    _isStaticScreen = state != null && AndroidLobbyScene.IsActive();
                    _staticScreenChecked = true;
                    _nextStaticScreenVerifyAt = now + 2f;
                }
                if (!hasInput)
                    _policy.StateChanged(now);
                desired = 1;
            }
        }
        var current = OnDemandRendering.renderFrameInterval;
        if (_policy.ObserveExternalInterval(current))
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.power.idle_pacer_detected")
            );
        if (_policy.ResolveLateInterval(current, desired) is { } target)
            OnDemandRendering.renderFrameInterval = target;
    }

    private static bool HasFastInput()
    {
        var pointer = Pointer.current;
        var keyboard = Keyboard.current;
        return pointer != null
                && (
                    pointer.press.isPressed
                    || pointer.press.wasPressedThisFrame
                    || pointer.delta.ReadValue() != Vector2.zero
                )
            || keyboard != null
                && (keyboard.anyKey.isPressed || keyboard.anyKey.wasPressedThisFrame);
    }

    private static bool HasMultiTouchInput()
    {
        var touchscreen = Touchscreen.current;
        if (touchscreen == null)
            return false;
        var touches = touchscreen.touches;
        var count = touches.Count;
        for (var i = 0; i < count; i++)
        {
            var press = touches[i]?.press;
            if (press != null && (press.isPressed || press.wasPressedThisFrame))
                return true;
        }
        return false;
    }

    // Only queried when inactivity would otherwise allow automatic screen lock.
    private static bool Downloading() =>
        DataDownloader.DownloadSemaphore?.CurrentCount < DataDownloader.MaxConcurrentDownloads;

    private bool ReadBoardUpdating(float now)
    {
        if (_boardUpdatingUnavailable)
            return false;
        if (now < _boardUpdatingRetryAt)
            return true;
        try
        {
            return PerformanceController.IsBoardUpdating();
        }
        catch (Exception error)
            when (error
                    is MissingMethodException
                        or EntryPointNotFoundException
                        or TypeLoadException
                        or MissingIl2CppInternalCallException
            )
        {
            _boardUpdatingUnavailable = true;
            LogBoardUpdatingErrorOnce(error, permanent: true);
            return false;
        }
        catch (Exception error)
        {
            _boardUpdatingRetryAt = now + BoardUpdatingRetryDelaySeconds;
            LogBoardUpdatingErrorOnce(error, permanent: false);
            return true;
        }
    }

    private void LogBoardUpdatingErrorOnce(Exception error, bool permanent)
    {
        if (_boardUpdatingErrorLogged)
            return;
        _boardUpdatingErrorLogged = true;
        BppLog.WarnEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.power.board_updating_failed"),
            ("error", error.GetType().Name),
            ("permanent", permanent)
        );
    }

    private void ApplyWakeInterval(int desired, int? current = null)
    {
        var actual = current ?? OnDemandRendering.renderFrameInterval;
        if (_policy.ResolveWakeInterval(actual, desired) is { } target)
            OnDemandRendering.renderFrameInterval = target;
    }

    private void Probe()
    {
        var raw = MobileThermalBridge.GetThermalState();
        if (raw != _thermal)
        {
            ThermalCap = raw > 0 ? MobilePerformancePolicy.ThermalFrameRateCap(raw) : 0;
            ThermalRenderScaleCap = ResolveThermalScaleCap(raw);
            _thermal = raw;
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.power.thermal_state"),
                ("state", raw),
                ("render_scale_cap", ThermalRenderScaleCap)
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

    private static float ResolveThermalScaleCap(int raw)
    {
        if (raw <= 0)
            return 1f;
        try
        {
            var cap = MobilePerformancePolicy.ThermalRenderScaleCap(raw);
            return cap is > 0f and <= 1f ? Math.Max(0.5f, cap) : 1f;
        }
        catch
        {
            return 1f;
        }
    }

    public void Dispose()
    {
        _desiredInterval = 1;
        _hasTickPlan = false;
        ApplyWakeInterval(1);
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        if (_callback != null)
            Application.lowMemory -= _callback;
        _callback = null;
        Interlocked.Exchange(ref _lowMemory, 0);
    }
}
