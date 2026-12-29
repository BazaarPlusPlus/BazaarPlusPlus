#nullable enable
namespace BazaarPlusPlus.Game.NetworkLatency;

public sealed class NetworkLatencyService
{
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _utcNow;

    private int? _pingMs;
    private NetworkLatencyTier _tier = NetworkLatencyTier.Unknown;
    private bool? _lastSucceeded;
    private NetworkLatencyFailureKind _lastFailureKind;
    private string? _edgePop;
    private DateTimeOffset? _lastSampleAtUtc;
    private int _revision;

    public NetworkLatencyService(Func<DateTimeOffset>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public NetworkLatencySnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new NetworkLatencySnapshot(
                    _pingMs,
                    _tier,
                    _lastSucceeded,
                    _lastFailureKind,
                    _edgePop,
                    _lastSampleAtUtc,
                    _revision
                );
            }
        }
    }

    public void ObservePing(
        int durationMs,
        bool succeeded,
        NetworkLatencyFailureKind failureKind,
        string? cfRayHeader
    )
    {
        var now = _utcNow();
        var pop = PlayTheBazaarEndpoint.ParseCfRayPop(cfRayHeader);
        lock (_gate)
        {
            _lastSucceeded = succeeded;
            _lastSampleAtUtc = now;

            if (succeeded)
            {
                var clamped = Math.Clamp(durationMs, 1, NetworkLatencyPolicy.MaxRecordedMs);
                _pingMs = clamped;
                _tier = NetworkLatencyPolicy.ClassifyPing(clamped);
                _lastFailureKind = NetworkLatencyFailureKind.None;
                _edgePop = pop;
            }
            else
            {
                _lastFailureKind =
                    failureKind == NetworkLatencyFailureKind.None
                        ? NetworkLatencyFailureKind.Transport
                        : failureKind;
                _edgePop = _lastFailureKind == NetworkLatencyFailureKind.HttpError ? pop : null;
                _tier = NetworkLatencyTier.Error;
            }

            _revision++;
        }
    }
}
