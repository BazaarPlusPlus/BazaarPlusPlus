#nullable enable
using System.Diagnostics;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.NetworkLatency;

public enum NetworkReachabilityKind
{
    Offline = 0,
    Carrier = 1,
    LocalArea = 2,
}

public interface INetworkLatencyPingHandle : IDisposable
{
    bool IsDone { get; }
    int UnityResult { get; }
    long ResponseCode { get; }
    string? Error { get; }
    string? CfRay { get; }
    void Abort();
}

// Shared platform-agnostic ping lifecycle state machine (Desktop, iOS, Android).
// Aborts and discards any in-flight ping on hide, blur, suspend, scene change, or network switch
// so background wait time can never inflate a later latency reading.
public sealed class NetworkLatencyPingScheduler : IDisposable
{
    private static readonly TimeSpan SuspendGapThreshold = TimeSpan.FromSeconds(2.5);

    private (int Revision, string Language, BppChineseLocaleMode Mode, bool Stale)? _rendered;
    private readonly float _intervalSeconds;
    private readonly Func<INetworkLatencyPingHandle?> _startPing;
    private readonly Func<long> _getTicks;
    private readonly long _tickFrequency;
    private readonly Func<DateTimeOffset> _utcNow;

    private INetworkLatencyPingHandle? _inFlight;
    private long _startedTicks;
    private float _nextPingAt;
    private bool _needsWarmFollowUp = true;
    private bool _suspended = true;
    private bool _reachabilityInitialized;
    private NetworkReachabilityKind _lastReachability;
    private DateTimeOffset? _lastActiveUtc;

    public NetworkLatencyPingScheduler(
        TimeSpan pingInterval,
        Func<INetworkLatencyPingHandle?> startPing,
        Func<long>? getTicks = null,
        long? tickFrequency = null,
        Func<DateTimeOffset>? utcNow = null
    )
    {
        _intervalSeconds = Math.Max(0.5f, (float)pingInterval.TotalSeconds);
        _startPing = startPing ?? throw new ArgumentNullException(nameof(startPing));
        _getTicks = getTicks ?? Stopwatch.GetTimestamp;
        _tickFrequency = tickFrequency is > 0 ? tickFrequency.Value : Stopwatch.Frequency;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public bool HasInFlight => _inFlight != null;

    public NetworkLatencySnapshot Snapshot { get; private set; }

    public void ObservePing(
        int durationMs,
        bool succeeded,
        NetworkLatencyFailureKind failureKind,
        string? cfRayHeader
    )
    {
        var ping = succeeded
            ? Math.Clamp(durationMs, 1, NetworkLatencyPolicy.MaxRecordedMs)
            : Snapshot.PingMs;
        var failure =
            succeeded ? NetworkLatencyFailureKind.None
            : failureKind == NetworkLatencyFailureKind.None ? NetworkLatencyFailureKind.Transport
            : failureKind;
        Snapshot = new NetworkLatencySnapshot(
            ping,
            succeeded ? NetworkLatencyPolicy.ClassifyPing(ping!.Value) : NetworkLatencyTier.Error,
            succeeded,
            failure,
            succeeded || failure == NetworkLatencyFailureKind.HttpError
                ? PlayTheBazaarEndpoint.ParseCfRayPop(cfRayHeader)
                : null,
            _utcNow(),
            Snapshot.Revision + 1
        );
    }

    public void InvalidateDisplay() => _rendered = null;

    public bool ShouldRender(string language, BppChineseLocaleMode mode, out DateTimeOffset nowUtc)
    {
        nowUtc = _utcNow();
        var stale =
            Snapshot.LastSampleAtUtc is { } at
            && nowUtc - at >= NetworkLatencyPolicy.StaleSampleAge;
        var key = (Snapshot.Revision, language, mode, stale);
        if (_rendered == key)
            return false;
        _rendered = key;
        return true;
    }

    public void NotifySuspended()
    {
        CancelInFlight();
        _suspended = true;
        _lastActiveUtc = null;
    }

    public void Tick(
        float nowUnscaled,
        bool active,
        bool focused,
        NetworkReachabilityKind reachability
    )
    {
        if (!active || !focused)
        {
            NotifySuspended();
            return;
        }

        var nowUtc = _utcNow();
        // Catch OS-level mobile suspend where Unity stops ticking without an explicit blur frame.
        if (_lastActiveUtc is { } prevUtc && nowUtc - prevUtc > SuspendGapThreshold)
        {
            CancelInFlight();
            _suspended = true;
        }
        _lastActiveUtc = nowUtc;

        var reachabilityChanged = _reachabilityInitialized && reachability != _lastReachability;
        _reachabilityInitialized = true;
        _lastReachability = reachability;

        if (reachabilityChanged)
        {
            CancelInFlight();
            _needsWarmFollowUp = true;
            _nextPingAt = 0f;
        }

        if (_suspended)
        {
            _suspended = false;
            _needsWarmFollowUp = true;
            _nextPingAt = 0f;
        }

        var networkReachable = reachability != NetworkReachabilityKind.Offline;

        if (_inFlight != null)
        {
            if (!_inFlight.IsDone)
                return;

            var handle = _inFlight;
            var startedTicks = _startedTicks;
            _inFlight = null;

            try
            {
                Complete(handle, startedTicks, nowUnscaled, networkReachable);
            }
            catch
            {
                _nextPingAt = nowUnscaled + _intervalSeconds;
            }
            finally
            {
                SafeDispose(handle);
            }
            return;
        }

        if (nowUnscaled < _nextPingAt)
            return;

        if (!networkReachable)
        {
            ObservePing(0, false, NetworkLatencyFailureKind.Offline, null);
            _needsWarmFollowUp = true;
            _nextPingAt = nowUnscaled + _intervalSeconds;
            return;
        }

        try
        {
            _startedTicks = _getTicks();
            var started = _startPing();
            if (started == null)
            {
                _nextPingAt = nowUnscaled + _intervalSeconds;
                return;
            }
            _inFlight = started;
        }
        catch
        {
            CancelInFlight();
            _nextPingAt = nowUnscaled + _intervalSeconds;
        }
    }

    private void Complete(
        INetworkLatencyPingHandle handle,
        long startedTicks,
        float nowUnscaled,
        bool networkReachable
    )
    {
        var elapsedTicks = Math.Max(0L, _getTicks() - startedTicks);
        var elapsedMs = (int)Math.Max(1, elapsedTicks * 1000L / _tickFrequency);
        var outcome = PlayTheBazaarEndpoint.ClassifyOutcome(
            handle.UnityResult,
            handle.ResponseCode,
            handle.Error,
            networkReachable
        );
        var cfRay = handle.CfRay;

        if (outcome == PlayTheBazaarRequestOutcome.Succeeded)
        {
            // Skip recording a cold TCP+TLS handshake (>= 200 ms) so neither Ping nor Node mixes
            // cold setup with an older sample; follow up 150 ms later on the warm connection pool.
            if (_needsWarmFollowUp && elapsedMs >= NetworkLatencyPolicy.WarmupRetryThresholdMs)
            {
                _needsWarmFollowUp = false;
                _nextPingAt =
                    nowUnscaled + (float)NetworkLatencyPolicy.WarmupFollowUpDelay.TotalSeconds;
                return;
            }

            _needsWarmFollowUp = false;
            ObservePing(elapsedMs, true, NetworkLatencyFailureKind.None, cfRay);
            _nextPingAt = nowUnscaled + _intervalSeconds;
            return;
        }

        if (outcome != PlayTheBazaarRequestOutcome.Ignore)
        {
            var failureKind = outcome switch
            {
                PlayTheBazaarRequestOutcome.HttpServerError => NetworkLatencyFailureKind.HttpError,
                PlayTheBazaarRequestOutcome.Timeout => NetworkLatencyFailureKind.Timeout,
                PlayTheBazaarRequestOutcome.Offline => NetworkLatencyFailureKind.Offline,
                _ => NetworkLatencyFailureKind.Transport,
            };
            _needsWarmFollowUp = true;
            ObservePing(elapsedMs, false, failureKind, cfRay);
        }

        _nextPingAt = nowUnscaled + _intervalSeconds;
    }

    public void CancelInFlight()
    {
        var handle = _inFlight;
        if (handle == null)
            return;
        _inFlight = null;
        try
        {
            handle.Abort();
        }
        catch { }
        finally
        {
            SafeDispose(handle);
        }
    }

    public void Dispose()
    {
        CancelInFlight();
        _suspended = true;
        _lastActiveUtc = null;
    }

    private static void SafeDispose(INetworkLatencyPingHandle handle)
    {
        try
        {
            handle.Dispose();
        }
        catch { }
    }
}
